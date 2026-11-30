using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Cloudflare;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.ViewModels.Dialogs;
using IronworksTranslator.Views.Dialogs;
using IronworksTranslator.Views.Windows;
using Wpf.Ui;
using Wpf.Ui.Controls;
using Wpf.Ui.Extensions;
using MessageBox = System.Windows.MessageBox;

namespace IronworksTranslator.Services
{
    public sealed class TranslationReportService
    {
        private readonly IContentDialogService _contentDialogService;
        private readonly BiggsWorker _biggsWorker;
        private readonly ITranslationDispatcher _translationDispatcher;
        private int _isDialogOpen;

        public TranslationReportService(
            IContentDialogService contentDialogService,
            BiggsWorker biggsWorker,
            ITranslationDispatcher translationDispatcher)
        {
            _contentDialogService = contentDialogService;
            _biggsWorker = biggsWorker;
            _translationDispatcher = translationDispatcher;
        }

        public async Task ShowReportDialogAsync(
            TranslationText translationText,
            CancellationToken cancellationToken = default)
        {
            if (translationText == null || string.IsNullOrWhiteSpace(translationText.OriginalText))
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _isDialogOpen, 1, 0) != 0)
            {
                return;
            }

            try
            {
                var mainWindow = App.GetServices<INavigationWindow>().OfType<MainWindow>().Single();
                if (mainWindow.WindowState == WindowState.Minimized || mainWindow.Visibility != Visibility.Visible)
                {
                    mainWindow.WindowState = WindowState.Normal;
                    mainWindow.Show();
                }

                mainWindow.Activate();

                var isDeepLAvailable = IronworksSettings.Instance?.TranslatorSettings?.DeeplApiKeys?
                    .Any(key => !string.IsNullOrWhiteSpace(key)) == true;

                var viewModel = new TranslationReportViewModel(
                    translationText,
                    TranslateDraftAsync,
                    isDeepLAvailable);

                while (true)
                {
                    var content = new TranslationReportDialogContent(viewModel);
                    var dialogResult = await _contentDialogService.ShowSimpleDialogAsync(
                        new SimpleContentDialogCreateOptions
                        {
                            Title = Localizer.GetString("chat.report"),
                            Content = content,
                            PrimaryButtonText = Localizer.GetString("chat.report.primary"),
                            CloseButtonText = Localizer.GetString("cancel"),
                        },
                        cancellationToken);

                    if (dialogResult != ContentDialogResult.Primary)
                    {
                        return;
                    }

                    if (!viewModel.CanSubmit)
                    {
                        viewModel.DraftStatusMessage = Localizer.GetString("chat.report.empty_change");
                        continue;
                    }

                    var payload = viewModel.BuildRequest(BuildInfo.ReleaseVersion);
                    var result = await _biggsWorker.SubmitReportAsync(payload, cancellationToken);
                    if (result.IsSuccess)
                    {
                        MessageBox.Show(Localizer.GetString("chat.report.send.success"));
                        return;
                    }

                    viewModel.DraftStatusMessage = Localizer.GetString("chat.report.send.fail");
                }
            }
            finally
            {
                Interlocked.Exchange(ref _isDialogOpen, 0);
            }
        }

        private Task<string> TranslateDraftAsync(
            TranslatorEngine engine,
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (engine is not (TranslatorEngine.Papago or TranslatorEngine.DeepL_API))
            {
                return Task.FromResult(input);
            }

            return Task.Run(
                () => _translationDispatcher.TranslateAsync(
                    input,
                    sourceLanguage,
                    targetLanguage,
                    engine,
                    MiLMMTTranslationKind.Manual,
                    cancellationToken: cancellationToken),
                cancellationToken);
        }
    }
}
