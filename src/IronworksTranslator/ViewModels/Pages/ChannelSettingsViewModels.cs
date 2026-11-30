using IronworksTranslator.Models;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Utils;
using System.Windows.Media;

namespace IronworksTranslator.ViewModels.Pages
{
    public partial class ChannelItemViewModel : ObservableObject
    {
        private readonly ChatChannel _channel;
        private readonly Action _onLanguageChanged;
        private bool _suppressLanguageCallback;

        [ObservableProperty]
        private bool _show;

        [ObservableProperty]
        private ClientLanguage _language;

        [ObservableProperty]
        private Color _color;

        public string DisplayName { get; }
        public ChatCode Code => _channel.Code;

        public ChannelItemViewModel(string localizationKey, ChatChannel channel, Action onLanguageChanged)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _onLanguageChanged = onLanguageChanged ?? throw new ArgumentNullException(nameof(onLanguageChanged));
            DisplayName = Localizer.GetString(localizationKey);
            _show = channel.Show;
            _language = channel.MajorLanguage;
            _color = ParseColorOrFallback(channel.Color);
        }

        partial void OnShowChanged(bool value)
        {
            if (_channel.Show != value)
            {
                _channel.Show = value;
            }
        }

        partial void OnLanguageChanged(ClientLanguage value)
        {
            if (_channel.MajorLanguage != value)
            {
                _channel.MajorLanguage = value;
            }

            if (!_suppressLanguageCallback)
            {
                _onLanguageChanged();
            }
        }

        partial void OnColorChanged(Color value)
        {
            var hex = value.ToString();
            if (!string.Equals(_channel.Color, hex, StringComparison.OrdinalIgnoreCase))
            {
                _channel.Color = hex;
            }
        }

        internal void ApplyLanguageFromGroup(ClientLanguage language)
        {
            _suppressLanguageCallback = true;
            try
            {
                Language = language;
                if (_channel.MajorLanguage != language)
                {
                    _channel.MajorLanguage = language;
                }
            }
            finally
            {
                _suppressLanguageCallback = false;
            }
        }

        private static Color ParseColorOrFallback(string? colorString)
        {
            if (!string.IsNullOrWhiteSpace(colorString))
            {
                try
                {
                    if (ColorConverter.ConvertFromString(colorString) is Color parsed)
                    {
                        return parsed;
                    }
                }
                catch
                {
                }
            }

            return Colors.White;
        }
    }

    public partial class ChannelGroupViewModel : ObservableObject
    {
        private bool _isSyncingGroupLanguage;

        public string DisplayName { get; }
        public IReadOnlyList<ChannelItemViewModel> Channels { get; }

        [ObservableProperty]
        private ClientLanguage? _selectedLanguage;

        [ObservableProperty]
        private Visibility _mixedLanguagesHintVisibility = Visibility.Collapsed;

        public ChannelGroupViewModel(
            string groupLocalizationKey,
            IEnumerable<(string LocalizationKey, ChatChannel Channel)> channelEntries)
        {
            DisplayName = Localizer.GetString(groupLocalizationKey);
            Channels = channelEntries
                .Select(entry => new ChannelItemViewModel(entry.LocalizationKey, entry.Channel, SyncGroupLanguageFromChannels))
                .ToList();
            SyncGroupLanguageFromChannels();
        }

        partial void OnSelectedLanguageChanged(ClientLanguage? value)
        {
            if (_isSyncingGroupLanguage || value is not { } selectedLanguage)
            {
                return;
            }

            _isSyncingGroupLanguage = true;
            try
            {
                foreach (var channel in Channels)
                {
                    channel.ApplyLanguageFromGroup(selectedLanguage);
                }

                MixedLanguagesHintVisibility = Visibility.Collapsed;
            }
            finally
            {
                _isSyncingGroupLanguage = false;
            }
        }

        [RelayCommand]
        private void ShowAll()
        {
            foreach (var channel in Channels)
            {
                channel.Show = true;
            }
        }

        [RelayCommand]
        private void HideAll()
        {
            foreach (var channel in Channels)
            {
                channel.Show = false;
            }
        }

        public void SyncGroupLanguageFromChannels()
        {
            if (_isSyncingGroupLanguage || Channels.Count == 0)
            {
                return;
            }

            var firstLanguage = Channels[0].Language;
            var allSame = Channels.All(channel => channel.Language == firstLanguage);

            _isSyncingGroupLanguage = true;
            try
            {
                SelectedLanguage = allSame ? firstLanguage : null;
                MixedLanguagesHintVisibility = allSame ? Visibility.Collapsed : Visibility.Visible;
            }
            finally
            {
                _isSyncingGroupLanguage = false;
            }
        }
    }
}
