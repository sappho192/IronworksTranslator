using IronworksTranslator.Models.Settings;
using IronworksTranslator.Services;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.ViewModels.Pages;
using IronworksTranslator.ViewModels.Windows;
using IronworksTranslator.Views.Windows;
using Serilog;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using Wpf.Ui;
using Wpf.Ui.Abstractions.Controls;
using Wpf.Ui.Controls;

namespace IronworksTranslator.Views.Pages
{
#pragma warning disable CS8602
    public partial class SettingsPage : INavigableView<SettingsViewModel>
    {
        public SettingsViewModel ViewModel { get; }
        private bool _isInitialized;
        private bool _isChangingTranslatorSelection;
        // The engine in effect before the current selection, restored when a local model cannot be prepared.
        private Models.Enums.TranslatorEngine _lastAcceptedTranslatorEngine;
        private bool _isChangingDevicePrioritySelection;
        private MiLMMTModelSize _lastAvailableMiLMMTModelSize;
        private MiLMMTQuantization _lastAvailableMiLMMTQuantization;
        private LocalModelDevicePriority _previousLocalModelDevicePriority;
        private SystemResourceSnapshot? _lastSystemResourceSnapshot;
        private readonly DispatcherTimer resourceTimer;
        private bool _isResourcePollingActive;
        private bool _isResourceSnapshotInProgress;
        private bool _hasCheckedInitialLocalModel;
        private long _resourcePollingGeneration;

