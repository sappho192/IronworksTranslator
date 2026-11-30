using System.Globalization;
using System.Windows.Data;
using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models.Enums;

namespace IronworksTranslator.Helpers.Converters
{
    internal class TranslatorEngineToStringConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not TranslatorEngine engine || !Enum.IsDefined(typeof(TranslatorEngine), engine))
            {
                throw new ArgumentException("TranslatorEngineToStringConverterValueMustBeAnEnum");
            }

            return EnumExtension.GetDescription(engine);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string description || string.IsNullOrEmpty(description))
            {
                return Binding.DoNothing;
            }

            return EnumExtension.GetValueFromDescription<TranslatorEngine>(description);
        }
    }
}
