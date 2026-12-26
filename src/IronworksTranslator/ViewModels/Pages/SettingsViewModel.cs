using IronworksTranslator.Helpers;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Aspect;
using ObservableCollections;
using Serilog;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using Wpf.Ui;
using Wpf.Ui.Abstractions.Controls;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Extensions;

namespace IronworksTranslator.ViewModels.Pages
{
#pragma warning disable CS8602
    public partial class SettingsViewModel : ObservableRecipient, INavigationAware, IDisposable
    {
        private bool _isInitialized = false;
        private readonly ChatUISettings? _observedChatUiSettings;
        private int _disposed;
        public TranslatorSettings ComposeSettings => IronworksSettings.Instance.TranslatorSettings!;
        public ComposeViewModel.LanguageOption[] ComposeLanguages => ComposeViewModel.LanguageOptions;


        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private bool _showDialogueInChat = IronworksSettings.Instance.ChatUiSettings.ShowDialogueInChat;

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private bool _followGameWindow = IronworksSettings.Instance.UiSettings.FollowGameWindow;

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private bool _hideTranslationWindowsFromAltTab = IronworksSettings.Instance.UiSettings.HideTranslationWindowsFromAltTab;


        [ObservableProperty]
        private string _appVersion = string.Empty;

        [ObservableProperty]
        private string _logDirectorySize = "0B";

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private ApplicationTheme _currentTheme = IronworksSettings.Instance.UiSettings.Theme;
        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private AppLanguage _appLanguage = IronworksSettings.Instance.UiSettings.AppLanguage;
        [ObservableProperty]
        private int _appLanguageIndex = (int)IronworksSettings.Instance.UiSettings.AppLanguage;
        [ObservableProperty]
        private string _exampleChatBox = $"이프 저격하는 무작위 레벨링 가실 분~{Environment.NewLine}エキルレ行く方いますか？{Environment.NewLine}Mechanics are for Cars KUPO!{Environment.NewLine}제작자: 사포 (sappho192@gmail.com)";

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private int _chatBoxFontSize = IronworksSettings.Instance.ChatUiSettings.ChatboxFontSize;
        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private int _dialogueFontSize = IronworksSettings.Instance.ChatUiSettings.DialogueFontSize;
        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private int _chatMargin = IronworksSettings.Instance.ChatUiSettings.ChatMargin;

        private readonly LogScale _logScale = new(0.01, 1.0);
        [ObservableProperty]
        private double _chatWindowOpacityRaw = new LogScale(0.01, 1.0).Invert(IronworksSettings.Instance.ChatUiSettings.ChatWindowOpacity);
        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private double _chatWindowOpacity = IronworksSettings.Instance.ChatUiSettings.ChatWindowOpacity;
        partial void OnChatWindowOpacityRawChanged(double value)
        {
            ChatWindowOpacity = _logScale.Scale(ChatWindowOpacityRaw);
        }