        public SettingsPage(SettingsViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = this;

            InitializeComponent();
            _isInitialized = true;
            _previousLocalModelDevicePriority = ViewModel.LocalModelDevicePriority;
            InitializeLastAvailableMiLMMTProfile();
            UpdateTranslatorTooltip(ViewModel.TranslatorEngine);
            _lastAcceptedTranslatorEngine = ViewModel.TranslatorEngine;

            resourceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2),
            };
            resourceTimer.Tick += ResourceTimer_Tick;
            Loaded += SettingsPage_Loaded;
            Unloaded += SettingsPage_Unloaded;
        }

        private void ChatFontSize_ValueChanged(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized || sender is not NumberBox numberBox) return;
            numberBox.Value ??= IronworksSettings.Instance.ChatUiSettings.ChatboxFontSize;

            ApplyChatFontSize((int)Math.Round(numberBox.Value.Value));
        }

        private void ChatFontSize_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized || sender is not NumberBox numberBox) return;
            if (TryParseInRange(numberBox.Text, (int)numberBox.Minimum, (int)numberBox.Maximum, out var fontSize))
            {
                var caret = numberBox.CaretIndex;
                ApplyChatFontSize(fontSize);
                RestoreCaretIfFocused(numberBox, caret);
            }
        }

        private void ApplyChatFontSize(int fontSize)
        {
            var clamped = Math.Clamp(fontSize, 8, 32);
            if (ViewModel.ChatBoxFontSize != clamped)
            {
                ViewModel.ChatBoxFontSize = clamped;
            }

            var chatWindowViewModel = App.GetService<ChatWindowViewModel>();
            chatWindowViewModel?.ChangeChatFontSize(clamped);
        }

        private void nbDialogueFontSize_ValueChanged(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized || sender is not NumberBox numberBox) return;
            numberBox.Value ??= IronworksSettings.Instance.ChatUiSettings.DialogueFontSize;

            ApplyDialogueFontSize((int)Math.Round(numberBox.Value.Value));
        }

        private void nbDialogueFontSize_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized || sender is not NumberBox numberBox) return;
            if (TryParseInRange(numberBox.Text, (int)numberBox.Minimum, (int)numberBox.Maximum, out var fontSize))
            {
                var caret = numberBox.CaretIndex;
                ApplyDialogueFontSize(fontSize);
                RestoreCaretIfFocused(numberBox, caret);
            }
        }

        private void ApplyDialogueFontSize(int fontSize)
        {
            var clamped = Math.Clamp(fontSize, 8, 32);
            if (ViewModel.DialogueFontSize != clamped)
            {
                ViewModel.DialogueFontSize = clamped;
            }

            var dialogueWindow = App.GetService<DialogueWindow>();
            dialogueWindow?.ChangeDialogueFontSize(clamped);
        }

        private void ChatMargin_ValueChanged(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized || sender is not NumberBox numberBox) return;
            numberBox.Value ??= IronworksSettings.Instance.ChatUiSettings.ChatMargin;

            ApplyChatMargin((int)Math.Round(numberBox.Value.Value));
        }

        private void ChatMargin_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized || sender is not NumberBox numberBox) return;
            if (TryParseInRange(numberBox.Text, (int)numberBox.Minimum, (int)numberBox.Maximum, out var margin))
            {
                var caret = numberBox.CaretIndex;
                ApplyChatMargin(margin);
                RestoreCaretIfFocused(numberBox, caret);
            }
        }

        private static void RestoreCaretIfFocused(NumberBox numberBox, int caret)
        {
            if (numberBox.IsKeyboardFocusWithin)
            {
                numberBox.CaretIndex = Math.Clamp(caret, 0, numberBox.Text?.Length ?? 0);
            }
        }

        private void ApplyChatMargin(int margin)
        {
            var clamped = Math.Clamp(margin, 0, 10);
            if (ViewModel.ChatMargin != clamped)
            {
                ViewModel.ChatMargin = clamped;
            }

            var chatWindowViewModel = App.GetService<ChatWindowViewModel>();
            chatWindowViewModel?.ChangeChatMargin(clamped);
        }

        private static bool TryParseInRange(string? text, int min, int max, out int value)
        {
            if (int.TryParse(text?.Trim(), out value) && value >= min && value <= max)
            {
                return true;
            }

            value = 0;
            return false;
        }

        private void ChatFontFamily_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            var comboBox = sender as ComboBox;
            if (comboBox == null) return;
            if (comboBox.SelectedItem == null)
            {
                comboBox.SelectedItem = IronworksSettings.Instance.ChatUiSettings.Font;
            }

            if (comboBox.SelectedValue is string fontFamily)
            {
                var chatWindowViewModel = App.GetService<ChatWindowViewModel>();
                chatWindowViewModel?.ChangeChatFontFamily(fontFamily);
            }
        }

        private void DeepLAPIListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var listView = sender as Wpf.Ui.Controls.ListView;
            ViewModel.SelectedDeeplApiKeyIndex = listView.SelectedIndex;
        }

        private void tbNewDeeplApiKey_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is System.Windows.Controls.TextBox tbName)
            {
                ViewModel.NewDeepLApiKey = tbName.Text ?? string.Empty;
            }
        }

        private void cbTranslator_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized || _isChangingTranslatorSelection) return;

            var comboBox = sender as ComboBox;
            if (comboBox == null) return;

            var selectedItem = ViewModel.TranslatorEngine;

            if (selectedItem == Models.Enums.TranslatorEngine.DeepL_API)
            {
                var hasDeepLKey = IronworksSettings.Instance.TranslatorSettings.DeeplApiKeys?
                    .Any(key => !string.IsNullOrWhiteSpace(key)) == true;
                if (!hasDeepLKey)
                {
                    System.Windows.MessageBox.Show(Localizer.GetString("settings.translator.engine.deepl_api.not_exists"));
                    var fallbackEngine = _lastAcceptedTranslatorEngine == Models.Enums.TranslatorEngine.DeepL_API
                        ? Models.Enums.TranslatorEngine.Papago
                        : _lastAcceptedTranslatorEngine;
                    _isChangingTranslatorSelection = true;
                    try
                    {
                        ViewModel.TranslatorEngine = fallbackEngine;
                        ViewModel.TranslatorEngineIndex = (int)fallbackEngine;
                        comboBox.SelectedIndex = (int)fallbackEngine;
                    }
                    finally
                    {
                        _isChangingTranslatorSelection = false;
                    }
                    UpdateTranslatorTooltip(fallbackEngine);
                }
                else
                {
                    UpdateTranslatorTooltip(selectedItem);
                }
            }
            else
            {
                UpdateTranslatorTooltip(selectedItem);
                EnsureLocalTranslatorModelReady(selectedItem, comboBox);
            }

            _lastAcceptedTranslatorEngine = ViewModel.TranslatorEngine;
        }

        private void MiLMMTModelOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized || _isChangingTranslatorSelection) return;

            if (sender is ComboBox { Name: nameof(cbMiLMMTModelSize) })
            {
                TrySelectDownloadedMiLMMTProfileForSelectedSize();
            }

            UpdateMiLMMTProfileSummary();
            if (ViewModel.TranslatorEngine == Models.Enums.TranslatorEngine.MiLMMT)
            {
                EnsureLocalTranslatorModelReady(ViewModel.TranslatorEngine, cbTranslator);
            }
        }

        private void LocalModelDevicePriority_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized || _isChangingDevicePrioritySelection) return;

            var comboBox = sender as ComboBox;
            if (comboBox == null) return;

            var selectedPriority = ViewModel.LocalModelDevicePriority;
            if (selectedPriority == LocalModelDevicePriority.Cpu
                || IsDevicePriorityCompatibleWithCurrentGpu(selectedPriority))
            {
                _previousLocalModelDevicePriority = selectedPriority;
                ViewModel.RefreshMiLMMTProfileSummary();
                ShowDevicePriorityRestartNotice();
                return;
            }

            var recommendedPriority = GetRecommendedDevicePriority(_lastSystemResourceSnapshot?.VramAdapterName);
            var result = System.Windows.MessageBox.Show(
                string.Format(
                    Localizer.GetString("settings.translator.engine.milmmt.device_mismatch.confirm"),
                    _lastSystemResourceSnapshot?.VramAdapterName ?? "N/A",
                    GetDevicePriorityLabel(recommendedPriority!.Value),
                    GetDevicePriorityLabel(selectedPriority)),
                Localizer.GetString("settings.translator.engine.milmmt.device_mismatch.title"),
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (result == System.Windows.MessageBoxResult.Yes)
            {
                _previousLocalModelDevicePriority = selectedPriority;
                ViewModel.RefreshMiLMMTProfileSummary();
                ShowDevicePriorityRestartNotice();
                return;
            }

            RevertLocalModelDevicePriority(comboBox);
        }

        private void DownloadSelectedMiLMMTModel_Click(object sender, RoutedEventArgs e)
        {
            EnsureLocalTranslatorModelReady(ViewModel.TranslatorEngine, cbTranslator, allowTemporaryFallback: false);
        }

        private void OpenSelectedMiLMMTModelDirectory_Click(object sender, RoutedEventArgs e)
        {
            OpenMiLMMTModelDirectory(ViewModel.SelectedLocalModelProfile);
        }

        private async void DeleteSelectedMiLMMTModel_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await DeleteMiLMMTModelAsync(ViewModel.SelectedLocalModelProfile);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to delete selected local translation model.");
            }
        }

        private void SelectMiLMMTModel_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as System.Windows.Controls.Button)?.Tag is MiLMMTModelStorageItem item)
            {
                SelectMiLMMTModel(item.Profile);
            }
        }

        private void OpenMiLMMTModelDirectory_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as System.Windows.Controls.Button)?.Tag is MiLMMTModelStorageItem item)
            {
                OpenMiLMMTModelDirectory(item.Profile);
            }
        }

        private async void DeleteMiLMMTModel_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as System.Windows.Controls.Button)?.Tag is MiLMMTModelStorageItem item)
            {
                try
                {
                    await DeleteMiLMMTModelAsync(item.Profile);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Failed to delete MiLMMT model {Profile}.", item.Profile.FileName);
                }
            }
        }

        private static void OpenMiLMMTModelDirectory(MiLMMTModelProfile profile)
        {
            Directory.CreateDirectory(profile.DirectoryPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                ArgumentList = { profile.DirectoryPath },
            });
        }

        private async Task DeleteMiLMMTModelAsync(MiLMMTModelProfile profile)
        {
            if (!File.Exists(profile.FilePath))
            {
                UpdateMiLMMTProfileSummary();
                return;
            }

            var result = ShowMiLMMTModelMessageBox(
                string.Format(
                    Localizer.GetString("settings.translator.engine.milmmt.delete.confirm"),
                    profile.DisplayName),
                Localizer.GetString("settings.translator.engine.milmmt.delete"),
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (result != System.Windows.MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                var translator = App.GetService<MiLMMTTranslator>();
                await MiLMMTModelStorageService.DeleteModelFileAsync(
                    profile,
                    path => translator != null
                        ? translator.UnloadModelIfLoadedAsync(path)
                        : Task.CompletedTask);
            }
            catch (Exception ex)
            {
                ShowMiLMMTModelMessageBox(
                    string.Format(
                        Localizer.GetString("settings.translator.engine.milmmt.delete.failed"),
                        ex.Message),
                    Localizer.GetString("settings.translator.engine.milmmt.delete"),
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
            }

            UpdateMiLMMTProfileSummary();
        }

        private System.Windows.MessageBoxResult ShowMiLMMTModelMessageBox(
            string message,
            string caption,
            System.Windows.MessageBoxButton buttons,
            System.Windows.MessageBoxImage image)
        {
            var owner = System.Windows.Window.GetWindow(this);
            return owner == null
                ? System.Windows.MessageBox.Show(message, caption, buttons, image)
                : System.Windows.MessageBox.Show(owner, message, caption, buttons, image);
        }

        private void SelectMiLMMTModel(MiLMMTModelProfile profile)
        {
            SelectMiLMMTProfile(profile, File.Exists(profile.FilePath));
            if (ViewModel.TranslatorEngine == Models.Enums.TranslatorEngine.MiLMMT)
            {
                EnsureLocalTranslatorModelReady(ViewModel.TranslatorEngine, cbTranslator);
            }
            else
            {
                UpdateMiLMMTProfileSummary();
            }
        }

        private void EnsureLocalTranslatorModelReady(
            Models.Enums.TranslatorEngine selectedItem,
            ComboBox comboBox,
            bool allowTemporaryFallback = false)
        {
            if (!RequiresLocalTranslatorModel(selectedItem) || LocalTranslatorModelExists(selectedItem))
            {
                return;
            }

            if (allowTemporaryFallback
                && selectedItem == Models.Enums.TranslatorEngine.MiLMMT
                && HasTemporaryMiLMMTFallback())
            {
                UpdateMiLMMTProfileSummary();
                return;
            }

            var result = System.Windows.MessageBox.Show(
                Localizer.GetString("settings.translator.engine.download_model.confirm"),
                Localizer.GetString("settings.translator.engine"),
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);

            if (result != System.Windows.MessageBoxResult.Yes)
            {
                RestoreAvailableTranslatorSelection(selectedItem, comboBox);
                return;
            }

            var window = selectedItem is Models.Enums.TranslatorEngine.MiLMMT or Models.Enums.TranslatorEngine.Anyder
                ? new InitializationWindow(selectedItem, ViewModel.SelectedLocalModelProfile)
                : new InitializationWindow(selectedItem);
            window.ShowDialog();
            if (!window.Succeeded)
            {
                // A failed or cancelled download leaves no usable model, so recover as if it had been declined.
                RestoreAvailableTranslatorSelection(selectedItem, comboBox);
                UpdateMiLMMTProfileSummary();
                return;
            }

            UpdateMiLMMTProfileSummary();
            RememberCurrentMiLMMTProfileIfAvailable();
            if (selectedItem == Models.Enums.TranslatorEngine.MiLMMT)
            {
                _ = OfferLegacyMiLMMTCleanupAsync();
            }
        }

        private async Task OfferLegacyMiLMMTCleanupAsync()
        {
            try
            {
                await StartupMiLMMTUpgradePrompt.PromptLegacyCleanupIfNeededAsync(
                    profile => File.Exists(profile.FilePath),
                    (legacyProfiles, totalBytes) =>
                    {
                        var result = ShowMiLMMTModelMessageBox(
                            string.Format(
                                Localizer.GetString("milmmt.upgrade.cleanup.description"),
                                legacyProfiles.Count,
                                totalBytes / 1024d / 1024d / 1024d),
                            Localizer.GetString("milmmt.upgrade.cleanup.title"),
                            System.Windows.MessageBoxButton.YesNo,
                            System.Windows.MessageBoxImage.Question);
                        return Task.FromResult(result == System.Windows.MessageBoxResult.Yes);
                    },
                    async legacyProfiles =>
                    {
                        var translator = App.GetService<MiLMMTTranslator>();
                        await MiLMMTModelStorageService.DeleteModelFilesBestEffortAsync(
                            legacyProfiles,
                            path => translator != null
                                ? translator.UnloadModelIfLoadedAsync(path)
                                : Task.CompletedTask);

                        UpdateMiLMMTProfileSummary();
                    });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed while offering legacy MiLMMT model cleanup.");
            }
        }

        private bool HasTemporaryMiLMMTFallback()
        {
            return MiLMMTModelProfiles.FindTemporaryFallbackProfile(
                ViewModel.SelectedMiLMMTProfile,
                profile => File.Exists(profile.FilePath)) != null;
        }

        private void RestoreAvailableTranslatorSelection(
            Models.Enums.TranslatorEngine selectedItem,
            ComboBox comboBox)
        {
            if (selectedItem == Models.Enums.TranslatorEngine.MiLMMT
                && TrySelectAvailableMiLMMTProfile())
            {
                UpdateTranslatorTooltip(selectedItem);
                return;
            }

            if (selectedItem == Models.Enums.TranslatorEngine.MiLMMT
                && _lastAcceptedTranslatorEngine == Models.Enums.TranslatorEngine.MiLMMT
                && HasTemporaryMiLMMTFallback())
            {
                UpdateTranslatorTooltip(selectedItem);
                return;
            }

            // Go back to the engine the user had (e.g. DeepL) when it still works, instead of always Papago.
            var previousEngine = _lastAcceptedTranslatorEngine;
            if (previousEngine != selectedItem && IsTranslatorEngineUsable(previousEngine))
            {
                SelectTranslatorEngine(previousEngine, comboBox);
                return;
            }

            if (selectedItem == Models.Enums.TranslatorEngine.MiLMMT
                && HasTemporaryMiLMMTFallback())
            {
                UpdateTranslatorTooltip(selectedItem);
                return;
            }

            RevertTranslatorEngineToDefault(comboBox);
        }

        private bool IsTranslatorEngineUsable(Models.Enums.TranslatorEngine engine)
        {
            if (engine == Models.Enums.TranslatorEngine.DeepL_API)
            {
                return IronworksSettings.Instance?.TranslatorSettings?.DeeplApiKeys?.Count > 0;
            }

            return !RequiresLocalTranslatorModel(engine) || LocalTranslatorModelExists(engine);
        }

        private void RevertTranslatorEngineToDefault(ComboBox comboBox)
        {
            SelectTranslatorEngine(Models.Enums.TranslatorEngine.Papago, comboBox);
        }

        private void SelectTranslatorEngine(
            Models.Enums.TranslatorEngine translatorEngine,
            ComboBox comboBox)
        {
            _isChangingTranslatorSelection = true;
            try
            {
                ViewModel.TranslatorEngine = translatorEngine;
                ViewModel.TranslatorEngineIndex = (int)translatorEngine;
                comboBox.SelectedIndex = (int)translatorEngine;
                UpdateTranslatorTooltip(translatorEngine);
            }
            finally
            {
                _isChangingTranslatorSelection = false;
            }
        }

        private static bool RequiresLocalTranslatorModel(Models.Enums.TranslatorEngine selectedItem)
        {
            return selectedItem is Models.Enums.TranslatorEngine.MiLMMT or Models.Enums.TranslatorEngine.Anyder;
        }

        private bool LocalTranslatorModelExists(Models.Enums.TranslatorEngine selectedItem)
        {
            return selectedItem switch
            {
                Models.Enums.TranslatorEngine.MiLMMT => File.Exists(ViewModel.SelectedMiLMMTProfile.FilePath),
                Models.Enums.TranslatorEngine.Anyder => File.Exists(AnyderModelProfiles.Default.FilePath),
                _ => true,
            };
        }

        private void UpdateTranslatorTooltip(Models.Enums.TranslatorEngine selectedItem)
        {
            if (txtPapagoTooltip == null || txtMiLMMTTooltip == null)
            {
                return;
            }

            var isMiLMMT = selectedItem == Models.Enums.TranslatorEngine.MiLMMT;
            var isAnyder = selectedItem == Models.Enums.TranslatorEngine.Anyder;
            var isLocalModel = isMiLMMT || isAnyder;

            txtPapagoTooltip.Visibility = selectedItem == Models.Enums.TranslatorEngine.Papago
                ? Visibility.Visible
                : Visibility.Collapsed;
            txtMiLMMTTooltip.Visibility = isMiLMMT
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (txtAnyderTooltip != null)
            {
                txtAnyderTooltip.Visibility = isAnyder
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            panelMiLMMTOptions.Visibility = isLocalModel
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (panelMiLMMTModelSelector != null)
            {
                panelMiLMMTModelSelector.Visibility = isMiLMMT ? Visibility.Visible : Visibility.Collapsed;
            }
            if (panelMiLMMTQuantSelector != null)
            {
                panelMiLMMTQuantSelector.Visibility = isMiLMMT ? Visibility.Visible : Visibility.Collapsed;
            }
            if (panelMiLMMTStorageSection != null)
            {
                panelMiLMMTStorageSection.Visibility = isMiLMMT ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdateMiLMMTProfileSummary();
        }

        private void UpdateMiLMMTProfileSummary()
        {
            RememberCurrentMiLMMTProfileIfAvailable();
            ViewModel.RefreshMiLMMTProfileSummary();
            UpdateRetiredMiLMMTModelsVisibility();
        }

        private void UpdateRetiredMiLMMTModelsVisibility()
        {
            if (panelRetiredMiLMMTModels != null)
            {
                panelRetiredMiLMMTModels.Visibility = ViewModel.HasRetiredMiLMMTModelStorageItems
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void InitializeLastAvailableMiLMMTProfile()
        {
            _lastAvailableMiLMMTModelSize = ViewModel.MiLMMTModelSize;
            _lastAvailableMiLMMTQuantization = ViewModel.MiLMMTQuantization;

            if (File.Exists(ViewModel.SelectedMiLMMTProfile.FilePath))
            {
                return;
            }

            var downloadedProfile = MiLMMTModelProfiles.All
                .FirstOrDefault(profile => File.Exists(profile.FilePath));
            if (downloadedProfile != null)
            {
                _lastAvailableMiLMMTModelSize = downloadedProfile.Size;
                _lastAvailableMiLMMTQuantization = downloadedProfile.Quantization;
            }
        }

        private void RememberCurrentMiLMMTProfileIfAvailable()
        {
            if (!File.Exists(ViewModel.SelectedMiLMMTProfile.FilePath))
            {
                return;
            }

            _lastAvailableMiLMMTModelSize = ViewModel.MiLMMTModelSize;
            _lastAvailableMiLMMTQuantization = ViewModel.MiLMMTQuantization;
        }

        private bool TrySelectAvailableMiLMMTProfile()
        {
            if (TrySelectDownloadedMiLMMTProfileForSelectedSize())
            {
                return true;
            }

            var lastProfile = MiLMMTModelProfiles.Get(
                _lastAvailableMiLMMTModelSize,
                _lastAvailableMiLMMTQuantization);
            if (File.Exists(lastProfile.FilePath))
            {
                SelectMiLMMTProfile(lastProfile);
                return true;
            }

            var downloadedProfile = MiLMMTModelProfiles.All
                .FirstOrDefault(profile => File.Exists(profile.FilePath));
            if (downloadedProfile == null)
            {
                return false;
            }

            SelectMiLMMTProfile(downloadedProfile);
            return true;
        }

        private bool TrySelectDownloadedMiLMMTProfileForSelectedSize()
        {
            var downloadedProfile = MiLMMTModelProfiles.FindPreferredAvailableProfile(
                ViewModel.MiLMMTModelSize,
                ViewModel.MiLMMTQuantization,
                profile => File.Exists(profile.FilePath));
            if (downloadedProfile == null)
            {
                return false;
            }

            if (downloadedProfile.Size == ViewModel.MiLMMTModelSize
                && downloadedProfile.Quantization == ViewModel.MiLMMTQuantization)
            {
                return true;
            }

            SelectMiLMMTProfile(downloadedProfile);
            return true;
        }

        private void SelectMiLMMTProfile(MiLMMTModelProfile profile, bool rememberIfAvailable = true)
        {
            _isChangingTranslatorSelection = true;
            try
            {
                ViewModel.MiLMMTModelSize = profile.Size;
                ViewModel.MiLMMTModelSizeIndex = MiLMMTModelProfiles.GetSelectableModelSizeIndex(profile.Size);
                ViewModel.MiLMMTQuantization = profile.Quantization;
                ViewModel.MiLMMTQuantizationIndex = MiLMMTModelProfiles.GetSelectableQuantizationIndex(profile.Quantization);
                if (rememberIfAvailable)
                {
                    _lastAvailableMiLMMTModelSize = profile.Size;
                    _lastAvailableMiLMMTQuantization = profile.Quantization;
                }
                ViewModel.RefreshMiLMMTProfileSummary();
            }
            finally
            {
                _isChangingTranslatorSelection = false;
            }
        }

        private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
        {
            ViewModel.RefreshLogDirectorySize();
            UpdateMiLMMTProfileSummary();

            if (!_hasCheckedInitialLocalModel)
            {
                _hasCheckedInitialLocalModel = true;
                EnsureLocalTranslatorModelReady(ViewModel.TranslatorEngine, cbTranslator, allowTemporaryFallback: true);
                _lastAcceptedTranslatorEngine = ViewModel.TranslatorEngine;
            }

            if (_isResourcePollingActive)
            {
                return;
            }

            _isResourcePollingActive = true;
            _resourcePollingGeneration++;
            resourceTimer.Start();
            _ = UpdateResourceSnapshotAsync();
        }

        private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _isResourcePollingActive = false;
            _resourcePollingGeneration++;
            resourceTimer.Stop();
        }

        private void ResourceTimer_Tick(object? sender, EventArgs e)
        {
            _ = UpdateResourceSnapshotAsync();
        }

        private async Task UpdateResourceSnapshotAsync()
        {
            if (!_isResourcePollingActive || _isResourceSnapshotInProgress)
            {
                return;
            }

            _isResourceSnapshotInProgress = true;
            var pollingGeneration = _resourcePollingGeneration;
            try
            {
                var snapshot = await Task.Run(SystemResourceMonitor.GetSnapshot);
                if (!_isResourcePollingActive || pollingGeneration != _resourcePollingGeneration)
                {
                    return;
                }

                ApplyResourceSnapshot(snapshot);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Failed to update the local-model resource snapshot.");
            }
            finally
            {
                _isResourceSnapshotInProgress = false;
                if (_isResourcePollingActive && pollingGeneration != _resourcePollingGeneration)
                {
                    _ = UpdateResourceSnapshotAsync();
                }
            }
        }

        private void ApplyResourceSnapshot(SystemResourceSnapshot snapshot)
        {
            if (txtRamUsage == null || txtVramUsage == null)
            {
                return;
            }

            _lastSystemResourceSnapshot = snapshot;
            ViewModel.UpdateMiLMMTResourceSnapshot(snapshot);
            UpdateRetiredMiLMMTModelsVisibility();
            txtVramAdapterName.Text = string.IsNullOrWhiteSpace(snapshot.VramAdapterName)
                ? "GPU: N/A"
                : $"GPU: {snapshot.VramAdapterName}";
            if (snapshot.TotalRamBytes > 0)
            {
                txtRamUsage.Text = FormatUsage(snapshot.UsedRamBytes, snapshot.TotalRamBytes);
                pbRamUsage.Value = GetUsagePercent(snapshot.UsedRamBytes, snapshot.TotalRamBytes);
            }

            if (snapshot.TotalVramBytes is { } totalVram && snapshot.UsedVramBytes is { } usedVram)
            {
                txtVramUsage.Text = FormatUsage(usedVram, totalVram);
                pbVramUsage.Value = GetUsagePercent(usedVram, totalVram);
            }
            else if (snapshot.TotalVramBytes is { } totalVramOnly)
            {
                txtVramUsage.Text = $"? / {ToGiB(totalVramOnly):N1} GB";
                pbVramUsage.Value = 0;
            }
            else if (snapshot.UsedVramBytes is { } usedVramOnly)
            {
                txtVramUsage.Text = $"{ToGiB(usedVramOnly):N1} GB / ?";
                pbVramUsage.Value = 0;
            }
            else
            {
                txtVramUsage.Text = "N/A";
                pbVramUsage.Value = 0;
            }
        }

        private static string FormatUsage(ulong usedBytes, ulong totalBytes)
        {
            return $"{ToGiB(usedBytes):N1} / {ToGiB(totalBytes):N1} GB";
        }

        private static double GetUsagePercent(ulong usedBytes, ulong totalBytes)
        {
            return totalBytes == 0 ? 0 : Math.Min(100, usedBytes * 100d / totalBytes);
        }

        private static double ToGiB(ulong bytes)
        {
            return bytes / 1024d / 1024d / 1024d;
        }

        private bool IsDevicePriorityCompatibleWithCurrentGpu(LocalModelDevicePriority selectedPriority)
        {
            var recommendedPriority = GetRecommendedDevicePriority(_lastSystemResourceSnapshot?.VramAdapterName);
            return recommendedPriority == null || recommendedPriority == selectedPriority;
        }

        private static LocalModelDevicePriority? GetRecommendedDevicePriority(string? adapterName)
        {
            return LocalModelDevicePrioritySelector.GetRecommendedPriority(adapterName);
        }

        private static string GetDevicePriorityLabel(LocalModelDevicePriority priority)
        {
            return priority switch
            {
                LocalModelDevicePriority.Cuda => "CUDA",
                LocalModelDevicePriority.Vulkan => "Vulkan",
                _ => "CPU",
            };
        }

        private static void ShowDevicePriorityRestartNotice()
        {
            System.Windows.MessageBox.Show(
                Localizer.GetString("settings.translator.engine.milmmt.device_restart.notice"),
                Localizer.GetString("settings.translator.engine.milmmt.device_restart.title"),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }

        private void RevertLocalModelDevicePriority(ComboBox comboBox)
        {
            _isChangingDevicePrioritySelection = true;
            try
            {
                ViewModel.LocalModelDevicePriority = _previousLocalModelDevicePriority;
                ViewModel.LocalModelDevicePriorityIndex = (int)_previousLocalModelDevicePriority;
                comboBox.SelectedIndex = (int)_previousLocalModelDevicePriority;
                ViewModel.RefreshMiLMMTProfileSummary();
            }
            finally
            {
                _isChangingDevicePrioritySelection = false;
            }
        }
    }
#pragma warning restore CS8602
}
