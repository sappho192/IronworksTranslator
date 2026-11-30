using IronworksTranslator.Services;
using IronworksTranslator.Services.FFXIV;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Cloudflare;
using IronworksTranslator.Utils.Logging;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.Utils.UI;
using IronworksTranslator.ViewModels.Pages;
using IronworksTranslator.ViewModels.Windows;
using IronworksTranslator.Views.Pages;
using IronworksTranslator.Views.Windows;
using Lepo.i18n.DependencyInjection;
using Lepo.i18n.Yaml;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using Wpf.Ui;
using Wpf.Ui.Abstractions;

namespace IronworksTranslator
{
#pragma warning disable CS8602, CS8603, CS8604
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App
    {
        // The.NET Generic Host provides dependency injection, configuration, logging, and other services.
        // https://docs.microsoft.com/dotnet/core/extensions/generic-host
        // https://docs.microsoft.com/dotnet/core/extensions/dependency-injection
        // https://docs.microsoft.com/dotnet/core/extensions/configuration
        // https://docs.microsoft.com/dotnet/core/extensions/logging
        private static readonly Lazy<IHost> _host = new(BuildHost);

        private static IHost BuildHost()
        {
            return Host
            .CreateDefaultBuilder()
            .ConfigureAppConfiguration(c => { c.SetBasePath(Path.GetDirectoryName(AppContext.BaseDirectory)); })
            .ConfigureServices((context, services) =>
            {
                services.AddHostedService<ApplicationHostService>();
                services.AddSingleton<ChatLookupService>();
                services.AddHostedService(sp => sp.GetRequiredService<ChatLookupService>());
                services.AddHostedService<MinimizationLookupService>();

                // Add i18n
                services.AddStringLocalizer(b =>
                {
                    b.FromYaml(Assembly.GetExecutingAssembly(), "Resources/Strings/ko-KR.yaml", new("ko-KR"));
                    b.FromYaml(Assembly.GetExecutingAssembly(), "Resources/Strings/en-US.yaml", new("en-US"));
                });
                Localizer.ChangeLanguage("ko-KR");

                // Page resolver service
                services.AddSingleton<INavigationViewPageProvider, PageService>();

                // Theme manipulation
                services.AddSingleton<IThemeService, ThemeService>();

                // TaskBar manipulation
                services.AddSingleton<ITaskBarService, TaskBarService>();

                // Service containing navigation, same as INavigationWindow... but without window
                services.AddSingleton<INavigationService, NavigationService>();
                services.AddSingleton<AppUpdateService>();
                services.AddSingleton<GitHubReleaseNotesService>();

                // Dialog manipulation
                services.AddSingleton<IContentDialogService, ContentDialogService>();

                // Main window with navigation
                services.AddSingleton<INavigationWindow, MainWindow>();
                services.AddSingleton<MainWindowViewModel>();

                services.AddSingleton<DashboardPage>();
                services.AddSingleton<DashboardViewModel>();
#if DEBUG
                services.AddSingleton<DeveloperPage>();
                services.AddSingleton<DeveloperViewModel>();
#endif
                services.AddSingleton<ComposeViewModel>();
                services.AddSingleton<SettingsPage>();
                services.AddSingleton<SettingsViewModel>();

                // Chat window
                services.AddSingleton<ChatWindow>();
                services.AddSingleton<ChatWindowViewModel>();

                services.AddSingleton<DialogueWindow>();
                services.AddSingleton<DialogueWindowViewModel>();

                // Translator stuff
                services.AddSingleton<BiggsWorker>();
                services.AddSingleton<ModelDownloadService>();
                services.AddSingleton<MiLMMTGlossaryService>();
                services.AddSingleton<PapagoTranslator>();
                services.AddSingleton<DeepLAPITranslator>();
                services.AddSingleton<MiLMMTTranslator>();
                services.AddSingleton<ITranslationDispatcher, TranslationDispatcher>();
                services.AddSingleton<TranslatorFallbackService>();
                services.AddSingleton<TranslationReportService>();
            }).Build();
        }

        private static int _hostStopStarted;
        private static int _shutdownRequested;
        private static int _isShowingUnhandledExceptionDialog;

        internal static bool IsShutdownRequested => Volatile.Read(ref _shutdownRequested) != 0;

        [STAThread]
        private static void Main(string[] args)
        {
            var app = new App();
            app.InitializeComponent();
            app.Run();
        }

        /// <summary>
        /// Gets registered service.
        /// </summary>
        /// <typeparam name="T">Type of the service to get.</typeparam>
        /// <returns>Instance of the service or <see langword="null"/>.</returns>
        public static T GetService<T>()
            where T : class
        {
            return _host.Value.Services.GetService(typeof(T)) as T;
        }

        public static IEnumerable<T> GetServices<T>()
            where T : class
        {
            return _host.Value.Services.GetServices<T>();
        }

        /// <summary>
        /// Occurs when the application is loading.
        /// </summary>
        private async void OnStartup(object sender, StartupEventArgs e)
        {
            try
            {
                InitLogger();
                SetupUnhandledExceptionHandlers();

                await _host.Value.StartAsync();
                if (IsShutdownRequested)
                {
                    return;
                }

                // Eagerly create the fallback service so it observes translator failures from the first request.
                _ = GetService<TranslatorFallbackService>();
                var chatWindow = GetService<ChatWindow>();
                TranslationWindowVisibility.SetVisible(chatWindow, true);
                var dialogueWindow = GetService<DialogueWindow>();
                BootWatchDog();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Application startup failed; the application will exit.");
                await StartupFailureHandler.HandleAsync(
                    ShowStartupFailureMessage,
                    () => StopHostOnceAsync("Application startup failure"),
                    exitCode => Current?.Shutdown(exitCode),
                    (secondaryException, stage) =>
                        Log.Error(
                            secondaryException,
                            "Secondary failure while handling application startup failure. Stage: {Stage}",
                            stage));
            }
        }

        private static void ShowStartupFailureMessage()
        {
            var title = GetLocalizedStringOrFallback(
                "app.startup.failed.title",
                "IronworksTranslator startup error");
            var message = GetLocalizedStringOrFallback(
                "app.startup.failed.description",
                "IronworksTranslator could not start and will now close. " +
                "Please report the most recent encrypted log file in the logs folder.");

            MessageBox.Show(
                message,
                title,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        private static string GetLocalizedStringOrFallback(string key, string fallback)
        {
            try
            {
                var localized = Localizer.GetString(key);
                return string.IsNullOrWhiteSpace(localized) ? fallback : localized;
            }
            catch (Exception ex)
            {
                Log.Warning(
                    ex,
                    "Failed to resolve localized startup failure text. ResourceKey: {ResourceKey}",
                    key);
                return fallback;
            }
        }

        private static void BootWatchDog()
        {
            var watchDogPath = Path.Combine(AppContext.BaseDirectory, "WatchDogMain.exe");
            if (!File.Exists(watchDogPath))
            {
                Log.Warning("WatchDog executable not found at {WatchDogPath}; continuing without WatchDog.", watchDogPath);
                return;
            }

            try
            {
                var pid = Environment.ProcessId;
                var info = new ProcessStartInfo
                {
                    FileName = watchDogPath,
                    Arguments = $"{pid}",
                    WorkingDirectory = AppContext.BaseDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var process = Process.Start(info);
                if (process == null)
                {
                    Log.Warning("Failed to start WatchDog process from {WatchDogPath}.", watchDogPath);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to launch WatchDog process; continuing without WatchDog.");
            }
        }

        private void SetupUnhandledExceptionHandlers()
        {
            // Catch exceptions from all threads in the AppDomain.
            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
                ShowUnhandledException(
                    args.ExceptionObject as Exception,
                    "AppDomain.CurrentDomain.UnhandledException",
                    args.IsTerminating);

            // Catch exceptions from each AppDomain that uses a task scheduler for async operations.
            // These surface on the finalizer thread long after the faulting task (e.g. PuppeteerSharp
            // internals of a closed Chromium page) and never terminate the app once observed, so
            // log them only. Showing a dialog per exception flooded users during a Papago outage.
            TaskScheduler.UnobservedTaskException += (sender, args) =>
            {
                Log.Error(args.Exception, "TaskScheduler.UnobservedTaskException");
                args.SetObserved();
            };

            // Catch exceptions from a single specific UI dispatcher thread.
            Dispatcher.UnhandledException += (sender, args) =>
            {
                if (!Debugger.IsAttached)
                {
                    args.Handled = true;
                    ShowUnhandledException(args.Exception, "Dispatcher.UnhandledException");
                }
            };
        }

        private static void ShowUnhandledException(
            Exception? e,
            string unhandledExceptionType,
            bool isTerminating = false)
        {
            Log.Error(e, "Unhandled exception from {UnhandledExceptionType}", unhandledExceptionType);

            var messageBoxTitle = GetLocalizedStringOrFallback("app.exception.title", "Error");
            var messageBoxMessage = GetLocalizedStringOrFallback(
                "app.exception.description",
                "An unexpected error occurred.");
            var messageBoxButtons = MessageBoxButton.OK;

            if (Interlocked.CompareExchange(ref _isShowingUnhandledExceptionDialog, 1, 0) == 0)
            {
                var t = new Thread(() =>
                {
                    try
                    {
                        MessageBox.Show(messageBoxMessage, messageBoxTitle, messageBoxButtons);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _isShowingUnhandledExceptionDialog, 0);
                    }
                })
                {
                    IsBackground = !isTerminating
                };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }

            if (isTerminating)
            {
                Log.CloseAndFlush();
            }
        }

        /// <summary>
        /// Occurs when the application is closing.
        /// </summary>
        private void OnExit(object sender, ExitEventArgs e)
        {
            Log.Information(
                "OnExit: IronworksTranslator is closing. ExitCode: {ExitCode}",
                e.ApplicationExitCode);

            try
            {
                Task.Run(() => StopHostOnceAsync("Application.OnExit")).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "OnExit: Unexpected failure while stopping host.");
            }

            IronworksTranslator.Models.Settings.IronworksSettings.FlushPendingSave();

            Log.Information("OnExit: IronworksTranslator closed.");
            Log.CloseAndFlush();
        }

        public static void RequestShutdown(
            [CallerMemberName] string caller = "",
            [CallerFilePath] string filePath = "",
            [CallerLineNumber] int lineNumber = 0)
        {
            if (Interlocked.Exchange(ref _shutdownRequested, 1) != 0)
            {
                Log.Information(
                    "RequestShutdown ignored because shutdown is already requested. Caller: {Caller} ({File}:{Line})",
                    caller,
                    Path.GetFileName(filePath),
                    lineNumber);
                return;
            }

            Log.Information(
                "RequestShutdown requested by {Caller} ({File}:{Line}).",
                caller,
                Path.GetFileName(filePath),
                lineNumber);

            var app = Current;
            var dispatcher = app?.Dispatcher;
            if (app == null || dispatcher == null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            if (dispatcher.CheckAccess())
            {
                app.Shutdown();
            }
            else
            {
                dispatcher.BeginInvoke(new Action(app.Shutdown));
            }
        }

        private static async Task StopHostOnceAsync(string reason)
        {
            if (Interlocked.Exchange(ref _hostStopStarted, 1) != 0)
            {
                Log.Debug("Host stop already started. Reason: {Reason}", reason);
                return;
            }

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (_host.IsValueCreated)
                {
                    await _host.Value.StopAsync(cts.Token);
                }
            }
            catch (OperationCanceledException ex)
            {
                Log.Warning(ex, "Timed out while stopping host. Reason: {Reason}", reason);
            }
            catch (ObjectDisposedException ex)
            {
                Log.Warning(ex, "Host was already disposed. Reason: {Reason}", reason);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to stop host. Reason: {Reason}", reason);
            }

            try
            {
                if (_host.IsValueCreated)
                {
                    _host.Value.Dispose();
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to dispose host. Reason: {Reason}", reason);
            }
        }

        private static void InitLogger()
        {
            /*
             Enabled Log levels: Debug, Information, Warning, Error, Fatal
             Disabled Log levels: Verbose
             */

            // Logging
            AppPaths.EnsureDirectories();
            var date = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var logFilePathWithoutExtension = Path.Combine(AppPaths.LogsDirectory, date);
            var encryptedLogPath = $"{logFilePathWithoutExtension}.iwlog";
            var encryptedLogSink = new EncryptedLogSink(
                encryptedLogPath,
                EncryptedLogResources.LoadPublicKeyPem());
            var loggerConfiguration = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .WriteTo.Sink(encryptedLogSink);
#if DEBUG
            loggerConfiguration.WriteTo.File($"{logFilePathWithoutExtension}.txt");
#endif
            Log.Logger = loggerConfiguration.CreateLogger();
            Log.Information(
                "IronworksTranslator {Version} started. ReleaseChannel: {ReleaseChannel}, VelopackChannel: {VelopackChannel}",
                Assembly.GetExecutingAssembly().GetName().Version.ToString(3),
                BuildInfo.ReleaseChannel.DisplayName,
                BuildInfo.ReleaseChannel.VelopackChannel);
#if !DEBUG
            LegacyLogMigrator.MigrateLegacyTextLogs(AppPaths.LogsDirectory);
#endif
            LegacyLogMigrator.PruneOldEncryptedLogs(AppPaths.LogsDirectory, activeLogFilePath: encryptedLogPath);
        }


    }
#pragma warning restore CS8602, CS8603, CS8604
}
