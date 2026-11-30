using System.Globalization;
using System.Windows.Data;
using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models.Enums;

namespace IronworksTranslator.Helpers.Converters
{
    internal class LocalModelDevicePriorityToStringConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is LocalModelDevicePriority priority ? EnumExtension.GetDescription(priority) : string.Empty;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string description || string.IsNullOrEmpty(description))
            {
                return Binding.DoNothing;
            }

            return EnumExtension.GetValueFromDescription<LocalModelDevicePriority>(description);
        }
    }
}
