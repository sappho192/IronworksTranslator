using IronworksTranslator.Models.Enums;
using IronworksTranslator.Utils.Aspect;
using Serilog;
using YamlDotNet.Serialization;

namespace IronworksTranslator.Models
{
    public partial class ChatChannel : ObservableObject
    {
        [ObservableProperty]
        [property: YamlMember(Alias = "show")]
        private bool _show;

        [ObservableProperty]
        [property: YamlMember(Alias = "code")]
        private ChatCode _code;

        [ObservableProperty]
        [property: YamlMember(Alias = "major_language")]
        private ClientLanguage _majorLanguage;

        [ObservableProperty]
        [property: YamlMember(Alias = "color")]
        private string? _color;

        [SaveSettingsOnChange]
        partial void OnShowChanged(bool value)
        {
            Log.Information("{Code}: Show changed to {Value}", Code, value);
        }

        [SaveSettingsOnChange]
        partial void OnMajorLanguageChanged(ClientLanguage value)
        {
            Log.Information("{Code}: MajorLanguage changed to {Value}", Code, value);
        }

        [SaveSettingsOnChange]
        partial void OnColorChanged(string? value)
        {
            Log.Information("{Code}: Color changed to {Value}", Code, value);
        }
    }
}
