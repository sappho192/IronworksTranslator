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
    public void EnumDescriptionConverter_MapsConcreteDescriptionsAndRoundTripsUiEnums()
    {
        var converter = new EnumDescriptionConverter();

        Assert.Equal("Anyder (추천)", converter.Convert(TranslatorEngine.Anyder, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("Papago", converter.Convert(TranslatorEngine.Papago, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("DeepL (API)", converter.Convert(TranslatorEngine.DeepL_API, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("한국어", converter.Convert(ClientLanguage.Korean, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("日本語", converter.Convert(ClientLanguage.Japanese, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("한국어", converter.Convert(AppLanguage.Korean, typeof(string), null, CultureInfo.InvariantCulture));

        Assert.Equal(TranslatorEngine.Anyder, converter.ConvertBack("Anyder (추천)", typeof(TranslatorEngine), null, CultureInfo.InvariantCulture));
        Assert.Equal(ClientLanguage.English, converter.ConvertBack("English", typeof(ClientLanguage?), null, CultureInfo.InvariantCulture));
        Assert.Null(converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));

        var collectionExtension = new EnumToCollectionExtension { EnumType = typeof(TranslatorEngine) };
        var items = Assert.IsAssignableFrom<IEnumerable<string>>(collectionExtension.ProvideValue(null!)).ToArray();
        Assert.Equal(["Papago", "DeepL (API)", "Anyder (추천)"], items);

        AssertEnumConverterRoundTrip<AppLanguage>(converter);
        AssertEnumConverterRoundTrip<ClientLanguage>(converter);
        AssertEnumConverterRoundTrip<DialogueTranslationMethod>(converter);
        AssertEnumConverterRoundTrip<TranslatorEngine>(converter);
        AssertEnumConverterRoundTrip<AnyderModelTier>(converter);
        AssertEnumConverterRoundTrip<LocalModelDevicePriority>(converter);
    }

    [Fact]
    public void EnumExtension_GetValueFromDescription_IgnoresNonStaticValueField()
    {
        Assert.Throws<ArgumentException>(() => EnumExtension.GetValueFromDescription(typeof(TranslatorEngine), "value__"));
    }

    [Fact]
    public void EnumToBooleanConverter_ConvertsActiveThemeAndHandlesConvertBack()
    {
        var converter = new EnumToBooleanConverter();

        Assert.Equal(true, converter.Convert(ApplicationTheme.Dark, typeof(bool), nameof(ApplicationTheme.Dark), CultureInfo.InvariantCulture));
        Assert.Equal(false, converter.Convert(ApplicationTheme.Dark, typeof(bool), nameof(ApplicationTheme.Light), CultureInfo.InvariantCulture));
        Assert.Throws<ArgumentException>(() => converter.Convert(ApplicationTheme.Dark, typeof(bool), 123, CultureInfo.InvariantCulture));
        Assert.Throws<ArgumentException>(() => converter.Convert((ApplicationTheme)999, typeof(bool), nameof(ApplicationTheme.Dark), CultureInfo.InvariantCulture));

        Assert.Same(
            Binding.DoNothing,
            converter.ConvertBack(false, typeof(ApplicationTheme), nameof(ApplicationTheme.Dark), CultureInfo.InvariantCulture));
        Assert.Equal(
            ApplicationTheme.Dark,
            converter.ConvertBack(true, typeof(ApplicationTheme), nameof(ApplicationTheme.Dark), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void OpacityToBackgroundBrushConverter_FreezesBrushClampsOpacityAndParsesColor()
    {
        var converter = new OpacityToBackgroundBrushConverter();

        var nanBrush = Assert.IsType<SolidColorBrush>(
            converter.Convert(double.NaN, typeof(Brush), "Black", CultureInfo.InvariantCulture));
        Assert.True(nanBrush.IsFrozen);
        Assert.Equal(Colors.Black, nanBrush.Color);

        var halfBrush = Assert.IsType<SolidColorBrush>(
            converter.Convert(0.5, typeof(Brush), "RosyBrown", CultureInfo.InvariantCulture));
        Assert.True(halfBrush.IsFrozen);
        Assert.Equal((byte)127, halfBrush.Color.A);
        Assert.Equal(Colors.RosyBrown.R, halfBrush.Color.R);
        Assert.Equal(Colors.RosyBrown.G, halfBrush.Color.G);
        Assert.Equal(Colors.RosyBrown.B, halfBrush.Color.B);

        var lowBrush = Assert.IsType<SolidColorBrush>(
            converter.Convert(-0.5, typeof(Brush), "RosyBrown", CultureInfo.InvariantCulture));
        Assert.Equal((byte)0, lowBrush.Color.A);

        var highBrush = Assert.IsType<SolidColorBrush>(
            converter.Convert(1.5, typeof(Brush), "RosyBrown", CultureInfo.InvariantCulture));
        Assert.Equal((byte)255, highBrush.Color.A);
    }

    private static void AssertEnumConverterRoundTrip<TEnum>(IValueConverter converter)
        where TEnum : struct, Enum
    {
        foreach (var value in Enum.GetValues<TEnum>())
        {
            var converted = Assert.IsType<string>(converter.Convert(value, typeof(string), null, CultureInfo.InvariantCulture));
            Assert.False(string.IsNullOrWhiteSpace(converted));

            var roundTripped = converter.ConvertBack(converted, typeof(TEnum), null, CultureInfo.InvariantCulture);
            Assert.Equal(value, roundTripped);
        }

        Assert.Same(Binding.DoNothing, converter.ConvertBack(null, typeof(TEnum), null, CultureInfo.InvariantCulture));
        Assert.Same(Binding.DoNothing, converter.ConvertBack(string.Empty, typeof(TEnum), null, CultureInfo.InvariantCulture));
    }
}
