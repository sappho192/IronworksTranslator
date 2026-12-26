using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services;
using IronworksTranslator.Services.FFXIV;
using IronworksTranslator.ViewModels.Windows;
using IronworksTranslator.ViewModels.Dialogs;
using Serilog;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WpfScreenHelper;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.Utils.UI;

namespace IronworksTranslator.Views.Windows
{
    /// <summary>
    /// DialogueWindow.xaml에 대한 상호 작용 논리
    /// </summary>
    public partial class DialogueWindow : Window, IDisposable
    {
        public DialogueWindowViewModel ViewModel { get; }

        private readonly DispatcherTimer _resizeEndTimer = new();
        private readonly DispatcherTimer _repositionEndTimer = new();

        private readonly Timer chatboxTimer;
        private const int period = 500;
        private const int MaxDialogueTextLength = 30000;
        private readonly bool _isUiInitialized = false;

        // Semaphore to ensure dialogue messages are processed sequentially
        private readonly SemaphoreSlim _translationSemaphore = new(1, 1);
        private readonly ITranslationDispatcher _translationDispatcher;
        private readonly MiLMMTGlossaryService _glossaryService;
        private readonly TranslationReportService _reportService;
        private readonly List<DialogueSpan> _dialogueSpans = [];
        private TranslationText? _contextMenuTargetDialogue;
        private int _disposed;

        private readonly record struct DialogueSpan(int StartOffset, int EndOffset, TranslationText Text);

        public DialogueWindow(
            DialogueWindowViewModel viewModel,
            ITranslationDispatcher translationDispatcher,
            MiLMMTGlossaryService glossaryService,
            TranslationReportService reportService)
        {
            ViewModel = viewModel;
            _translationDispatcher = translationDispatcher;
            _glossaryService = glossaryService;
            _reportService = reportService;
            DataContext = this;

            InitializeComponent();
            TranslationWindowAltTab.Attach(this, IronworksSettings.Instance!.UiSettings!);

#pragma warning disable CS8602
            TranslationWindowVisibility.SetVisible(
                this,
                IsDialogueWindowEffectivelyVisible(
                    IronworksSettings.Instance.UiSettings,
                    IronworksSettings.Instance.ChatUiSettings));
            if (IronworksSettings.Instance.ChatUiSettings.IsResizable)
            {
                ResizeMode = ResizeMode.CanResizeWithGrip;
            } else
            {
                ResizeMode = ResizeMode.NoResize;
            }
            ChangeDialogueFontSize(IronworksSettings.Instance.ChatUiSettings.DialogueFontSize);

            _resizeEndTimer.Interval = TimeSpan.FromMilliseconds(3000);
            _resizeEndTimer.Tick += ResizeEndTimer_Tick;
            _repositionEndTimer.Interval = TimeSpan.FromMilliseconds(3000);
            _repositionEndTimer.Tick += RepositionEndTimer_Tick;

            IronworksSettings.Instance.ChatUiSettings.PropertyChanged += ChatUiSettings_PropertyChanged;
            _isUiInitialized = true;
            chatboxTimer = new Timer(RefreshDialogueTextBox, null, 0, period);
            Log.Debug($"New RefreshChatbox timer with period {period}ms");
        }

        private void ChatUiSettings_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (Volatile.Read(ref _disposed) != 0 || e.PropertyName != nameof(ChatUISettings.ShowDialogueInChat))
            {
                return;
            }

