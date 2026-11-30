using IronworksTranslator.Models.Settings;

namespace IronworksTranslator.ViewModels.Pages
{
    public partial class SettingsViewModel
    {
        public IReadOnlyList<ChannelGroupViewModel> ChannelGroups { get; } = BuildChannelGroups(
            IronworksSettings.Instance?.ChannelSettings ?? new ChannelSettings());

        internal static IReadOnlyList<ChannelGroupViewModel> BuildChannelGroups(ChannelSettings channels)
        {
            return
            [
                new ChannelGroupViewModel(
                    "settings.channel.party_field",
                    [
                        ("settings.channel.party_field.echo", channels.Echo),
                        ("settings.channel.party_field.say", channels.Say),
                        ("settings.channel.party_field.yell", channels.Yell),
                        ("settings.channel.party_field.shout", channels.Shout),
                        ("settings.channel.party_field.tell", channels.Tell),
                        ("settings.channel.party_field.party", channels.Party),
                        ("settings.channel.party_field.alliance", channels.Alliance),
                        ("settings.channel.party_field.emote", channels.Emote),
                        ("settings.channel.party_field.emote_custom", channels.EmoteCustom),
                    ]),
                new ChannelGroupViewModel(
                    "settings.channel.community",
                    [
                        ("settings.channel.community.freecompany", channels.Freecompany),
                        ("settings.channel.community.novice", channels.Novice),
                    ]),
                new ChannelGroupViewModel(
                    "settings.channel.linkshell",
                    [
                        ("settings.channel.linkshell.ch1", channels.Linkshell1),
                        ("settings.channel.linkshell.ch2", channels.Linkshell2),
                        ("settings.channel.linkshell.ch3", channels.Linkshell3),
                        ("settings.channel.linkshell.ch4", channels.Linkshell4),
                        ("settings.channel.linkshell.ch5", channels.Linkshell5),
                        ("settings.channel.linkshell.ch6", channels.Linkshell6),
                        ("settings.channel.linkshell.ch7", channels.Linkshell7),
                        ("settings.channel.linkshell.ch8", channels.Linkshell8),
                    ]),
                new ChannelGroupViewModel(
                    "settings.channel.cw_linkshell",
                    [
                        ("settings.channel.cw_linkshell.ch1", channels.CwLinkshell1),
                        ("settings.channel.cw_linkshell.ch2", channels.CwLinkshell2),
                        ("settings.channel.cw_linkshell.ch3", channels.CwLinkshell3),
                        ("settings.channel.cw_linkshell.ch4", channels.CwLinkshell4),
                        ("settings.channel.cw_linkshell.ch5", channels.CwLinkshell5),
                        ("settings.channel.cw_linkshell.ch6", channels.CwLinkshell6),
                        ("settings.channel.cw_linkshell.ch7", channels.CwLinkshell7),
                        ("settings.channel.cw_linkshell.ch8", channels.CwLinkshell8),
                    ]),
                new ChannelGroupViewModel(
                    "settings.channel.system",
                    [
                        ("settings.channel.system.notice", channels.Notice),
                        ("settings.channel.system.system", channels.System),
                        ("settings.channel.system.error", channels.Error),
                        ("settings.channel.system.npc_dialog", channels.NpcDialog),
                        ("settings.channel.system.npc_announce", channels.NpcAnnounce),
                        ("settings.channel.system.boss_quotes", channels.BossQuotes),
                        ("settings.channel.system.recruitment", channels.Recruitment),
                        ("settings.channel.system.gather", channels.Gather),
                        ("settings.channel.system.market_sold", channels.MarketSold),
                        ("settings.channel.system.gil_receive", channels.GilReceive),
                    ]),
            ];
        }
    }
}
