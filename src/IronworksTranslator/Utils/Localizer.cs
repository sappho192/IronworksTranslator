using Lepo.i18n;
using System.Globalization;

namespace IronworksTranslator.Utils
{
    public class Localizer
    {
        public static string GetString(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            var localizationProvider = LocalizationProviderFactory.GetInstance();
            var currentCulture = localizationProvider?.GetCulture();
            var localizationSet = currentCulture != null
                ? localizationProvider?.GetLocalizationSet(currentCulture.ToString())
                : null;
            return localizationSet?[key] ?? key;
        }

        public static void ChangeLanguage(string languageCode)
        {
            var localizationProvider = LocalizationProviderFactory.GetInstance();
            localizationProvider?.SetCulture(new(languageCode));
        }

        public static CultureInfo GetCulture()
        {
            var localizationProvider = LocalizationProviderFactory.GetInstance();
            return localizationProvider?.GetCulture() ?? CultureInfo.CurrentUICulture;
        }

        public static string GetSpecificString(string key, string languageCode)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            var localizationProvider = LocalizationProviderFactory.GetInstance();
            var localizationSet = localizationProvider?.GetLocalizationSet(languageCode);
            return localizationSet?[key] ?? key;
        }
    }
}
