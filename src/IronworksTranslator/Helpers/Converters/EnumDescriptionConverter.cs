using IronworksTranslator.Helpers.Extensions;
using System.Globalization;
using System.Windows.Data;

namespace IronworksTranslator.Helpers.Converters
{
    internal sealed class EnumDescriptionConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value == null)
            {
                return null;
            }

            if (value is not Enum enumValue)
            {
                throw new ArgumentException("EnumDescriptionConverter value must be an Enum.", nameof(value));
            }

            return EnumExtension.GetDescription(enumValue);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string description || string.IsNullOrEmpty(description))
            {
                return Binding.DoNothing;
            }

            return EnumExtension.GetValueFromDescription(targetType, description);
        }
    }
}
