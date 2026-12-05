using IronworksTranslator.Models.Settings;
using IronworksTranslator.Utils;
using IronworksTranslator.Views.Windows;
using Microsoft.Extensions.Hosting;
using Wpf.Ui;
using System.IO;
using Serilog;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Utils.Aspect;
using IronworksTranslator.Utils.Translator;

namespace IronworksTranslator.Services
{
#pragma warning disable CS8602, CS8618
    /// <summary>
    /// Managed host of the application.
    /// </summary>
    public class ApplicationHostService : IHostedService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IHostApplicationLifetime? _applicationLifetime;

        private INavigationWindow _navigationWindow;
        private bool _startupAborted;

        public ApplicationHostService(
            IServiceProvider serviceProvider,
            IHostApplicationLifetime? applicationLifetime = null)
        {
            _serviceProvider = serviceProvider;
            _applicationLifetime = applicationLifetime;
            _startupAborted = !LoadSettings();
        }

        [TraceMethod]
        private static bool LoadSettings()
        {
            AppPaths.MigrateLegacyUserData();

            var settingsPath = AppPaths.SettingsFilePath;
            var sourceSettingsPath = File.Exists(settingsPath)
                ? settingsPath
                : AppPaths.FindSettingsMigrationSourcePath();
            var isNewSettingsSchema = sourceSettingsPath == null;
            var isSettingsSchemaMigration = sourceSettingsPath != null &&
                !string.Equals(
                    sourceSettingsPath,
                    settingsPath,
                    StringComparison.OrdinalIgnoreCase);
            var settingsWereReset = false;

            using (IronworksSettings.SuppressAutoSave())
            {
                IronworksSettings? settings = null;
                if (isNewSettingsSchema)
                {
                    settings = IronworksSettings.CreateDefault();
                }
                else
                {
                    try
                    {
                        settings = IronworksSettings.DeserializeSettings(
                            File.ReadAllText(sourceSettingsPath!));
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failed to read or deserialize settings from {SettingsPath}.", sourceSettingsPath);
                    }
                }

                if (settings == null || IronworksSettings.IsSettingsFileInValid(settings))
                {
                    Log.Error("Failed to load settings.");
                    if (MessageBox.Show(Localizer.GetString("app.settings.failed_to_load"), "Error", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                    {
                        settings = IronworksSettings.CreateDefault();
                        settingsWereReset = true;
                    }
                    else
                    {
                        App.RequestShutdown();
                        return false;
                    }
                }

                IronworksSettings.Instance = settings;
                IronworksSettings.Instance.TranslatorSettings.InitializeCollectionListeners();

                // Schema 2 repairs the unversioned file once because beta.3 already
                // rewrote it with values that beta.2 cannot deserialize. Later
                // schemas must leave every previous snapshot untouched.
                var shouldRepairLegacyV1Snapshot = AppPaths.SettingsSchemaVersion == 2 &&
                    isSettingsSchemaMigration &&
                    string.Equals(
                        sourceSettingsPath,
                        AppPaths.LegacySettingsFilePath,
                        StringComparison.OrdinalIgnoreCase);

                // Repair the downgrade snapshot before creating the new schema file.
                // If the following write fails, the next launch will retry migration
                // from the already-compatible legacy snapshot.
                if (shouldRepairLegacyV1Snapshot)
                {
                    IronworksSettings.RepairLegacyV1SettingsSnapshotForBeta2(settings);
                }

                if (isNewSettingsSchema || isSettingsSchemaMigration || settingsWereReset)
                {
                    IronworksSettings.UpdateSettingsFile(settings);
                }

                if (shouldRepairLegacyV1Snapshot)
                {
                    Log.Information(
                        "Migrated settings schema from {SourcePath} to {DestinationPath} and preserved a version 1 downgrade snapshot.",
                        sourceSettingsPath,
                        settingsPath);
                }
            }

            ApplyAppLanguage();
            return true;
        }

        private static void ApplyAppLanguage()
        {
            var appLanguage = IronworksSettings.Instance.UiSettings.AppLanguage;
            string languageCode = appLanguage switch
            {
                AppLanguage.Korean => "ko-KR",
                _ => "en-US",
            };
            Localizer.ChangeLanguage(languageCode);
        }

        /// <summary>
        /// Triggered when the application host is ready to start the service.
        /// </summary>
        /// <param name="cancellationToken">Indicates that the start process has been aborted.</param>
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (_startupAborted || App.IsShutdownRequested)
            {
                return;
            }

            var stoppingToken = _applicationLifetime?.ApplicationStopping ?? CancellationToken.None;
            var miLMMTTranslator = _serviceProvider.GetService(typeof(MiLMMTTranslator)) as MiLMMTTranslator;
            miLMMTTranslator?.ConfigureNativeBackendAtStartup();
            if (_serviceProvider.GetService(typeof(MiLMMTGlossaryService)) is MiLMMTGlossaryService glossaryService)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await glossaryService.RefreshAsync(stoppingToken).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Background MiLMMT glossary refresh failed at startup.");
                    }
                }, stoppingToken);
            }

            await HandleActivationAsync();

            var translatorSettings = IronworksSettings.Instance.TranslatorSettings;
            var activeEngine = translatorSettings.TranslatorEngine;
            var clientLanguage = translatorSettings.ClientLanguage;
            _ = Task.Run(
                () => StartupTranslatorWarmup.RunAsync(
                    _serviceProvider,
                    activeEngine,
                    clientLanguage,
                    stoppingToken),
                stoppingToken);
        }

        /// <summary>
        /// Triggered when the application host is performing a graceful shutdown.
        /// </summary>
        /// <param name="cancellationToken">Indicates that the shutdown process should no longer be graceful.</param>
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
        }

        /// <summary>
        /// Creates main window during activation.
        /// </summary>
        private async Task HandleActivationAsync()
        {
            if (!Application.Current.Windows.OfType<MainWindow>().Any())
            {
                _navigationWindow = (
                    _serviceProvider.GetService(typeof(INavigationWindow)) as INavigationWindow
                )!;
                _navigationWindow!.ShowWindow();

                _navigationWindow.Navigate(typeof(Views.Pages.DashboardPage));
            }

            await Task.CompletedTask;
        }
    }
#pragma warning restore CS8602, CS8618
}