            if (Dispatcher.HasShutdownStarted)
            {
                return;
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                TranslationWindowVisibility.SetVisible(
                    this,
                    IsDialogueWindowEffectivelyVisible(
                        IronworksSettings.Instance.UiSettings,
                        IronworksSettings.Instance.ChatUiSettings));
            });
        }

        public void ChangeDialogueFontSize(int fontSize)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => ChangeDialogueFontSize(fontSize));
                return;
            }

            tbDialogueTextBox.FontSize = fontSize;
        }

        private void RefreshDialogueTextBox(object? state)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            // Skip if previous dialogue is still being processed
            // This ensures dialogues are displayed in the order they were received
            if (!_translationSemaphore.Wait(0))
            {
                return; // Another translation is in progress, skip this cycle
            }

            if (!ChatQueue.TryDequeueDialogue(out DialogueEntry? entry) || entry == null)
            {
                _translationSemaphore.Release();
                return;
            }

            _ = Task.Run(() => ProcessDialogueAsync(entry));
        }

        internal static bool ShouldTranslateMemoryDialogue(DialogueTranslationMethod method, ChatChannel channel) =>
            method == DialogueTranslationMethod.MemorySearch && channel.Show;

        private async Task ProcessDialogueAsync(DialogueEntry entry)
        {
            try
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                var settings = IronworksSettings.Instance;
                if (settings.TranslatorSettings is not { } translatorSettings)
                    return;

                var channel = settings.ChannelSettings.NpcDialog;
                await DeliverMemoryDialogueAsync(
                    channel, translatorSettings,
                    () => TranslateMemoryDialogueAsync(entry, channel, translatorSettings),
                    ChatWindowViewModel.InvokeOnUiThreadAsync,
                    text =>
                    {
                        if (Volatile.Read(ref _disposed) == 0)
                            AppendDialogueText(DialogueTextFormatter.Format(
                                text.Author, text.TranslatedText ?? text.OriginalText), text);
                    });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error in RefreshDialogueTextBox timer callback");
            }
            finally
            {
                // Always release the semaphore so next dialogue can be processed
                _translationSemaphore.Release();
            }
        }

        internal static async Task DeliverMemoryDialogueAsync(
            ChatChannel channel, TranslatorSettings settings,
            Func<Task<TranslationText?>> translate, Func<Action, Task> invokeOnUi, Action<TranslationText> display)
        {
            if (!ShouldTranslateMemoryDialogue(settings.DialogueTranslationMethod, channel))
                return;

            var text = await translate().ConfigureAwait(false);
            if (text == null)
                return;

            await invokeOnUi(() =>
            {
                // Settings can change during translation or while waiting for the UI thread.
                if (ShouldTranslateMemoryDialogue(settings.DialogueTranslationMethod, channel))
                    display(text);
            });
        }

        private async Task<TranslationText?> TranslateMemoryDialogueAsync(
            DialogueEntry entry, ChatChannel channel, TranslatorSettings settings)
        {
            var msg = FfxivTextSanitizer.SanitizeDialogueText(entry.Text);
            if (msg.Length == 0)
                return null;

            var speaker = FfxivTextSanitizer.SanitizeSpeaker(entry.Speaker);
            var sourceLanguage = channel.MajorLanguage;
            var engine = settings.TranslatorEngine;
            var modelProfile = AnyderModelProfiles.GetEffectiveProfileForEngine(engine);
            var targetLanguage = (TranslationLanguageCode)settings.ClientLanguage;
            var request = new TranslationBatchRequest(msg, (TranslationLanguageCode)sourceLanguage,
                targetLanguage, MiLMMTTranslationKind.Dialogue, speaker);
            var result = await _translationDispatcher.TranslateWithSourceAsync(request, engine).ConfigureAwait(false);
            var translatedSpeaker = await DialogueSpeakerTranslation.TranslateOrOriginalAsync(
                speaker,
                (speakerName, _) => TranslateAsync(speakerName, sourceLanguage, engine),
                CancellationToken.None,
                ex => Log.Warning(
                    ex,
                    "Failed to translate dialogue speaker; using the original speaker."),
                speakerName => _glossaryService.TryResolveNpcName(
                        (TranslationLanguageCode)sourceLanguage,
                        targetLanguage,
                        speakerName,
                        out var officialName)
                        ? officialName
                        : null).ConfigureAwait(false);
            var dialogueText = new TranslationText(
                msg,
                (TranslationLanguageCode)sourceLanguage,
                targetLanguage)
            {
                Author = translatedSpeaker,
                OriginalSpeaker = speaker,
                TranslationKind = MiLMMTTranslationKind.Dialogue,
            };
            ChatWindowViewModel.ApplyTranslationResult(dialogueText, result, engine, modelProfile);
            return dialogueText;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (IronworksSettings.Instance?.ChatUiSettings != null)
            {
                IronworksSettings.Instance.ChatUiSettings.PropertyChanged -= ChatUiSettings_PropertyChanged;
            }

            chatboxTimer.Change(Timeout.Infinite, 0);
            chatboxTimer.Dispose();

            if (!Dispatcher.HasShutdownStarted)
            {
                if (Dispatcher.CheckAccess())
                {
                    _resizeEndTimer.Stop();
                    _repositionEndTimer.Stop();
                }
                else
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        _resizeEndTimer.Stop();
                        _repositionEndTimer.Stop();
                    });
                }
            }
        }

        public void PushDialogueTextBox(DialogueEntry? entry, TranslationText? translationText = null)
        {
            if (entry == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => PushDialogueTextBox(entry, translationText));
                return;
            }

            AppendDialogueText(DialogueTextFormatter.Format(entry.Speaker, entry.Text), translationText);
        }

        private void AppendDialogueText(string dialogue, TranslationText? translationText = null)
        {
            if (IronworksSettings.Instance.ChatUiSettings.ShowDialogueInChat)
            {
                App.GetService<ChatWindowViewModel>().AddDialogue(dialogue, translationText);
                return;
            }

            var separator = $"{Environment.NewLine}{Environment.NewLine}";
            var startOffset = tbDialogueTextBox.Text.Length + separator.Length;
            tbDialogueTextBox.AppendText($"{separator}{dialogue}");
            if (translationText != null)
            {
                _dialogueSpans.Add(new DialogueSpan(startOffset, startOffset + dialogue.Length, translationText));
            }

            TrimDialogueTextBox();
            tbDialogueTextBox.ScrollToEnd();
        }

        private void DialogueTextBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var charIndex = e.CursorLeft < 0 || e.CursorTop < 0
                ? tbDialogueTextBox.CaretIndex
                : tbDialogueTextBox.GetCharacterIndexFromPoint(Mouse.GetPosition(tbDialogueTextBox), snapToText: true);
            _contextMenuTargetDialogue = ResolveDialogueAtIndex(charIndex);
            if (!TranslationReportViewModel.CanReport(_contextMenuTargetDialogue))
            {
                e.Handled = true;
            }
        }

        private TranslationText? ResolveDialogueAtIndex(int charIndex)
        {
            if (_dialogueSpans.Count == 0)
            {
                return null;
            }

            if (charIndex >= 0)
            {
                for (var i = _dialogueSpans.Count - 1; i >= 0; i--)
                {
                    var span = _dialogueSpans[i];
                    if (charIndex >= span.StartOffset && charIndex <= span.EndOffset)
                    {
                        return span.Text;
                    }
                }
            }

            return _dialogueSpans[^1].Text;
        }

        private async void ReportDialogue_Click(object sender, RoutedEventArgs e)
        {
            if (_contextMenuTargetDialogue == null)
            {
                return;
            }

            try
            {
                await _reportService.ShowReportDialogAsync(_contextMenuTargetDialogue);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to open translation report dialog from dialogue window.");
            }
        }

        private void TrimDialogueTextBox()
        {
            var text = tbDialogueTextBox.Text;
            if (text.Length <= MaxDialogueTextLength)
            {
                return;
            }

            var trimStart = text.Length - MaxDialogueTextLength;
            var separator = $"{Environment.NewLine}{Environment.NewLine}";
            var nextSeparator = text.IndexOf(separator, trimStart, StringComparison.Ordinal);
            var removedLength = nextSeparator >= 0
                ? nextSeparator + separator.Length
                : trimStart;
            tbDialogueTextBox.Text = text[removedLength..];
            tbDialogueTextBox.CaretIndex = tbDialogueTextBox.Text.Length;

            if (_dialogueSpans.Count > 0)
            {
                var updatedSpans = new List<DialogueSpan>(_dialogueSpans.Count);
                foreach (var span in _dialogueSpans)
                {
                    if (span.EndOffset <= removedLength)
                    {
                        continue;
                    }

                    updatedSpans.Add(new DialogueSpan(
                        Math.Max(0, span.StartOffset - removedLength),
                        span.EndOffset - removedLength,
                        span.Text));
                }

                _dialogueSpans.Clear();
                _dialogueSpans.AddRange(updatedSpans);
            }
        }

        private Task<string> TranslateAsync(
            string input,
            ClientLanguage channelLanguage,
            TranslatorEngine? translatorEngine = null,
            string? speakerName = null)
        {
            var sourceLanguage = (TranslationLanguageCode)channelLanguage;
            var targetLanguage = (TranslationLanguageCode)IronworksSettings.Instance.TranslatorSettings.ClientLanguage;
            return _translationDispatcher.TranslateAsync(
                input,
                sourceLanguage,
                targetLanguage,
                translatorEngine,
                MiLMMTTranslationKind.Dialogue,
                speakerName,
                CancellationToken.None);
        }

        private void RepositionEndTimer_Tick(object? sender, EventArgs e)
        {
            _repositionEndTimer.Stop();

            if (_isUiInitialized)
            {
                var top = mainWindow.Top;
                var left = mainWindow.Left;

                if (WindowChecker.IsMinimized(top, left) || WindowChecker.IsMaximized(top, left))
                {
                    return;
                }

                if (mainWindow.WindowState.Equals(WindowState.Normal))
                {
                    IronworksSettings.Instance.UiSettings.DialogueWindowTop = top;
                    IronworksSettings.Instance.UiSettings.DialogueWindowLeft = left;
                    IronworksSettings.Instance.UiSettings.DialogueWindowScreen = Screen.FromWindow(mainWindow).DeviceName;
                }
            }
        }

        private void ResizeEndTimer_Tick(object? sender, EventArgs e)
        {
            _resizeEndTimer.Stop();

            IronworksSettings.Instance.UiSettings.DialogueWindowWidth = Width;
            IronworksSettings.Instance.UiSettings.DialogueWindowHeight = Height;
        }
