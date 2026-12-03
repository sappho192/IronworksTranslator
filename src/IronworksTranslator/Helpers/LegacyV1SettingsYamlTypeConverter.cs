using IronworksTranslator.Models.Enums;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace IronworksTranslator.Helpers
{
    internal sealed class LegacyV1SettingsYamlTypeConverter : IYamlTypeConverter
    {
        internal const string StableTranslatorEngineValue = "MiLLMT";
        internal const string StableModelSizePrefix = "MiLLMT_";

        public bool Accepts(Type type)
        {
            var effectiveType = Nullable.GetUnderlyingType(type) ?? type;
            return effectiveType == typeof(TranslatorEngine) || effectiveType == typeof(MiLMMTModelSize);
        }

        public object ReadYaml(
            IParser parser,
            Type type,
            ObjectDeserializer rootDeserializer)
        {
            var effectiveType = Nullable.GetUnderlyingType(type) ?? type;
            var value = parser.Consume<Scalar>().Value;
            var normalizedValue = NormalizeWireValue(effectiveType, value);

            if (Enum.TryParse(effectiveType, normalizedValue, ignoreCase: false, out var parsedValue) &&
                parsedValue != null)
            {
                return parsedValue;
            }

            throw new YamlException(
                $"Unsupported {effectiveType.Name} settings value '{value}'.");
        }

        public void WriteYaml(
            IEmitter emitter,
            object? value,
            Type type,
            ObjectSerializer serializer)
        {
            ArgumentNullException.ThrowIfNull(value);

            var wireValue = value switch
            {
                TranslatorEngine.Anyder => StableTranslatorEngineValue,
                MiLMMTModelSize modelSize => ToStableModelSizeValue(modelSize),
                _ => value.ToString()!,
            };

            emitter.Emit(new Scalar(wireValue));
        }

        private static string NormalizeWireValue(Type type, string value)
        {
            if (type == typeof(TranslatorEngine) &&
                string.Equals(value, StableTranslatorEngineValue, StringComparison.Ordinal))
            {
                return nameof(TranslatorEngine.Anyder);
            }

            if (type == typeof(MiLMMTModelSize) &&
                value.StartsWith(StableModelSizePrefix, StringComparison.Ordinal))
            {
                return $"MiLMMT_{value[StableModelSizePrefix.Length..]}";
            }

            return value;
        }

        private static string ToStableModelSizeValue(MiLMMTModelSize modelSize)
        {
            return modelSize switch
            {
                MiLMMTModelSize.MiLMMT_1B => $"{StableModelSizePrefix}1B",
                MiLMMTModelSize.MiLMMT_4B => $"{StableModelSizePrefix}4B",
                MiLMMTModelSize.MiLMMT_12B => $"{StableModelSizePrefix}12B",
                MiLMMTModelSize.Ironworks_4B => $"{StableModelSizePrefix}4B",
                _ => $"{StableModelSizePrefix}1B",
            };
        }
    }
}
