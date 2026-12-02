using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services;
using IronworksTranslator.Utils;
using Serilog;

namespace IronworksTranslator.Views.Windows
{
    /// <summary>
    /// InitializationWindow.xaml에 대한 상호 작용 논리
    /// </summary>
    public partial class InitializationWindow : Window
    {
        private readonly ModelDownloadService _downloadService;
        private readonly TranslatorEngine? _requestedEngine;
        private readonly MiLMMTModelProfile? _requestedMiLMMTProfile;
        private readonly bool _isAutomaticFallback;
        private readonly CancellationTokenSource _downloadCancellation = new();
        private readonly CancellationTokenSource _closeDelayCancellation = new();
        private bool _isRunning;
        private bool _isClosed;

        /// <summary>
        /// A download that delivers no data for this long is treated as dead instead of waiting forever.
        /// </summary>
        internal static readonly TimeSpan DownloadStallTimeout = ModelDownloadService.DownloadStallTimeout;

        /// <summary>
        /// True when the requested model is ready. Only meaningful after the window closes.
        /// </summary>
        public bool Succeeded { get; private set; }

        /// <param name="isAutomaticFallback">
        /// When true the download was started by the translator fallback instead of the user, so the window
        /// explains why and leaves reporting a failure to the caller. Either way, failures and cancellation are
        /// reported through <see cref="Succeeded"/> and never shut the app down.
        /// </param>
        public InitializationWindow(
            TranslatorEngine? requestedEngine = null,
            MiLMMTModelProfile? requestedMiLMMTProfile = null,
            bool isAutomaticFallback = false,
            ModelDownloadService? downloadService = null)
        {
            _requestedEngine = requestedEngine;
            _requestedMiLMMTProfile = requestedMiLMMTProfile;
            _isAutomaticFallback = isAutomaticFallback;
            _downloadService = downloadService ?? new ModelDownloadService();

            InitializeComponent();
            if (_isAutomaticFallback)
            {
                txtFallbackNotice.Text = Localizer.GetString("translator.fallback.download.notice");
                txtFallbackNotice.Visibility = Visibility.Visible;
                Height += 56;
            }

            Loaded += InitializationWindow_Loaded;
        }

        private async void InitializationWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= InitializationWindow_Loaded;
            await RunPreparationAsync();
        }

        private async Task RunPreparationAsync()
        {
            _isRunning = true;
            try
            {
                txtProgress.Text = Localizer.GetString("downloader.worker.progress.ready.model");

                var selectedEngine = _requestedEngine
                    ?? IronworksSettings.Instance?.TranslatorSettings?.TranslatorEngine
                    ?? TranslatorEngine.Papago;

                if (selectedEngine is TranslatorEngine.MiLMMT or TranslatorEngine.Anyder)
                {
                    var profile = _requestedMiLMMTProfile
                        ?? (selectedEngine == TranslatorEngine.Anyder
                            ? AnyderModelProfiles.Default
                            : MiLMMTModelProfiles.GetCurrent());
                    var progress = new Progress<ModelDownloadProgress>(ApplyProgress);
                    await _downloadService.PrepareMiLMMTModelAsync(
                        profile,
                        progress,
                        _downloadCancellation.Token);
                }
                else
                {
                    pbWorker.Value = 100;
                }

                // A close request during verification arrives after the download finished, so check it here too:
                // a cancelled run must not report success even if the model turned out to be fine.
                _downloadCancellation.Token.ThrowIfCancellationRequested();

                Succeeded = true;
                pbWorker.Value = 100;
                txtProgress.Text = Localizer.GetString("downloader.worker.progress.ready.complete");
                prWorker.Visibility = Visibility.Collapsed;
            }
            catch (OperationCanceledException) when (_downloadCancellation.IsCancellationRequested)
            {
                Succeeded = false;
                Log.Information("Model preparation was cancelled before it finished.");
                _isRunning = false;
                SafeClose();
                return;
            }
            catch (Exception ex)
            {
                Succeeded = false;
                Log.Error(ex, "Model preparation failed. Automatic fallback: {IsAutomaticFallback}", _isAutomaticFallback);

                // The window only opens in a running app (Settings or the fallback), so a failed download
                // is recoverable: the caller restores a usable engine instead of the app exiting.
                // The fallback reports its own failure, so only the user-started download needs a dialog here.
                if (!_isAutomaticFallback)
                {
                    MessageBox.Show(Localizer.GetString("downloader.error.initialization"));
                }

                _isRunning = false;
                SafeClose();
                return;
            }
            finally
            {
                _isRunning = false;
            }

            try
            {
                await Task.Delay(2000, _closeDelayCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            SafeClose();
        }

        private void ApplyProgress(ModelDownloadProgress update)
        {
            if (_isClosed)
            {
                return;
            }

            pbWorker.Value = update.OverallPercent;
            pbDownloader.Value = update.DownloadPercent;
            if (!string.IsNullOrEmpty(update.DisplayName))
            {
                txtDownloaderFilename.Text = update.DisplayName;
            }

            switch (update.Stage)
            {
                case ModelDownloadStage.Preparing:
                    txtProgress.Text = Localizer.GetString("downloader.worker.progress.ready.model");
                    break;
                case ModelDownloadStage.Downloading:
                    txtProgress.Text = Localizer.GetString("downloader.worker.progress.download.milmmt");
                    if (update.DownloadedBytes == 0)
                    {
                        txtDownloaderBytes.Text = string.Empty;
                    }
                    else if (update.TotalBytes is > 0)
                    {
                        txtDownloaderBytes.Text = string.Format(
                            Localizer.GetString("downloader.worker.progress.download.bytes.total"),
                            ToMiB(update.DownloadedBytes),
                            ToMiB(update.TotalBytes.Value));
                    }
                    else
                    {
                        txtDownloaderBytes.Text = string.Format(
                            Localizer.GetString("downloader.worker.progress.download.bytes"),
                            ToMiB(update.DownloadedBytes));
                    }
                    break;
                case ModelDownloadStage.Verifying:
                    txtProgress.Text = Localizer.GetString("downloader.worker.progress.hash.model.milmmt");
                    break;
                case ModelDownloadStage.Completed:
                    txtDownloaderBytes.Text = Localizer.GetString("downloader.worker.progress.download.complete");
                    break;
            }
        }

        private void SafeClose()
        {
            if (!_isClosed)
            {
                Close();
            }
        }

        private static double ToMiB(long bytes)
        {
            return bytes / 1024d / 1024d;
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // Closing the window (e.g. Alt+F4) cancels the download, but the window stays open until the async
            // workflow has unwound and removed the partial file; RunPreparationAsync then closes it cleanly.
            if (_isRunning)
            {
                e.Cancel = true;
                if (!_downloadCancellation.IsCancellationRequested)
                {
                    Log.Information("Model download was cancelled by the user.");
                    _downloadCancellation.Cancel();
                }
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _isClosed = true;
            try { _closeDelayCancellation.Cancel(); } catch (ObjectDisposedException) { }
            try { _downloadCancellation.Cancel(); } catch (ObjectDisposedException) { }
            _closeDelayCancellation.Dispose();
            _downloadCancellation.Dispose();
            base.OnClosed(e);
        }
    }
}
