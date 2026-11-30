using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models.Enums;
using System.Globalization;
using System.Windows.Data;

namespace IronworksTranslator.Helpers.Converters
{
    internal class ClientLanguageToStringConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not ClientLanguage language || !Enum.IsDefined(typeof(ClientLanguage), language))
            {
                throw new ArgumentException("ClientLanguageToStringConverterValueMustBeAnEnum");
            }

            return EnumExtension.GetDescription(language);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string description || string.IsNullOrEmpty(description))
            {
                return Binding.DoNothing;
            }

            return EnumExtension.GetValueFromDescription<ClientLanguage>(description);
        }
    }
}
