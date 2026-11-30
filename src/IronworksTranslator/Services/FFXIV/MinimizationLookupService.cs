using IronworksTranslator.Models.Settings;
using IronworksTranslator.Utils.UI;
using IronworksTranslator.Views.Windows;
using Microsoft.Extensions.Hosting;
using Serilog;
using System.ComponentModel;
using System.Windows.Threading;

namespace IronworksTranslator.Services.FFXIV
{
    public sealed class MinimizationLookupService : IHostedService, IDisposable
    {
        private readonly ChatLookupService _chatLookupService;
        private readonly Dictionary<Window, AutomaticWindowState> _windowStates = new();
        private DispatcherTimer? _timer;
        private IntPtr _gameWindow;
        private int _gameProcessId;
        private int _missingWindowRetryTicks;
        private GameWindowFollowAction _lastAppliedAction = GameWindowFollowAction.Keep;

        public MinimizationLookupService(ChatLookupService chatLookupService)
        {
            _chatLookupService = chatLookupService;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (_timer == null)
            {
                // Dispatcher ticks cannot overlap or block host shutdown waiting for the UI.
                _timer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(250)
                };
                _timer.Tick += OnTick;
            }
            _timer.Start();
            return Task.CompletedTask;
        }

        private void OnTick(object? sender, EventArgs e)
        {
            try
            {
                var settings = IronworksSettings.Instance?.UiSettings;
                var gameProcessId = _chatLookupService.Attached ? _chatLookupService.GameProcessID : 0;
                if (_gameProcessId != gameProcessId)
                {
                    _gameProcessId = gameProcessId;
                    _missingWindowRetryTicks = 0;
                    _gameWindow = gameProcessId > 0
                        ? NativeWindowMethods.FindProcessWindow(gameProcessId)
                        : IntPtr.Zero;
                }
                else if (gameProcessId > 0 && NativeWindowMethods.GetProcessId(_gameWindow) != gameProcessId)
                {
                    // Throttle EnumWindows retries while the game window handle is not yet available.
                    if (_gameWindow != IntPtr.Zero || _missingWindowRetryTicks++ % 4 == 0)
                    {
                        _gameWindow = NativeWindowMethods.FindProcessWindow(gameProcessId);
                    }
                }
                else if (gameProcessId == 0)
                {
                    _gameWindow = IntPtr.Zero;
                }

                var action = GameWindowFollowPolicy.Decide(
                    settings?.FollowGameWindow == true,
                    _gameWindow != IntPtr.Zero,
                    NativeWindowMethods.IsIconic(_gameWindow),
                    NativeWindowMethods.GetProcessId(NativeWindowMethods.GetForegroundWindow()),
                    gameProcessId,
                    Environment.ProcessId);
                if (action == GameWindowFollowAction.Keep)
                {
                    return;
                }

                if (action == GameWindowFollowAction.Restore && _lastAppliedAction == GameWindowFollowAction.Restore)
                {
                    return;
                }

                _lastAppliedAction = action;

                var app = Application.Current;
                if (app == null)
                {
                    return;
                }

                // Polling must not construct or show disabled overlays.
                foreach (Window window in app.Windows)
                {
                    if (window is not (MainWindow or ChatWindow or DialogueWindow))
                    {
                        continue;
                    }

                    if (window is ChatWindow or DialogueWindow)
                    {
                        TranslationWindowVisibility.SetSuppressed(window,
                            action == GameWindowFollowAction.Minimize);
                        continue;
                    }
                    if (!_windowStates.TryGetValue(window, out var state))
                    {
                        state = new AutomaticWindowState();
                        _windowStates.Add(window, state);
                        window.Closed += (_, _) => _windowStates.Remove(window);
                    }

                    var nextState = state.Update(window.IsVisible, window.WindowState,
                        action == GameWindowFollowAction.Minimize);
                    if (nextState.HasValue)
                    {
                        try
                        {
                            NativeWindowMethods.SetWindowStateWithoutActivation(window, nextState.Value);
                        }
                        catch (Win32Exception ex)
                        {
                            Log.Warning(ex, "Failed to update automatic window state.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Error in MinimizationLookupService timer tick.");
            }
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Dispose();
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            if (_timer != null)
            {
                _timer.Stop();
                _timer.Tick -= OnTick;
                _timer = null;
            }
            GC.SuppressFinalize(this);
        }
    }
}