        [ObservableProperty]
        private double _dialogueWindowOpacityRaw = new LogScale(0.01, 1.0).Invert(IronworksSettings.Instance.ChatUiSettings.DialogueWindowOpacity);
        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private double _dialogueWindowOpacity = IronworksSettings.Instance.ChatUiSettings.DialogueWindowOpacity;
        partial void OnDialogueWindowOpacityRawChanged(double value)
        {
            DialogueWindowOpacity = _logScale.Scale(DialogueWindowOpacityRaw);
        }

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        [NotifyPropertyChangedFor(nameof(ClientLanguageIndex))]
        private ClientLanguage _clientLanguage = IronworksSettings.Instance.TranslatorSettings.ClientLanguage;
        [ObservableProperty]
        private int _clientLanguageIndex = (int)IronworksSettings.Instance.TranslatorSettings.ClientLanguage;

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        [NotifyPropertyChangedFor(nameof(TranslatorEngineIndex))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelProfile))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelDisplayName))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelDownloadSize))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelEstimatedMemory))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelSupportedLanguages))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelNote))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelStatus))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelDownloadButtonVisibility))]
        private TranslatorEngine _translatorEngine = IronworksSettings.Instance.TranslatorSettings.TranslatorEngine;
        [ObservableProperty]
        private int _translatorEngineIndex = (int)IronworksSettings.Instance.TranslatorSettings.TranslatorEngine;

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        [NotifyPropertyChangedFor(nameof(AnyderModelTierIndex))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelProfile))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelDisplayName))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelDownloadSize))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelEstimatedMemory))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelSupportedLanguages))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelNote))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelStatus))]
        [NotifyPropertyChangedFor(nameof(SelectedLocalModelDownloadButtonVisibility))]
        private AnyderModelTier _anyderModelTier = IronworksSettings.Instance.TranslatorSettings.AnyderModelTier;
        [ObservableProperty]
        private int _anyderModelTierIndex = AnyderModelProfiles.GetSelectableTierIndex(
            IronworksSettings.Instance.TranslatorSettings.AnyderModelTier);
        public IReadOnlyList<string> AnyderModelTierOptions => AnyderModelProfiles.SelectableTiers
            .Select(tier => IronworksTranslator.Helpers.Extensions.EnumExtension.GetDescription(tier))
            .ToArray();
        partial void OnAnyderModelTierChanged(AnyderModelTier value)
        {
            EnsureSupportedAnyderTier();
        }

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        [NotifyPropertyChangedFor(nameof(LocalModelDevicePriorityIndex))]
        private LocalModelDevicePriority _localModelDevicePriority = IronworksSettings.Instance.TranslatorSettings.LocalModelDevicePriority;
        [ObservableProperty]
        private int _localModelDevicePriorityIndex = (int)IronworksSettings.Instance.TranslatorSettings.LocalModelDevicePriority;
        partial void OnLocalModelDevicePriorityChanged(LocalModelDevicePriority value)
        {
            RefreshMiLMMTProfileSummary();
        }

        public LocalModelProfile SelectedLocalModelProfile =>
            AnyderModelProfiles.Get(AnyderModelTier);

        public string SelectedLocalModelDisplayName => SelectedLocalModelProfile.DisplayName;
        public string SelectedLocalModelDownloadSize => FormatDownloadSize(SelectedLocalModelProfile);
        public string SelectedLocalModelEstimatedMemory => FormatEstimatedMemory(SelectedLocalModelProfile, LocalModelDevicePriority);
        public string SelectedLocalModelSupportedLanguages => FormatSupportedLanguages(SelectedLocalModelProfile);
        public string SelectedLocalModelNote => Localizer.GetString(SelectedLocalModelProfile.NoteKey);
        public string SelectedLocalModelStatus => FormatModelStatus(SelectedLocalModelProfile);
        public Visibility SelectedLocalModelDownloadButtonVisibility => File.Exists(SelectedLocalModelProfile.FilePath)
            ? Visibility.Collapsed
            : Visibility.Visible;

        private static string FormatDownloadSize(LocalModelProfile profile) =>
            string.Format(
                Localizer.GetString("settings.translator.engine.milmmt.download_size"),
                profile.FileSize / 1024d / 1024d / 1024d);

        private static string FormatEstimatedMemory(LocalModelProfile profile, LocalModelDevicePriority devicePriority) =>
            string.Format(
                Localizer.GetString("settings.translator.engine.milmmt.estimated_memory"),
                profile.GetEstimatedMemoryGb(devicePriority));

        private static string FormatSupportedLanguages(LocalModelProfile profile) =>
            string.Format(
                Localizer.GetString("settings.translator.engine.milmmt.supported_languages"),
                profile.SupportedLanguageNames);

        private static string FormatModelStatus(LocalModelProfile profile)
        {
            if (File.Exists(profile.FilePath))
            {
                return Localizer.GetString("settings.translator.engine.milmmt.status.downloaded");
            }

            var fallback = AnyderModelProfiles.FindTemporaryFallbackProfile(
                profile,
                candidate => File.Exists(candidate.FilePath));
            if (fallback != null)
            {
                return string.Format(
                    Localizer.GetString("settings.translator.engine.milmmt.status.fallback"),
                    fallback.DisplayName);
            }

            return Localizer.GetString("settings.translator.engine.milmmt.status.not_downloaded");
        }

        private void EnsureSupportedAnyderTier()
        {
            if (AnyderModelProfiles.IsSupported(AnyderModelTier))
            {
                return;
            }

            var normalizedTier = AnyderModelProfiles.NormalizeTier(AnyderModelTier);
            if (AnyderModelTier != normalizedTier)
            {
                AnyderModelTier = normalizedTier;
                AnyderModelTierIndex = AnyderModelProfiles.GetSelectableTierIndex(normalizedTier);
            }
        }

        [ObservableProperty]
        private List<MiLMMTModelStorageItem> _miLMMTModelStorageItems =
            [];

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasRetiredMiLMMTModelStorageItems))]
        private List<MiLMMTModelStorageItem> _retiredMiLMMTModelStorageItems =
            [];

        public bool HasRetiredMiLMMTModelStorageItems => RetiredMiLMMTModelStorageItems.Count > 0;

        private SystemResourceSnapshot? _lastSystemResourceSnapshot;

        public void RefreshMiLMMTProfileSummary()
        {
            OnPropertyChanged(nameof(SelectedLocalModelProfile));
            OnPropertyChanged(nameof(SelectedLocalModelDisplayName));
            OnPropertyChanged(nameof(SelectedLocalModelDownloadSize));
            OnPropertyChanged(nameof(SelectedLocalModelEstimatedMemory));
            OnPropertyChanged(nameof(SelectedLocalModelSupportedLanguages));
            OnPropertyChanged(nameof(SelectedLocalModelNote));
            OnPropertyChanged(nameof(SelectedLocalModelStatus));
            OnPropertyChanged(nameof(SelectedLocalModelDownloadButtonVisibility));
            RefreshMiLMMTModelStorageItems();
        }

        /// <summary>
        /// Applies an engine chosen by the automatic translator fallback so the settings page,
        /// the saved settings and the running translators stay in sync. Call on the UI thread.
        /// </summary>
        [TraceMethod]
        public void ApplyTranslatorFallback(TranslatorEngine engine, LocalModelProfile? profile)
        {
            var targetTier = profile?.AnyderTier;
            if (targetTier is { } supportedTier && AnyderModelProfiles.IsSupported(supportedTier))
            {
                AnyderModelTier = supportedTier;
                AnyderModelTierIndex = AnyderModelProfiles.GetSelectableTierIndex(supportedTier);
            }

            TranslatorEngine = engine;
            TranslatorEngineIndex = (int)engine;

            // The view model may already hold these values while the stored settings drifted,
            // in which case no change message was broadcast. Write them through explicitly.
            var translatorSettings = IronworksSettings.Instance.TranslatorSettings;
            if (targetTier is { } persistedTier && AnyderModelProfiles.IsSupported(persistedTier))
            {
                translatorSettings.AnyderModelTier = persistedTier;
            }
            translatorSettings.TranslatorEngine = engine;

            RefreshMiLMMTProfileSummary();
        }

        public void UpdateMiLMMTResourceSnapshot(SystemResourceSnapshot snapshot)
        {
            var isInitialSnapshot = _lastSystemResourceSnapshot == null;
            var compatibilityChanged = MiLMMTModelStorageItem.HasCompatibilityChanged(
                AnyderModelProfiles.All,
                _lastSystemResourceSnapshot,
                snapshot,
                LocalModelDevicePriority);
            _lastSystemResourceSnapshot = snapshot;
            if (compatibilityChanged)
            {
                if (isInitialSnapshot)
                {
                    RefreshMiLMMTProfileSummary();
                }
                else
                {
                    MiLMMTModelStorageItems = BuildMiLMMTModelStorageItems();
                }
            }
        }

        private void RefreshMiLMMTModelStorageItems()
        {
            MiLMMTModelStorageItems = BuildMiLMMTModelStorageItems();
            RetiredMiLMMTModelStorageItems = BuildRetiredMiLMMTModelStorageItems();
        }

        private List<MiLMMTModelStorageItem> BuildMiLMMTModelStorageItems()
        {
            return AnyderModelProfiles.All
                .Select(profile => MiLMMTModelStorageItem.FromProfile(
                    profile,
                    SelectedLocalModelProfile,
                    _lastSystemResourceSnapshot,
                    LocalModelDevicePriority))
                .ToList();
        }

        private static List<MiLMMTModelStorageItem> BuildRetiredMiLMMTModelStorageItems()
        {
            return AnyderModelProfiles.GetDownloadedRetiredProfiles(profile => File.Exists(profile.FilePath))
                .Select(profile => MiLMMTModelStorageItem.FromProfile(profile))
                .ToList();
        }

        [ObservableProperty]
        private INotifyCollectionChangedSynchronizedViewList<string> _deeplApiKeys = 
            IronworksSettings.Instance.TranslatorSettings.DeeplApiKeys.CreateView(key => key).ToNotifyCollectionChanged();
        [ObservableProperty]
        private int _selectedDeeplApiKeyIndex = 0;
        [ObservableProperty]
        private string _newDeepLApiKey = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        private bool _deeplAutoSourceLanguage = IronworksSettings.Instance.TranslatorSettings.DeeplAutoSourceLanguage;

        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        [NotifyPropertyChangedFor(nameof(DialogueTranslationMethodIndex))]
        private DialogueTranslationMethod _dialogueTranslationMethod = IronworksSettings.Instance.TranslatorSettings.DialogueTranslationMethod;
        [ObservableProperty]
        private int _dialogueTranslationMethodIndex = (int)IronworksSettings.Instance.TranslatorSettings.DialogueTranslationMethod;

        [ObservableProperty]
        private List<string> _fontList = ChatUISettings.systemFontList;
        [ObservableProperty]
        [NotifyPropertyChangedRecipients]
        [NotifyPropertyChangedFor(nameof(CurrentFontIndex))]
        private string _currentFont = IronworksSettings.Instance.ChatUiSettings.Font;
        [ObservableProperty]
        private int _currentFontIndex = ChatUISettings.systemFontList.IndexOf(IronworksSettings.Instance.ChatUiSettings.Font);

        private readonly IContentDialogService _contentDialogService;
        public SettingsViewModel(IContentDialogService contentDialogService)
        {
            _contentDialogService = contentDialogService;
            _observedChatUiSettings = IronworksSettings.Instance?.ChatUiSettings;
            if (_observedChatUiSettings != null)
            {
                _observedChatUiSettings.PropertyChanged += ChatUiSettings_PropertyChanged;
            }
            EnsureSupportedAnyderTier();
        }

        private void ChatUiSettings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (Volatile.Read(ref _disposed) != 0 || e.PropertyName != nameof(ChatUISettings.ShowDialogueInChat))
            {
                return;
            }

            var value = (_observedChatUiSettings ?? IronworksSettings.Instance?.ChatUiSettings)?.ShowDialogueInChat ?? false;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() =>
                {
                    if (Volatile.Read(ref _disposed) == 0)
                    {
                        ShowDialogueInChat = value;
                    }
                });
                return;
            }

            ShowDialogueInChat = value;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (_observedChatUiSettings != null)
            {
                _observedChatUiSettings.PropertyChanged -= ChatUiSettings_PropertyChanged;
            }
        }

        public Task OnNavigatedToAsync()
        {
            if (!_isInitialized)
                InitializeViewModel();

            return Task.CompletedTask;
        }

        public Task OnNavigatedFromAsync() => Task.CompletedTask;

        [TraceMethod]
        private void InitializeViewModel()
        {
            CurrentTheme = ApplicationThemeManager.GetAppTheme();
            AppVersion = $"{Localizer.GetString("version")}: {BuildInfo.ReleaseVersion}";

            _isInitialized = true;
        }

        public void RefreshLogDirectorySize()
        {
            _ = RefreshLogDirectorySizeAsync();
        }

        public async Task RefreshLogDirectorySizeAsync()
        {
            try
            {
                var size = await Task.Run(() => GetDirectorySize(AppPaths.LogsDirectory));
                LogDirectorySize = FormatBytes(size);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to compute log directory size.");
            }
        }

        [RelayCommand]
        [TraceMethod]
        private async Task OnClearLogDirectory()
        {
            if (!Directory.Exists(AppPaths.LogsDirectory))
            {
                return;
            }

            await Task.Run(() =>
            {
                string[] filePaths = Directory
                    .GetFiles(AppPaths.LogsDirectory, "*.*")
                    .Where(filePath =>
                        string.Equals(Path.GetExtension(filePath), ".iwlog", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Path.GetExtension(filePath), ".txt", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                foreach (string filePath in filePaths)
                {
                    try
                    {
                        File.Delete(filePath);
                    }
                    catch (IOException ex)
                    {
                        Log.Error(ex, "Failed to delete log file {LogFile}.", filePath);
                    }
                }
            });

            await RefreshLogDirectorySizeAsync();
        }

        [RelayCommand]
        [TraceMethod]
        private void OnOpenLogDirectory()
        {
            Directory.CreateDirectory(AppPaths.LogsDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                ArgumentList = { AppPaths.LogsDirectory },
            });
        }

        private static long GetDirectorySize(string path)
        {
            if (!Directory.Exists(path))
            {
                return 0;
            }

            long size = 0;
            DirectoryInfo dirInfo = new(path);

            foreach (FileInfo fi in dirInfo.GetFiles("*", SearchOption.AllDirectories))
            {
                size += fi.Length;
            }

            return size;
        }

        internal static string FormatBytes(long bytes)
        {
            const int scale = 1024;
            string[] orders = ["GB", "MB", "KB", "Bytes"];
            long max = (long)Math.Pow(scale, orders.Length - 1);

            foreach (string order in orders)
            {
                if (bytes >= max)
                {
                    return string.Format(CultureInfo.InvariantCulture, "{0:##.##}{1}", decimal.Divide(bytes, max), order);
                }

                max /= scale;
            }

            return "0B";
        }

        [RelayCommand]
        [TraceMethod]
        private void OnChangeTheme(string parameter)
        {
            switch (parameter)
            {
                case "theme_light":
                    if (CurrentTheme == ApplicationTheme.Light)
                        break;

                    ApplicationThemeManager.Apply(ApplicationTheme.Light);
                    CurrentTheme = ApplicationTheme.Light;

                    break;

                default:
                    if (CurrentTheme == ApplicationTheme.Dark)
                        break;

                    ApplicationThemeManager.Apply(ApplicationTheme.Dark);
                    CurrentTheme = ApplicationTheme.Dark;

                    break;
            }
        }

        [RelayCommand]
        [TraceMethod]
        private async Task OnAddDeepLApiKey(object content)
        {
            ResetNewDeepLApiKeyInput(content);
            try
            {
                ContentDialogResult dialogResult = await _contentDialogService.ShowSimpleDialogAsync(
                    new SimpleContentDialogCreateOptions()
                    {
                        Title = Localizer.GetString("settings.translator.engine.apikey"),
                        Content = content,
                        PrimaryButtonText = Localizer.GetString("confirm"),
                        CloseButtonText = Localizer.GetString("cancel"),
                    }
                );

                var resultBool = dialogResult switch
                {
                    ContentDialogResult.Primary => true,
                    ContentDialogResult.Secondary => false,
                    _ => false
                };

                if (!resultBool)
                    return;

                var apiKey = NewDeepLApiKey.Trim();

                if (string.IsNullOrEmpty(apiKey))
                    return;

                // Check if the API key already exists
                if (DeeplApiKeys.Any(key => key == apiKey))
                {
                    var errorDialog = new Wpf.Ui.Controls.MessageBox
                    {
                        Title = Localizer.GetString("error"),
                        Content = Localizer.GetString("settings.translator.engine.apikey.exists"),
                        CloseButtonText = Localizer.GetString("huh")
                    };
                    await errorDialog.ShowDialogAsync();
                    return;
                }

                IronworksSettings.Instance.TranslatorSettings.DeeplApiKeys.Add(apiKey);
            }
            finally
            {
                ResetNewDeepLApiKeyInput(content);
            }
        }

        private void ResetNewDeepLApiKeyInput(object? content)
        {
            NewDeepLApiKey = string.Empty;
            if (content is System.Windows.Controls.Panel panel)
            {
                foreach (var textBox in panel.Children.OfType<System.Windows.Controls.TextBox>())
                {
                    textBox.Text = string.Empty;
                }
            }
            else if (content is System.Windows.Controls.TextBox singleTextBox)
            {
                singleTextBox.Text = string.Empty;
            }
        }

        [RelayCommand]
        [TraceMethod]
        private void OnRemoveDeepLApiKeyInfo()
        {
            var keys = IronworksSettings.Instance.TranslatorSettings.DeeplApiKeys;
            if (keys == null || SelectedDeeplApiKeyIndex < 0 || SelectedDeeplApiKeyIndex >= keys.Count)
                return;
            keys.RemoveAt(SelectedDeeplApiKeyIndex);
            if (keys.Count == 0 && TranslatorEngine == TranslatorEngine.DeepL_API)
            {
                System.Windows.MessageBox.Show(Localizer.GetString("settings.translator.engine.default.fallback"));
                TranslatorEngine = TranslatorEngine.Papago;
                TranslatorEngineIndex = (int)TranslatorEngine.Papago;
            }
        }
    }
#pragma warning restore CS8602
}
