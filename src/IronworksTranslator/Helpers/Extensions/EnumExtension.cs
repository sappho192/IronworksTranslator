using System.ComponentModel;
using System.Reflection;

namespace IronworksTranslator.Helpers.Extensions
{
    public static class EnumExtension
    {
        public static string GetDescription(Enum value)
        {
            return value.GetType()
                .GetField(value.ToString())
                ?.GetCustomAttributes(typeof(DescriptionAttribute), false)
                .Cast<DescriptionAttribute>()
                .FirstOrDefault()
                ?.Description
                ?? value.ToString();
        }

        public static T GetValueFromDescription<T>(string description) where T : Enum
        {
            foreach (var field in typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (Attribute.GetCustomAttribute(field,
                typeof(DescriptionAttribute)) is DescriptionAttribute attribute)
                {
                    if (attribute.Description == description && field.GetValue(null) is T typedValue)
                        return typedValue;
                }
                else
                {
                    if (field.Name == description && field.GetValue(null) is T typedValue)
                        return typedValue;
                }
            }

            throw new ArgumentException("Not found.", nameof(description));
        }
    }
}
