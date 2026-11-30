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
            return (T)GetValueFromDescription(typeof(T), description);
        }

        public static object GetValueFromDescription(Type enumType, string description)
        {
            var effectiveType = Nullable.GetUnderlyingType(enumType) ?? enumType;
            if (!effectiveType.IsEnum)
            {
                throw new ArgumentException($"Type '{effectiveType.FullName}' is not an enum.", nameof(enumType));
            }

            foreach (var field in effectiveType.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (Attribute.GetCustomAttribute(field,
                typeof(DescriptionAttribute)) is DescriptionAttribute attribute)
                {
                    if (attribute.Description == description && field.GetValue(null) is { } typedValue)
                        return typedValue;
                }
                else
                {
                    if (field.Name == description && field.GetValue(null) is { } typedValue)
                        return typedValue;
                }
            }

            throw new ArgumentException("Not found.", nameof(description));
        }
    }
}
