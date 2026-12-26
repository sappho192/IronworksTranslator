using IronworksTranslator.Models;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Tests.TestSupport;
using IronworksTranslator.ViewModels.Pages;
using System.Windows;
using System.Windows.Media;

namespace IronworksTranslator.Tests.ViewModels;

[Collection(GlobalSettingsStateCollection.Name)]
public class ChannelSettingsViewModelTests
{
    [Fact]
    public void BuildChannelGroups_CoversEveryChannelExactlyOnceWithDistinctCwLinkshells()
    {
        using var _ = IronworksSettings.SuppressAutoSave();
        var settings = new ChannelSettings();

        var groups = SettingsViewModel.BuildChannelGroups(settings);
        var groupedCodes = groups.SelectMany(group => group.Channels).Select(channel => channel.Code).ToArray();

        Assert.NotEmpty(groups);
        Assert.Equal(settings.ChatChannels.Count, groupedCodes.Length);
        Assert.Equal(
            settings.ChatChannels.Select(channel => channel.Code).OrderBy(code => code).ToArray(),
            groupedCodes.OrderBy(code => code).ToArray());

        var cwGroup = Assert.Single(groups, group => group.Channels.Any(channel => channel.Code == ChatCode.CWLinkShell1));
        Assert.Equal(
            [
                ChatCode.CWLinkShell1,
                ChatCode.CWLinkShell2,
                ChatCode.CWLinkShell3,
                ChatCode.CWLinkShell4,
                ChatCode.CWLinkShell5,
                ChatCode.CWLinkShell6,
                ChatCode.CWLinkShell7,
                ChatCode.CWLinkShell8,
            ],
            cwGroup.Channels.Select(channel => channel.Code).ToArray());
    }

    [Fact]
    public void ChannelGroupViewModel_ShowAllAndHideAllUpdateUnderlyingChannels()
    {
        using var _ = IronworksSettings.SuppressAutoSave();
        var ch1 = new ChatChannel { Code = ChatCode.Say, Show = false, MajorLanguage = ClientLanguage.English };
        var ch2 = new ChatChannel { Code = ChatCode.Party, Show = true, MajorLanguage = ClientLanguage.English };
        var group = new ChannelGroupViewModel(
            "settings.channel.party_field",
            [("settings.channel.party_field.say", ch1), ("settings.channel.party_field.party", ch2)]);

        group.ShowAllCommand.Execute(null);
        Assert.True(ch1.Show);
        Assert.True(ch2.Show);
        Assert.All(group.Channels, item => Assert.True(item.Show));

        group.HideAllCommand.Execute(null);
        Assert.False(ch1.Show);
        Assert.False(ch2.Show);
        Assert.All(group.Channels, item => Assert.False(item.Show));
    }

    [Fact]
    public void ChannelGroupViewModel_SynchronizesGroupLanguageAndMixedHint()
    {
        using var _ = IronworksSettings.SuppressAutoSave();
        var ch1 = new ChatChannel { Code = ChatCode.Say, MajorLanguage = ClientLanguage.English };
        var ch2 = new ChatChannel { Code = ChatCode.Party, MajorLanguage = ClientLanguage.English };
        var group = new ChannelGroupViewModel(
            "settings.channel.party_field",
            [("settings.channel.party_field.say", ch1), ("settings.channel.party_field.party", ch2)]);

        Assert.Equal(ClientLanguage.English, group.SelectedLanguage);
        Assert.Equal(Visibility.Collapsed, group.MixedLanguagesHintVisibility);

        group.Channels[0].Language = ClientLanguage.Japanese;

        Assert.Null(group.SelectedLanguage);
        Assert.Equal(Visibility.Visible, group.MixedLanguagesHintVisibility);
        Assert.Equal(ClientLanguage.Japanese, ch1.MajorLanguage);
        Assert.Equal(ClientLanguage.English, ch2.MajorLanguage);

        group.SelectedLanguage = ClientLanguage.Korean;

        Assert.Equal(ClientLanguage.Korean, ch1.MajorLanguage);
        Assert.Equal(ClientLanguage.Korean, ch2.MajorLanguage);
        Assert.All(group.Channels, item => Assert.Equal(ClientLanguage.Korean, item.Language));
        Assert.Equal(Visibility.Collapsed, group.MixedLanguagesHintVisibility);
    }

    [Fact]
    public void ChannelItemViewModel_UpdatesUnderlyingColorHex()
    {
        using var _ = IronworksSettings.SuppressAutoSave();
        var ch = new ChatChannel { Code = ChatCode.Say, Color = "#FFFFFFFF" };
        var item = new ChannelItemViewModel("settings.channel.party_field.say", ch, static () => { });

        item.Color = Color.FromArgb(0xFF, 0x12, 0x34, 0x56);

        Assert.Equal("#FF123456", ch.Color);
    }
}
