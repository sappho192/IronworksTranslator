using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models.Enums;
using System.Globalization;
using System.Windows.Data;

namespace IronworksTranslator.Helpers.Converters
{
    internal class DialogueTranslationMethodToStringConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not DialogueTranslationMethod method || !Enum.IsDefined(typeof(DialogueTranslationMethod), method))
            {
                throw new ArgumentException("DialogueTranslationMethodToStringConverterValueMustBeAnEnum");
            }

            return EnumExtension.GetDescription(method);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string description || string.IsNullOrEmpty(description))
            {
                return Binding.DoNothing;
            }

            return EnumExtension.GetValueFromDescription<DialogueTranslationMethod>(description);
        }
    }
}