#pragma warning restore CS8602

        internal static bool ShouldAllowWindowClose(bool isShutdownRequested, bool dispatcherHasShutdownStarted)
        {
            return isShutdownRequested || dispatcherHasShutdownStarted;
        }

        internal static bool IsDialogueWindowEffectivelyVisible(
            UISettings? uiSettings,
            ChatUISettings? chatUiSettings)
        {
            return uiSettings?.DialogueWindowVisible == true &&
                   chatUiSettings?.ShowDialogueInChat != true;
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (ShouldAllowWindowClose(App.IsShutdownRequested, Dispatcher.HasShutdownStarted))
            {
                return;
            }

            e.Cancel = true;
            TranslationWindowVisibility.SetVisible(this, false);
            var dashboard = App.GetService<ViewModels.Pages.DashboardViewModel>();
            if (dashboard != null)
            {
                dashboard.HandleDialogueWindowClosedByUser();
            }
            else if (IronworksSettings.Instance?.UiSettings != null)
            {
                IronworksSettings.Instance.UiSettings.DialogueWindowVisible = false;
            }
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            _resizeEndTimer.Stop();
            _resizeEndTimer.Start();
        }

        private void Window_LocationChanged(object sender, EventArgs e)
        {
            _repositionEndTimer.Stop();
            _repositionEndTimer.Start();
        }

#pragma warning disable CS8602
        private void Window_ContentRendered(object sender, EventArgs e)
        {
            double windowTop = IronworksSettings.Instance.UiSettings.DialogueWindowTop;
            double windowLeft = IronworksSettings.Instance.UiSettings.DialogueWindowLeft;
            string? deviceName = IronworksSettings.Instance.UiSettings.DialogueWindowScreen;
            WindowChecker.RestoreWindowPosition(mainWindow, windowTop, windowLeft, deviceName);
        }
#pragma warning restore CS8602
    }
}
