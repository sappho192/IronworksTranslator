using IronworksTranslator.Utils.UI;
using System.Windows;

namespace IronworksTranslator.Tests.Utils;

public class GameWindowFollowTests
{
    [Theory]
    [InlineData(true, true, false, 10, 10, 20, nameof(GameWindowFollowAction.Restore))]
    [InlineData(true, true, false, 20, 10, 20, nameof(GameWindowFollowAction.Restore))]
    [InlineData(true, true, false, 30, 10, 20, nameof(GameWindowFollowAction.Minimize))]
    [InlineData(true, true, false, 0, 10, 20, nameof(GameWindowFollowAction.Keep))]
    [InlineData(true, true, true, 10, 10, 20, nameof(GameWindowFollowAction.Minimize))]
    [InlineData(true, true, true, 0, 10, 20, nameof(GameWindowFollowAction.Minimize))]
    [InlineData(true, true, true, 30, 10, 20, nameof(GameWindowFollowAction.Minimize))]
    [InlineData(true, true, true, 20, 10, 20, nameof(GameWindowFollowAction.Restore))]
    [InlineData(false, true, false, 30, 10, 20, nameof(GameWindowFollowAction.Restore))]
    [InlineData(true, false, false, 30, 10, 20, nameof(GameWindowFollowAction.Restore))]
    [InlineData(true, true, false, 30, 0, 20, nameof(GameWindowFollowAction.Restore))]
    public void Decide_ChoosesExpectedWindowAction(
        bool enabled,
        bool gameAvailable,
        bool minimized,
        int foreground,
        int gameProcessId,
        int appProcessId,
        string expectedAction)
    {
        var expected = Enum.Parse<GameWindowFollowAction>(expectedAction);
        Assert.Equal(
            expected,
            GameWindowFollowPolicy.Decide(enabled, gameAvailable, minimized, foreground, gameProcessId, appProcessId));
    }

    [Theory]
    [InlineData(WindowState.Normal)]
    [InlineData(WindowState.Maximized)]
    public void AutomaticMinimize_RestoresPreviousStateExactlyOnce(WindowState original)
    {
        var state = new AutomaticWindowState();
        Assert.Equal(WindowState.Minimized, state.Update(true, original, true));
        Assert.Null(state.Update(true, WindowState.Minimized, true));
        Assert.Equal(original, state.Update(true, WindowState.Minimized, false));
        Assert.Null(state.Update(true, original, false));
    }

    [Fact]
    public void ManualMinimize_IsNeverRestored()
    {
        var state = new AutomaticWindowState();
        Assert.Null(state.Update(true, WindowState.Minimized, true));
        Assert.Null(state.Update(true, WindowState.Minimized, false));
    }

    [Fact]
    public void HiddenWindow_IsNotMinimizedAndClearsAutomaticState()
    {
        var state = new AutomaticWindowState();
        Assert.Null(state.Update(false, WindowState.Normal, true));
        Assert.Equal(WindowState.Minimized, state.Update(true, WindowState.Normal, true));
        Assert.Equal(WindowState.Normal, state.Update(false, WindowState.Minimized, true));
        Assert.Null(state.Update(false, WindowState.Normal, false));
    }

    [Fact]
    public void ManualRestore_DiscardsThePreviousAutomaticState()
    {
        var state = new AutomaticWindowState();
        state.Update(true, WindowState.Maximized, true);
        Assert.Null(state.Update(true, WindowState.Normal, false));
        Assert.Null(state.Update(true, WindowState.Minimized, false));
    }

    [Fact]
    public void AltTabStyles_PreserveTransparencyTopmostAndOtherUnrelatedFlags()
    {
        const int unrelated = 0x00080000 | 0x00000008 | 0x08000000;
        var excluded = NativeWindowMethods.GetAltTabStyle(unrelated | NativeWindowMethods.WsExAppWindow, true);
        Assert.Equal(unrelated | NativeWindowMethods.WsExToolWindow, excluded);
        Assert.Equal(unrelated | NativeWindowMethods.WsExAppWindow,
            NativeWindowMethods.GetAltTabStyle(excluded, false));
    }
}
