using System.Globalization;
using System.Windows.Data;
using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models.Enums;

namespace IronworksTranslator.Helpers.Converters
{
    internal class MiLMMTModelSizeToStringConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is MiLMMTModelSize modelSize ? EnumExtension.GetDescription(modelSize) : string.Empty;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string description || string.IsNullOrEmpty(description))
            {
                return Binding.DoNothing;
            }

            return EnumExtension.GetValueFromDescription<MiLMMTModelSize>(description);
        }
    }
}
