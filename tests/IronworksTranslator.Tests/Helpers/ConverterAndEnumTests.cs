using IronworksTranslator.Helpers.Converters;
using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models.Enums;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace IronworksTranslator.Tests.Helpers;

public class ConverterAndEnumTests
{
    [Fact]
    public void EnumDescriptionConverter_RoundTripsEveryDefinedEnumValue_AndHandlesNullableAndNullSafely()
    {
        var converter = new EnumDescriptionConverter();
        AssertEnumConverterRoundTrip<AppLanguage>(converter);
        AssertEnumConverterRoundTrip<ClientLanguage>(converter);
        AssertEnumConverterRoundTrip<DialogueTranslationMethod>(converter);
        AssertEnumConverterRoundTrip<TranslatorEngine>(converter);
        AssertEnumConverterRoundTrip<AnyderModelTier>(converter);
        AssertEnumConverterRoundTrip<LocalModelDevicePriority>(converter);
        AssertEnumConverterRoundTrip<MiLMMTModelSize>(converter);
        AssertEnumConverterRoundTrip<MiLMMTQuantization>(converter);

        Assert.Null(converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal(
            ClientLanguage.English,
            converter.ConvertBack(EnumExtension.GetDescription(ClientLanguage.English), typeof(ClientLanguage?), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void EnumExtension_GetValueFromDescription_IgnoresNonStaticValueField()
    {
        Assert.Throws<ArgumentException>(() => EnumExtension.GetValueFromDescription<TranslatorEngine>("value__"));
    }

    [Fact]
    public void EnumToBooleanConverter_ConvertBack_ReturnsDoNothingWhenUnchecked()
    {
        var converter = new EnumToBooleanConverter();

        Assert.Same(
            Binding.DoNothing,
            converter.ConvertBack(false, typeof(ApplicationTheme), nameof(ApplicationTheme.Dark), CultureInfo.InvariantCulture));
        Assert.Equal(
            ApplicationTheme.Dark,
            converter.ConvertBack(true, typeof(ApplicationTheme), nameof(ApplicationTheme.Dark), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void OpacityToBackgroundBrushConverter_FreezesBrushAndHandlesNaN()
    {
        var converter = new OpacityToBackgroundBrushConverter();

        var nanBrush = Assert.IsType<SolidColorBrush>(
            converter.Convert(double.NaN, typeof(Brush), "Black", CultureInfo.InvariantCulture));
        Assert.True(nanBrush.IsFrozen);
        Assert.Equal(Colors.Black, nanBrush.Color);

        var halfBrush = Assert.IsType<SolidColorBrush>(
            converter.Convert(0.5, typeof(Brush), "Black", CultureInfo.InvariantCulture));
        Assert.True(halfBrush.IsFrozen);
        Assert.Equal((byte)(0.5 * 255), halfBrush.Color.A);
    }

    private static void AssertEnumConverterRoundTrip<TEnum>(IValueConverter converter)
        where TEnum : struct, Enum
    {
        foreach (var value in Enum.GetValues<TEnum>())
        {
            var expectedDescription = EnumExtension.GetDescription(value);
            var converted = converter.Convert(value, typeof(string), null, CultureInfo.InvariantCulture);
            Assert.Equal(expectedDescription, converted);

            var roundTripped = converter.ConvertBack(converted, typeof(TEnum), null, CultureInfo.InvariantCulture);
            Assert.Equal(value, roundTripped);
        }

        Assert.Same(Binding.DoNothing, converter.ConvertBack(null, typeof(TEnum), null, CultureInfo.InvariantCulture));
        Assert.Same(Binding.DoNothing, converter.ConvertBack(string.Empty, typeof(TEnum), null, CultureInfo.InvariantCulture));
    }
}
