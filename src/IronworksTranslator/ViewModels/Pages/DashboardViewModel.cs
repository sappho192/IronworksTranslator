using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.ReleaseNotes;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services;
using IronworksTranslator.Services.FFXIV;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Aspect;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.Utils.UI;
using IronworksTranslator.Views.Windows;
using MdXaml;
using Microsoft.Extensions.Hosting;
using Serilog;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Documents;
using WpfScreenHelper;

namespace IronworksTranslator.ViewModels.Pages
{
    public partial class DashboardViewModel : ObservableRecipient, IDisposable
    {
        private readonly AppUpdateService? _appUpdateService;
        private readonly GitHubReleaseNotesService? _releaseNotesService;
        private readonly ChatLookupService? _chatLookupService;
        private readonly UISettings? _observedUiSettings;
        private readonly ChatUISettings? _observedChatUiSettings;
        private readonly SemaphoreSlim _releaseNotesLoadLock = new(1, 1);
        private readonly StartupReleaseNotesPrompt _startupReleaseNotesPrompt = new();
        private readonly StartupMiLMMTUpgradePrompt _startupMiLMMTUpgradePrompt = new();
        private int _releaseNotesLoaded;
        private bool _isApplyingDialogueVisibilityToggle;
        private int _disposed;

        [ObservableProperty]
        private bool _isTranslatorActive = false;

        [ObservableProperty]
        private string _translatorToogleState = Localizer.GetString("dashboard.translator.disabled");
        [ObservableProperty]
        private string _translatorToogleStateDescription = Localizer.GetString("dashboard.translator.disabled.description");
        [ObservableProperty]
        private string _translatorIcon = "DesktopSpeakerOff20";

        [ObservableProperty]
        private bool _isChatWindowVisible = true;

#pragma warning disable CS8602
        [ObservableProperty]
        private bool _isDialogueWindowVisible = DialogueWindow.IsDialogueWindowEffectivelyVisible(
            IronworksSettings.Instance?.UiSettings,
            IronworksSettings.Instance?.ChatUiSettings);
        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private bool _isChildWindowDraggable = IronworksSettings.Instance?.ChatUiSettings?.IsDraggable ?? true;
        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private bool _isChildWindowResizable = IronworksSettings.Instance?.ChatUiSettings?.IsResizable ?? true;
#pragma warning restore CS8602

        [ObservableProperty]
        private string _releaseNotesStatus =
            Localizer.GetString("dashboard.releases.loading");

        public ObservableCollection<GitHubReleaseNote> RecentReleaseNotes { get; } = [];

        public string ReleaseNotesHeading => string.Format(
            Localizer.GetString("dashboard.releases.title"),
            BuildInfo.ReleaseChannel.DisplayName);

        public DashboardViewModel(
            AppUpdateService appUpdateService,
            GitHubReleaseNotesService releaseNotesService,
            ChatLookupService chatLookupService)
            : this(
                appUpdateService,
                releaseNotesService,
                chatLookupService,
                IronworksSettings.Instance?.UiSettings,
                IronworksSettings.Instance?.ChatUiSettings)
        {
        }

        internal DashboardViewModel(
            UISettings? uiSettings,
            ChatUISettings? chatUiSettings)
            : this(null, null, null, uiSettings, chatUiSettings)
        {
        }

        private DashboardViewModel(
            AppUpdateService? appUpdateService,
            GitHubReleaseNotesService? releaseNotesService,
            ChatLookupService? chatLookupService,
            UISettings? uiSettings,
            ChatUISettings? chatUiSettings)
        {
            _appUpdateService = appUpdateService;
            _releaseNotesService = releaseNotesService;
            _chatLookupService = chatLookupService;
            _observedUiSettings = uiSettings;
            _observedChatUiSettings = chatUiSettings;
            if (_observedUiSettings != null)
            {
                _observedUiSettings.PropertyChanged += OnDialogueVisibilitySettingsChanged;
            }
            if (_observedChatUiSettings != null)
            {
                _observedChatUiSettings.PropertyChanged += OnDialogueVisibilitySettingsChanged;
            }
            IsDialogueWindowVisible = DialogueWindow.IsDialogueWindowEffectivelyVisible(
                _observedUiSettings,
                _observedChatUiSettings);
            IsTranslatorActive = _chatLookupService?.Attached == true;
            InitTranslatorToggle();
        }

        private void OnDialogueVisibilitySettingsChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (Volatile.Read(ref _disposed) != 0 || _isApplyingDialogueVisibilityToggle)
            {
                return;
            }

            if (e.PropertyName is not (nameof(ChatUISettings.ShowDialogueInChat) or nameof(UISettings.DialogueWindowVisible)))
            {
                return;
            }

            SyncDialogueWindowVisibleState();
        }

        internal void SyncDialogueWindowVisibleState()
        {
            var effectiveVisible = DialogueWindow.IsDialogueWindowEffectivelyVisible(
                _observedUiSettings ?? IronworksSettings.Instance?.UiSettings,
                _observedChatUiSettings ?? IronworksSettings.Instance?.ChatUiSettings);

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() =>
                {
                    if (Volatile.Read(ref _disposed) == 0)
                    {
                        IsDialogueWindowVisible = effectiveVisible;
                    }
                });
                return;
            }

            IsDialogueWindowVisible = effectiveVisible;
        }

        public void HandleDialogueWindowClosedByUser()
        {
            var uiSettings = _observedUiSettings ?? IronworksSettings.Instance?.UiSettings;
            if (uiSettings != null)
            {
                uiSettings.DialogueWindowVisible = false;
            }

            IsDialogueWindowVisible = false;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (_observedUiSettings != null)
            {
                _observedUiSettings.PropertyChanged -= OnDialogueVisibilitySettingsChanged;
            }

            if (_observedChatUiSettings != null)
            {
                _observedChatUiSettings.PropertyChanged -= OnDialogueVisibilitySettingsChanged;
            }
        }

        public async Task LoadReleaseNotesAsync(CancellationToken cancellationToken = default)
        {
            await _releaseNotesLoadLock.WaitAsync(cancellationToken);
            try
            {
                if (Volatile.Read(ref _releaseNotesLoaded) != 0 || _releaseNotesService == null)
                    return;

                ReleaseNotesStatus = Localizer.GetString("dashboard.releases.loading");
                var releases = await _releaseNotesService.GetRecentAsync(
                    BuildInfo.ReleaseChannel,
                    cancellationToken);
                RecentReleaseNotes.Clear();
                foreach (var release in releases)
                {
                    RecentReleaseNotes.Add(release);
                }

                ReleaseNotesStatus = releases.Count == 0
                    ? Localizer.GetString("dashboard.releases.empty")
                    : string.Empty;
                Volatile.Write(ref _releaseNotesLoaded, 1);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                ReleaseNotesStatus = string.Empty;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to load recent GitHub release notes.");
                ReleaseNotesStatus = Localizer.GetString("dashboard.releases.failed");
            }
            finally
            {
                _releaseNotesLoadLock.Release();
            }
        }

        [RelayCommand]
        private async Task OnShowReleaseNotesAsync(GitHubReleaseNote? release)
        {
            if (release == null)
            {
                return;
            }

            var markdown = string.IsNullOrWhiteSpace(release.Body)
                ? Localizer.GetString("dashboard.releases.no_notes")
                : release.Body;
            FlowDocument document;
            try
            {
                document = new Markdown().Transform(markdown);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to render GitHub release notes as Markdown.");
                document = new FlowDocument(new Paragraph(new Run(markdown)));
            }

            document.FontFamily = new System.Windows.Media.FontFamily("sans-serif");
            document.ColumnWidth = double.PositiveInfinity;
            document.PagePadding = new Thickness(0);
            var releaseNotesViewer = new RichTextBox
            {
                Document = document,
                Height = 440,
                IsDocumentEnabled = true,
                IsReadOnly = true,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            releaseNotesViewer.Loaded += (_, _) =>
            {
                releaseNotesViewer.CaretPosition = document.ContentStart;
                releaseNotesViewer.ScrollToHome();
            };
            var messageBox = new Wpf.Ui.Controls.MessageBox
            {
                Title = release.DisplayTitle,
                Width = 700,
                Content = releaseNotesViewer,
                CloseButtonText = Localizer.GetString("dashboard.releases.close"),
            };

            await messageBox.ShowDialogAsync();
        }

        [TraceMethod]
        public async Task RunStartupPromptsAsync()
        {
            var uiSettings = IronworksSettings.Instance?.UiSettings;
            if (uiSettings == null)
            {
                Log.Error("Startup prompts skipped because UI settings are not loaded.");
                return;
            }

            if (!uiSettings.IsTosDisplayed)
            {
                var acceptedTos = await ShowTosDialogAsync();
                if (!acceptedTos)
                {
                    return;
                }
            }

            await _startupReleaseNotesPrompt.ShowIfNeededAsync(
                uiSettings,
                BuildInfo.ReleaseVersion,
                async () =>
                {
                    await LoadReleaseNotesAsync();
                    return RecentReleaseNotes.FirstOrDefault();
                },
                OnShowReleaseNotesAsync);

            await RunStartupMiLMMTUpgradePromptAsync();

            if (_appUpdateService != null)
            {
                await _appUpdateService.CheckForUpdatesWithPromptAsync();
            }
        }

        private async Task RunStartupMiLMMTUpgradePromptAsync()
        {
            var translatorSettings = IronworksSettings.Instance?.TranslatorSettings;
            if (translatorSettings == null)
            {
                return;
            }

            var targetProfile = AnyderModelProfiles.GetCurrent();
            await _startupMiLMMTUpgradePrompt.RunIfNeededAsync(
                translatorSettings.TranslatorEngine,
                targetProfile,
                profile => File.Exists(profile.FilePath),
                ConfirmMiLMMTUpgradeFromLegacyAsync,
                ConfirmMissingMiLMMTDownloadAsync,
                profile => DownloadMiLMMTModelForStartup(translatorSettings.TranslatorEngine, profile),
                ConfirmLegacyMiLMMTCleanupAsync,
                DeleteLegacyMiLMMTModelsAsync,
                FallbackToPapagoFromStartup);
        }

        private static async Task<bool> ConfirmMiLMMTUpgradeFromLegacyAsync(
            LocalModelProfile targetProfile,
            IReadOnlyList<LocalModelProfile> legacyProfiles)
        {
            var message = string.Format(
                Localizer.GetString("milmmt.upgrade.description"),
                targetProfile.DisplayName,
                targetProfile.FileSize / 1024d / 1024d / 1024d);
            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = Localizer.GetString("milmmt.upgrade.title"),
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 420,
                },
                IsPrimaryButtonEnabled = true,
                PrimaryButtonText = Localizer.GetString("milmmt.upgrade.download_now"),
                CloseButtonText = Localizer.GetString("milmmt.upgrade.later"),
            };

            var result = await dialog.ShowDialogAsync();
            return result == Wpf.Ui.Controls.MessageBoxResult.Primary;
        }

        private static async Task<bool> ConfirmMissingMiLMMTDownloadAsync(LocalModelProfile targetProfile)
        {
            var message = string.Format(
                Localizer.GetString("milmmt.missing.description"),
                targetProfile.DisplayName,
                targetProfile.FileSize / 1024d / 1024d / 1024d);
            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = Localizer.GetString("settings.translator.engine"),
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 420,
                },
                IsPrimaryButtonEnabled = true,
                PrimaryButtonText = Localizer.GetString("milmmt.upgrade.download_now"),
                CloseButtonText = Localizer.GetString("cancel"),
            };

            var result = await dialog.ShowDialogAsync();
            return result == Wpf.Ui.Controls.MessageBoxResult.Primary;
        }

        private static bool DownloadMiLMMTModelForStartup(TranslatorEngine engine, LocalModelProfile targetProfile)
        {
            var window = new InitializationWindow(engine, targetProfile);
            window.ShowDialog();
            var succeeded = window.Succeeded && File.Exists(targetProfile.FilePath);
            App.GetService<SettingsViewModel>()?.RefreshMiLMMTProfileSummary();
            return succeeded;
        }

        private static async Task<bool> ConfirmLegacyMiLMMTCleanupAsync(
            IReadOnlyList<LocalModelProfile> legacyProfiles,
            long totalBytes)
        {
            var message = string.Format(
                Localizer.GetString("milmmt.upgrade.cleanup.description"),
                legacyProfiles.Count,
                totalBytes / 1024d / 1024d / 1024d);
            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = Localizer.GetString("milmmt.upgrade.cleanup.title"),
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 420,
                },
                IsPrimaryButtonEnabled = true,
                PrimaryButtonText = Localizer.GetString("settings.translator.engine.milmmt.delete"),
                CloseButtonText = Localizer.GetString("milmmt.upgrade.cleanup.keep"),
            };

            var result = await dialog.ShowDialogAsync();
            return result == Wpf.Ui.Controls.MessageBoxResult.Primary;
        }

        private static async Task DeleteLegacyMiLMMTModelsAsync(IReadOnlyList<LocalModelProfile> legacyProfiles)
        {
            var translator = App.GetService<MiLMMTTranslator>();
            await MiLMMTModelStorageService.DeleteModelFilesBestEffortAsync(
                legacyProfiles,
                path => translator != null
                    ? translator.UnloadModelIfLoadedAsync(path)
                    : Task.CompletedTask);

            App.GetService<SettingsViewModel>()?.RefreshMiLMMTProfileSummary();
        }

        private static void FallbackToPapagoFromStartup()
        {
            App.GetService<SettingsViewModel>()?.ApplyTranslatorFallback(TranslatorEngine.Papago, null);
        }

        [TraceMethod]
        private async Task<bool> ShowTosDialogAsync()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var cultureInfo = Localizer.GetCulture();
            string ns = "IronworksTranslator.Resources.Strings";
            string tosFilename = cultureInfo.Name switch
            {
                "ko-KR" => $"{ns}.terms-and-privacy-policy-ko.md",
                _ => $"{ns}.terms-and-privacy-policy-en.md",
            };
            using var stream = assembly.GetManifestResourceStream(tosFilename);
            if (stream == null)
            {
                Log.Fatal("Failed to load TOS file: {TOSFilename}", tosFilename);
                MessageBox.Show(Localizer.GetString("dashboard.tos.file.notfound"),
                    Localizer.GetString("dashboard.tos.file.notfound.title"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
                App.RequestShutdown();
                return false;
            }
            using var reader = new StreamReader(stream);
            string tos = reader.ReadToEnd();

            var markdownEngine = new Markdown();
            FlowDocument document = markdownEngine.Transform(tos);
            document.FontFamily = new System.Windows.Media.FontFamily("sans-serif");
            var scrollViewer = new ScrollViewer
            {
                Content = new RichTextBox
                {
                    Document = document,
                    IsReadOnly = true,
                },
            };
            var tosMessageBox = new Wpf.Ui.Controls.MessageBox
            {
                Title = Localizer.GetString("dashboard.tos.title"),
                Content = scrollViewer,
                IsPrimaryButtonEnabled = true,
                PrimaryButtonText = Localizer.GetString("accept"),
                CloseButtonText = Localizer.GetString("decline")
            };
            var tosResult = await tosMessageBox.ShowDialogAsync();
            if (tosResult == Wpf.Ui.Controls.MessageBoxResult.Primary)
            {
#pragma warning disable CS8602
                IronworksSettings.Instance.UiSettings.IsTosDisplayed = true;
#pragma warning restore CS8602
                return true;
            }

            App.RequestShutdown();
            return false;
        }

        [TraceMethod]
        [RelayCommand]
        public void OnTranslatorToggle()
        {
            InitTranslatorToggle();
            if (IsTranslatorActive)
            {
                _chatLookupService?.Initialize();
            }
            else
            {
                _chatLookupService?.Destruct();
            }
        }

        public void InitTranslatorToggle()
        {
            if (IsTranslatorActive)
            {
                TranslatorToogleState = Localizer.GetString("dashboard.translator.enabled");
                TranslatorToogleStateDescription = Localizer.GetString("dashboard.translator.enabled.description");
                TranslatorIcon = "DesktopSpeaker20";
            }
            else
            {
                TranslatorToogleState = Localizer.GetString("dashboard.translator.disabled");
                TranslatorToogleStateDescription = Localizer.GetString("dashboard.translator.disabled.description");
                TranslatorIcon = "DesktopSpeakerOff20";
            }
        }

        [TraceMethod]
        [RelayCommand]
        public void OnChatWindowVisibilityToggle()
        {
            var chatWindow = App.GetService<ChatWindow>();
            if (chatWindow != null)
            {
                TranslationWindowVisibility.SetVisible(chatWindow, IsChatWindowVisible);
            }
        }

        [TraceMethod]
        [RelayCommand]
        public Task OnDialogueWindowVisibilityToggleAsync()
        {
            return ApplyDialogueWindowVisibilityToggleAsync(
                _observedUiSettings ?? IronworksSettings.Instance?.UiSettings,
                _observedChatUiSettings ?? IronworksSettings.Instance?.ChatUiSettings,
                ConfirmDisableDialogueInChatAsync,
                visible =>
                {
                    var dialogueWindow = App.GetService<DialogueWindow>();
                    if (dialogueWindow != null)
                    {
                        TranslationWindowVisibility.SetVisible(dialogueWindow, visible);
                    }
                });
        }

        internal async Task ApplyDialogueWindowVisibilityToggleAsync(
            UISettings? uiSettings,
            ChatUISettings? chatUiSettings,
            Func<Task<bool>> confirmDisableDialogueInChatAsync,
            Action<bool> setWindowVisible)
        {
            if (IsDialogueWindowVisible)
            {
                if (chatUiSettings?.ShowDialogueInChat == true)
                {
                    var confirmed = await confirmDisableDialogueInChatAsync();
                    if (!confirmed)
                    {
                        IsDialogueWindowVisible = false;
                        setWindowVisible(false);
                        return;
                    }

                    _isApplyingDialogueVisibilityToggle = true;
                    try
                    {
                        if (uiSettings != null)
                        {
                            uiSettings.DialogueWindowVisible = true;
                        }

                        chatUiSettings.ShowDialogueInChat = false;
                    }
                    finally
                    {
                        _isApplyingDialogueVisibilityToggle = false;
                    }
                }
                else if (uiSettings != null)
                {
                    uiSettings.DialogueWindowVisible = true;
                }

                IsDialogueWindowVisible = true;
                setWindowVisible(true);
            }
            else
            {
                if (chatUiSettings?.ShowDialogueInChat != true && uiSettings != null)
                {
                    uiSettings.DialogueWindowVisible = false;
                }

                IsDialogueWindowVisible = false;
                setWindowVisible(false);
            }
        }

        private static async Task<bool> ConfirmDisableDialogueInChatAsync()
        {
            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = Localizer.GetString("dashboard.dialogue.show"),
                Content = new TextBlock
                {
                    Text = Localizer.GetString("dashboard.dialogue.show.disable_in_chat.confirm"),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 420,
                },
                IsPrimaryButtonEnabled = true,
                PrimaryButtonText = Localizer.GetString("confirm"),
                CloseButtonText = Localizer.GetString("cancel"),
            };

            var result = await dialog.ShowDialogAsync();
            return result == Wpf.Ui.Controls.MessageBoxResult.Primary;
        }

        [TraceMethod]
        [RelayCommand]
        public void OnChildWindowDraggableToggle()
        {
            var chatWindow = App.GetService<ChatWindow>();
            var dialogueWindow = App.GetService<DialogueWindow>();
            if (IsChildWindowDraggable)
            {
                chatWindow.ViewModel.IsDraggable = true;
                dialogueWindow.ViewModel.IsDraggable = true;
            }
            else
            {
                chatWindow.ViewModel.IsDraggable = false;
                dialogueWindow.ViewModel.IsDraggable = false;
            }
        }

        [TraceMethod]
        [RelayCommand]
        public void OnChildWindowResizableToggle()
        {
            var chatWindow = App.GetService<ChatWindow>();
            var dialogueWindow = App.GetService<DialogueWindow>();
            if (IsChildWindowResizable)
            {
                chatWindow.ResizeMode = ResizeMode.CanResizeWithGrip;
                dialogueWindow.ResizeMode = ResizeMode.CanResizeWithGrip;
            }
            else
            {
                chatWindow.ResizeMode = ResizeMode.NoResize;
                dialogueWindow.ResizeMode = ResizeMode.NoResize;
            }
        }

        [TraceMethod]
        [RelayCommand]
        public void OnResetChatWindowPosition()
        {
            var chatWindow = App.GetService<ChatWindow>();
            WindowHelper.SetWindowPosition(chatWindow, WpfScreenHelper.Enum.WindowPositions.Center, Screen.PrimaryScreen);
        }

        [TraceMethod]
        [RelayCommand]
        public void OnResetDialogueWindowPosition()
        {
            var dialogueWindow = App.GetService<DialogueWindow>();
            WindowHelper.SetWindowPosition(dialogueWindow, WpfScreenHelper.Enum.WindowPositions.Center, Screen.PrimaryScreen);
        }

    }
}
