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
        private long _resourcePollingGeneration;

        public SettingsPage(SettingsViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = this;

            InitializeComponent();
            _isInitialized = true;
            ViewModel.CheckPartyFieldIntegrity();
            ViewModel.CheckCommunityIntegrity();
            ViewModel.CheckLinkShellIntegrity();
            ViewModel.CheckCwLinkShellIntegrity();
            ViewModel.CheckSystemIntegrity();
            _previousLocalModelDevicePriority = ViewModel.LocalModelDevicePriority;
            InitializeLastAvailableMiLMMTProfile();
            UpdateTranslatorTooltip(ViewModel.TranslatorEngine);
            _lastAcceptedTranslatorEngine = ViewModel.TranslatorEngine;
            EnsureLocalTranslatorModelReady(ViewModel.TranslatorEngine, cbTranslator, allowTemporaryFallback: true);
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
            var numberBox = sender as NumberBox;
            numberBox.Value ??= IronworksSettings.Instance.ChatUiSettings.ChatboxFontSize;

            // Immediately update the settings to prevent race condition with new messages
            IronworksSettings.Instance.ChatUiSettings.ChatboxFontSize = (int)numberBox.Value;

            var chatWindowViewModel = App.GetService<ChatWindowViewModel>();
            chatWindowViewModel.ChangeChatFontSize((int)numberBox.Value);
        }

        private void nbDialogueFontSize_ValueChanged(object sender, RoutedEventArgs e)
        {
            var numberBox = sender as NumberBox;
            numberBox.Value ??= IronworksSettings.Instance.ChatUiSettings.DialogueFontSize;

            // Immediately update the settings to prevent race condition with new messages
            IronworksSettings.Instance.ChatUiSettings.DialogueFontSize = (int)numberBox.Value;

            var dialogueWindow = App.GetService<DialogueWindow>();
            dialogueWindow.ChangeDialogueFontSize((int)numberBox.Value);
            //dialogueWindowViewModel.ChangeChatFontSize((int)numberBox.Value);
        }

        private void ChatMargin_ValueChanged(object sender, RoutedEventArgs e)
        {
            var numberBox = sender as NumberBox;
            numberBox.Value ??= IronworksSettings.Instance.ChatUiSettings.ChatMargin;

            // Immediately update the settings to prevent race condition with new messages
            IronworksSettings.Instance.ChatUiSettings.ChatMargin = (int)numberBox.Value;

            var chatWindowViewModel = App.GetService<ChatWindowViewModel>();
            chatWindowViewModel.ChangeChatMargin((int)numberBox.Value);
        }

        private void ChatFontFamily_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var comboBox = sender as ComboBox;
            if (comboBox.SelectedItem == null)
            {
                comboBox.SelectedItem = IronworksSettings.Instance.ChatUiSettings.Font;
            }

            // Immediately update the settings to prevent race condition with new messages
            IronworksSettings.Instance.ChatUiSettings.Font = (string)comboBox.SelectedValue;

            var chatWindowViewModel = App.GetService<ChatWindowViewModel>();
            chatWindowViewModel.ChangeChatFontFamily((string)comboBox.SelectedValue);
        }

        private void GroupPartyFieldComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            var comboBox = sender as ComboBox;
            var index = comboBox.SelectedIndex;
            cbEcho.SelectedIndex = index;
            cbSay.SelectedIndex = index;
            cbYell.SelectedIndex = index;
            cbShout.SelectedIndex = index;
            cbTell.SelectedIndex = index;
            cbParty.SelectedIndex = index;
            cbAlliance.SelectedIndex = index;
            cbEmote.SelectedIndex = index;
            cbEmoteCustom.SelectedIndex = index;
        }

        private void GroupLinkShellComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            var comboBox = sender as ComboBox;
            var index = comboBox.SelectedIndex;

            cbLinkshell1.SelectedIndex = index;
            cbLinkshell2.SelectedIndex = index;
            cbLinkshell3.SelectedIndex = index;
            cbLinkshell4.SelectedIndex = index;
            cbLinkshell5.SelectedIndex = index;
            cbLinkshell6.SelectedIndex = index;
            cbLinkshell7.SelectedIndex = index;
            cbLinkshell8.SelectedIndex = index;
        }

        private void GroupCommunityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            var comboBox = sender as ComboBox;
            var index = comboBox.SelectedIndex;

            cbFreecompany.SelectedIndex = index;
            cbNovice.SelectedIndex = index;
        }

        private void GroupCwLinkShellComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            var comboBox = sender as ComboBox;
            var index = comboBox.SelectedIndex;

            cbCwLinkshell1.SelectedIndex = index;
            cbCwLinkshell2.SelectedIndex = index;
            cbCwLinkshell3.SelectedIndex = index;
            cbCwLinkshell4.SelectedIndex = index;
            cbCwLinkshell5.SelectedIndex = index;
            cbCwLinkshell6.SelectedIndex = index;
            cbCwLinkshell7.SelectedIndex = index;
            cbCwLinkshell8.SelectedIndex = index;
        }

        private void GroupSystemComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            var comboBox = sender as ComboBox;
            var index = comboBox.SelectedIndex;

            cbGameNotice.SelectedIndex = index;
            cbGameSystem.SelectedIndex = index;
            cbGameError.SelectedIndex = index;
            cbNpcDialog.SelectedIndex = index;
            cbNpcAnnounce.SelectedIndex = index;
            cbBossQuotes.SelectedIndex = index;
            cbRecruitment.SelectedIndex = index;
            cbGather.SelectedIndex = index;
            cbMarketSold.SelectedIndex = index;
            cbGilReceive.SelectedIndex = index;
        }

        private void GroupPartyFieldOnButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowEcho.IsChecked = true;
            tsShowSay.IsChecked = true;
            tsShowYell.IsChecked = true;
            tsShowShout.IsChecked = true;
            tsShowTell.IsChecked = true;
            tsShowParty.IsChecked = true;
            tsShowAlliance.IsChecked = true;
            tsShowEmote.IsChecked = true;
            tsShowEmoteCustom.IsChecked = true;
        }

        private void GroupPartyFieldOffButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowEcho.IsChecked = false;
            tsShowSay.IsChecked = false;
            tsShowYell.IsChecked = false;
            tsShowShout.IsChecked = false;
            tsShowTell.IsChecked = false;
            tsShowParty.IsChecked = false;
            tsShowAlliance.IsChecked = false;
            tsShowEmote.IsChecked = false;
            tsShowEmoteCustom.IsChecked = false;
        }

        private void GroupCommunityOnButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowNovice.IsChecked = true;
            tsShowFreecompany.IsChecked = true;
        }

        private void GroupCommunityOffButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowNovice.IsChecked = false;
            tsShowFreecompany.IsChecked = false;
        }

        private void GroupLinkshellOnButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowLinkshell1.IsChecked = true;
            tsShowLinkshell2.IsChecked = true;
            tsShowLinkshell3.IsChecked = true;
            tsShowLinkshell4.IsChecked = true;
            tsShowLinkshell5.IsChecked = true;
            tsShowLinkshell6.IsChecked = true;
            tsShowLinkshell7.IsChecked = true;
            tsShowLinkshell8.IsChecked = true;
        }

        private void GroupLinkshellOffButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowLinkshell1.IsChecked = false;
            tsShowLinkshell2.IsChecked = false;
            tsShowLinkshell3.IsChecked = false;
            tsShowLinkshell4.IsChecked = false;
            tsShowLinkshell5.IsChecked = false;
            tsShowLinkshell6.IsChecked = false;
            tsShowLinkshell7.IsChecked = false;
            tsShowLinkshell8.IsChecked = false;
        }

        private void GroupCWLinkshellOnButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowCwLinkshell1.IsChecked = true;
            tsShowCwLinkshell2.IsChecked = true;
            tsShowCwLinkshell3.IsChecked = true;
            tsShowCwLinkshell4.IsChecked = true;
            tsShowCwLinkshell5.IsChecked = true;
            tsShowCwLinkshell6.IsChecked = true;
            tsShowCwLinkshell7.IsChecked = true;
            tsShowCwLinkshell8.IsChecked = true;
        }

        private void GroupCWLinkshellOffButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowCwLinkshell1.IsChecked = false;
            tsShowCwLinkshell2.IsChecked = false;
            tsShowCwLinkshell3.IsChecked = false;
            tsShowCwLinkshell4.IsChecked = false;
            tsShowCwLinkshell5.IsChecked = false;
            tsShowCwLinkshell6.IsChecked = false;
            tsShowCwLinkshell7.IsChecked = false;
            tsShowCwLinkshell8.IsChecked = false;
        }

        private void GroupSystemOnButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowGameNotice.IsChecked = true;
            tsShowGameSystem.IsChecked = true;
            tsShowGameError.IsChecked = true;
            tsShowNpcDialog.IsChecked = true;
            tsShowNpcAnnounce.IsChecked = true;
            tsShowBossQuotes.IsChecked = true;
            tsShowRecruitment.IsChecked = true;
            tsShowGather.IsChecked = true;
            tsShowMarketSold.IsChecked = true;
            tsShowGilReceive.IsChecked = true;
        }

        private void GroupSystemOffButton_Click(object sender, RoutedEventArgs e)
        {
            tsShowGameNotice.IsChecked = false;
            tsShowGameSystem.IsChecked = false;
            tsShowGameError.IsChecked = false;
            tsShowNpcDialog.IsChecked = false;
            tsShowNpcAnnounce.IsChecked = false;
            tsShowBossQuotes.IsChecked = false;
            tsShowRecruitment.IsChecked = false;
            tsShowGather.IsChecked = false;
            tsShowMarketSold.IsChecked = false;
            tsShowGilReceive.IsChecked = false;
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
            EnsureLocalTranslatorModelReady(Models.Enums.TranslatorEngine.MiLMMT, cbTranslator, allowTemporaryFallback: false);
        }

        private void OpenSelectedMiLMMTModelDirectory_Click(object sender, RoutedEventArgs e)
        {
            OpenMiLMMTModelDirectory(ViewModel.SelectedMiLMMTProfile);
        }

        private async void DeleteSelectedMiLMMTModel_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await DeleteMiLMMTModelAsync(ViewModel.SelectedMiLMMTProfile);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to delete selected MiLMMT model.");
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
                await StartupMiLMMTUpgradePrompt.DeleteModelFileAsync(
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

            var window = selectedItem == Models.Enums.TranslatorEngine.MiLMMT
                ? new InitializationWindow(selectedItem, ViewModel.SelectedMiLMMTProfile)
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
                    foreach (var legacyProfile in legacyProfiles)
                    {
                        try
                        {
                            await StartupMiLMMTUpgradePrompt.DeleteModelFileAsync(
                                legacyProfile,
                                path => translator != null
                                    ? translator.UnloadModelIfLoadedAsync(path)
                                    : Task.CompletedTask);
                        }
                        catch (Exception ex)
                        {
                            Serilog.Log.Warning(ex, "Failed to delete legacy MiLMMT model file {ModelPath}.", legacyProfile.FilePath);
                        }
                    }

                    UpdateMiLMMTProfileSummary();
                });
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
                comboBox.SelectedItem = translatorEngine;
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
            return selectedItem is Models.Enums.TranslatorEngine.MiLMMT;
        }

        private bool LocalTranslatorModelExists(Models.Enums.TranslatorEngine selectedItem)
        {
            return selectedItem switch
            {
                Models.Enums.TranslatorEngine.MiLMMT => File.Exists(ViewModel.SelectedMiLMMTProfile.FilePath),
                _ => true,
            };
        }

        private void UpdateTranslatorTooltip(Models.Enums.TranslatorEngine selectedItem)
        {
            if (txtPapagoTooltip == null || txtMiLMMTTooltip == null)
            {
                return;
            }

            txtPapagoTooltip.Visibility = selectedItem == Models.Enums.TranslatorEngine.Papago
                ? Visibility.Visible
                : Visibility.Collapsed;
            txtMiLMMTTooltip.Visibility = selectedItem == Models.Enums.TranslatorEngine.MiLMMT
                ? Visibility.Visible
                : Visibility.Collapsed;
            panelMiLMMTOptions.Visibility = selectedItem == Models.Enums.TranslatorEngine.MiLMMT
                ? Visibility.Visible
                : Visibility.Collapsed;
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
                comboBox.SelectedItem = _previousLocalModelDevicePriority;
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
