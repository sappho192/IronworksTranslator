using CommunityToolkit.Mvvm.Messaging;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.ViewModels.Pages;
using IronworksTranslator.Views.Windows;

namespace IronworksTranslator.Tests.ViewModels;

public class DashboardViewModelTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void ShouldAllowWindowClose_AllowsClosingOnlyDuringShutdown(
        bool isShutdownRequested,
        bool dispatcherHasShutdownStarted,
        bool expected)
    {
        Assert.Equal(
            expected,
            DialogueWindow.ShouldAllowWindowClose(isShutdownRequested, dispatcherHasShutdownStarted));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void IsDialogueWindowEffectivelyVisible_CombinesVisibilityAndChatRouting(
        bool dialogueWindowVisible,
        bool showDialogueInChat,
        bool expected)
    {
        using var _ = IronworksSettings.SuppressAutoSave();
        var uiSettings = new UISettings { DialogueWindowVisible = dialogueWindowVisible };
        var chatUiSettings = new ChatUISettings { ShowDialogueInChat = showDialogueInChat };
        try
        {
            Assert.Equal(
                expected,
                DialogueWindow.IsDialogueWindowEffectivelyVisible(uiSettings, chatUiSettings));
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(uiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(chatUiSettings);
        }
    }

    [Fact]
    public async Task ToggleDialogueWindowOn_WhenDialogueInChatEnabled_AndConfirmed_DisablesInChatAndShowsWindow()
    {
        var previousSettings = IronworksSettings.Instance;
        using var _ = IronworksSettings.SuppressAutoSave();
        var settings = IronworksSettings.CreateDefault();
        settings.UiSettings!.DialogueWindowVisible = false;
        settings.ChatUiSettings!.ShowDialogueInChat = true;
        IronworksSettings.Instance = settings;

        using var dashboard = new DashboardViewModel(settings.UiSettings, settings.ChatUiSettings);
        using var settingsViewModel = new SettingsViewModel(null!);
        try
        {
            Assert.False(dashboard.IsDialogueWindowVisible);
            Assert.True(settingsViewModel.ShowDialogueInChat);

            var confirmCalls = 0;
            bool? lastVisibility = null;
            dashboard.IsDialogueWindowVisible = true;
            await dashboard.ApplyDialogueWindowVisibilityToggleAsync(
                settings.UiSettings,
                settings.ChatUiSettings,
                () =>
                {
                    confirmCalls++;
                    return Task.FromResult(true);
                },
                visible => lastVisibility = visible);

            Assert.Equal(1, confirmCalls);
            Assert.False(settings.ChatUiSettings.ShowDialogueInChat);
            Assert.False(settingsViewModel.ShowDialogueInChat);
            Assert.True(settings.UiSettings.DialogueWindowVisible);
            Assert.True(dashboard.IsDialogueWindowVisible);
            Assert.True(lastVisibility);
        }
        finally
        {
            IronworksSettings.Instance = previousSettings;
            WeakReferenceMessenger.Default.UnregisterAll(settings.UiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.ChatUiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.TranslatorSettings!);
        }
    }

    [Fact]
    public async Task ToggleDialogueWindowOn_WhenDialogueInChatEnabled_AndCancelled_RevertsToggleWithoutMutatingSettings()
    {
        var previousSettings = IronworksSettings.Instance;
        using var _ = IronworksSettings.SuppressAutoSave();
        var settings = IronworksSettings.CreateDefault();
        settings.UiSettings!.DialogueWindowVisible = true;
        settings.ChatUiSettings!.ShowDialogueInChat = true;
        IronworksSettings.Instance = settings;

        using var dashboard = new DashboardViewModel(settings.UiSettings, settings.ChatUiSettings);
        try
        {
            Assert.False(dashboard.IsDialogueWindowVisible);

            var confirmCalls = 0;
            bool? lastVisibility = null;
            dashboard.IsDialogueWindowVisible = true;
            await dashboard.ApplyDialogueWindowVisibilityToggleAsync(
                settings.UiSettings,
                settings.ChatUiSettings,
                () =>
                {
                    confirmCalls++;
                    return Task.FromResult(false);
                },
                visible => lastVisibility = visible);

            Assert.Equal(1, confirmCalls);
            Assert.True(settings.ChatUiSettings.ShowDialogueInChat);
            Assert.True(settings.UiSettings.DialogueWindowVisible);
            Assert.False(dashboard.IsDialogueWindowVisible);
            Assert.False(lastVisibility);
        }
        finally
        {
            IronworksSettings.Instance = previousSettings;
            WeakReferenceMessenger.Default.UnregisterAll(settings.UiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.ChatUiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.TranslatorSettings!);
        }
    }

    [Fact]
    public async Task ToggleDialogueWindow_WhenDialogueInChatDisabled_UpdatesPersistedSettingWithoutPrompt()
    {
        var previousSettings = IronworksSettings.Instance;
        using var _ = IronworksSettings.SuppressAutoSave();
        var settings = IronworksSettings.CreateDefault();
        settings.UiSettings!.DialogueWindowVisible = false;
        settings.ChatUiSettings!.ShowDialogueInChat = false;
        IronworksSettings.Instance = settings;

        using var dashboard = new DashboardViewModel(settings.UiSettings, settings.ChatUiSettings);
        try
        {
            var confirmCalls = 0;
            bool? lastVisibility = null;

            dashboard.IsDialogueWindowVisible = true;
            await dashboard.ApplyDialogueWindowVisibilityToggleAsync(
                settings.UiSettings,
                settings.ChatUiSettings,
                () =>
                {
                    confirmCalls++;
                    return Task.FromResult(false);
                },
                visible => lastVisibility = visible);

            Assert.Equal(0, confirmCalls);
            Assert.True(settings.UiSettings.DialogueWindowVisible);
            Assert.True(dashboard.IsDialogueWindowVisible);
            Assert.True(lastVisibility);

            dashboard.IsDialogueWindowVisible = false;
            await dashboard.ApplyDialogueWindowVisibilityToggleAsync(
                settings.UiSettings,
                settings.ChatUiSettings,
                () =>
                {
                    confirmCalls++;
                    return Task.FromResult(false);
                },
                visible => lastVisibility = visible);

            Assert.Equal(0, confirmCalls);
            Assert.False(settings.UiSettings.DialogueWindowVisible);
            Assert.False(dashboard.IsDialogueWindowVisible);
            Assert.False(lastVisibility);
        }
        finally
        {
            IronworksSettings.Instance = previousSettings;
            WeakReferenceMessenger.Default.UnregisterAll(settings.UiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.ChatUiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.TranslatorSettings!);
        }
    }

    [Fact]
    public void ShowDialogueInChatToggle_SyncsDashboardToggleWhilePreservingDialogueWindowPreference()
    {
        var previousSettings = IronworksSettings.Instance;
        using var _ = IronworksSettings.SuppressAutoSave();
        var settings = IronworksSettings.CreateDefault();
        settings.UiSettings!.DialogueWindowVisible = true;
        settings.ChatUiSettings!.ShowDialogueInChat = false;
        IronworksSettings.Instance = settings;

        using var dashboard = new DashboardViewModel(settings.UiSettings, settings.ChatUiSettings);
        using var settingsViewModel = new SettingsViewModel(null!);
        try
        {
            Assert.True(dashboard.IsDialogueWindowVisible);

            settingsViewModel.ShowDialogueInChat = true;
            Assert.True(settings.ChatUiSettings.ShowDialogueInChat);
            Assert.True(settings.UiSettings.DialogueWindowVisible);
            Assert.False(dashboard.IsDialogueWindowVisible);

            settingsViewModel.ShowDialogueInChat = false;
            Assert.False(settings.ChatUiSettings.ShowDialogueInChat);
            Assert.True(settings.UiSettings.DialogueWindowVisible);
            Assert.True(dashboard.IsDialogueWindowVisible);
        }
        finally
        {
            IronworksSettings.Instance = previousSettings;
            WeakReferenceMessenger.Default.UnregisterAll(settings.UiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.ChatUiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.TranslatorSettings!);
        }
    }

    [Fact]
    public void HandleDialogueWindowClosedByUser_PersistsHiddenStateAndUpdatesDashboard()
    {
        var previousSettings = IronworksSettings.Instance;
        using var _ = IronworksSettings.SuppressAutoSave();
        var settings = IronworksSettings.CreateDefault();
        settings.UiSettings!.DialogueWindowVisible = true;
        settings.ChatUiSettings!.ShowDialogueInChat = false;
        IronworksSettings.Instance = settings;

        using var dashboard = new DashboardViewModel(settings.UiSettings, settings.ChatUiSettings);
        try
        {
            Assert.True(dashboard.IsDialogueWindowVisible);

            dashboard.HandleDialogueWindowClosedByUser();

            Assert.False(settings.UiSettings.DialogueWindowVisible);
            Assert.False(dashboard.IsDialogueWindowVisible);
        }
        finally
        {
            IronworksSettings.Instance = previousSettings;
            WeakReferenceMessenger.Default.UnregisterAll(settings.UiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.ChatUiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(settings.TranslatorSettings!);
        }
    }
}
