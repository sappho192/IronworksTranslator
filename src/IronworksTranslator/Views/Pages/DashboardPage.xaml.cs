using IronworksTranslator.ViewModels.Pages;
using IronworksTranslator.Views.Windows;
using IronworksTranslator.Utils.UI;
using Serilog;
using Wpf.Ui.Abstractions.Controls;
using Wpf.Ui.Controls;

namespace IronworksTranslator.Views.Pages
{
    public partial class DashboardPage : INavigableView<DashboardViewModel>
    {
        public DashboardViewModel ViewModel { get; }
        private bool _startupPromptsScheduled;

        public DashboardPage(DashboardViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = this;

            InitializeComponent();

            Loaded += DashboardPage_Loaded;
        }

        private async void DashboardPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_startupPromptsScheduled)
            {
                _startupPromptsScheduled = true;
                _ = RunStartupPromptsSafeAsync();
            }

            try
            {
                await ViewModel.LoadReleaseNotesAsync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to load release notes on dashboard load.");
            }
        }

        private async Task RunStartupPromptsSafeAsync()
        {
            try
            {
                await ViewModel.RunStartupPromptsAsync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed while running startup prompts on dashboard.");
            }
        }

        private void tsShowChatWindow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleSwitch ui)
            {
                var chatWindow = App.GetService<ChatWindow>();
                if (ui.IsChecked == true)
                {
                    TranslationWindowVisibility.SetVisible(chatWindow, true);
                }
                else
                {
                    TranslationWindowVisibility.SetVisible(chatWindow, false);
                }
            }
        }
    }
}
