using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models.Enums;
using System.Globalization;
using System.Windows.Data;

namespace IronworksTranslator.Helpers.Converters
{
    internal class AppLanguageToStringConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not AppLanguage language || !Enum.IsDefined(typeof(AppLanguage), language))
            {
                throw new ArgumentException("AppLanguageToStringConverterValueMustBeAnEnum");
            }

            return EnumExtension.GetDescription(language);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string description || string.IsNullOrEmpty(description))
            {
                return Binding.DoNothing;
            }

            return EnumExtension.GetValueFromDescription<AppLanguage>(description);
        }
    }
}
