using YamlDotNet.Serialization.TypeInspectors;
using YamlDotNet.Serialization;

namespace IronworksTranslator.Helpers
{
    public class SettingsTypeInspector : TypeInspectorSkeleton
    {
        private readonly ITypeInspector _innerTypeDescriptor;

        public SettingsTypeInspector(ITypeInspector innerTypeDescriptor)
        {
            _innerTypeDescriptor = innerTypeDescriptor;
        }

        public override string GetEnumName(Type enumType, string name) => _innerTypeDescriptor.GetEnumName(enumType, name);
        public override string GetEnumValue(object enumValue) => _innerTypeDescriptor.GetEnumValue(enumValue);
        public override bool HasParseMethod(Type type) => _innerTypeDescriptor.HasParseMethod(type);
        public override object? Parse(string value, Type type) => _innerTypeDescriptor.Parse(value, type);

        public override IEnumerable<IPropertyDescriptor> GetProperties(Type type, object? container)
        {
            var props = _innerTypeDescriptor.GetProperties(type, container);
            props = props.Where(p => p.Name != "is_active"); // Ignore the Property which is from the base class, ObservableRecipient
            return props;
        }
    }
}
