using IronworksTranslator.Services.FFXIV;
using Sharlayan.Models.ReadResults;

namespace IronworksTranslator.Tests.Services.FFXIV;

public class TalkObservationTrackerTests
{
    private readonly TalkObservationTracker _tracker = new();

    [Fact]
    public void ChangedText_IsEnqueued()
    {
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "First")));
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Second")));
    }

    [Fact]
    public void SameSpeakerAndText_IsDuplicate()
    {
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
        Assert.False(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
    }

    [Fact]
    public void SameTextWithDifferentSpeaker_IsEnqueued()
    {
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
        Assert.True(_tracker.ShouldEnqueue(Current("Tataru", "Welcome back.")));
    }

    [Fact]
    public void ClosedAndReopenedSamePair_IsEnqueuedAgain()
    {
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
        Assert.False(_tracker.ShouldEnqueue(Last("Alphinaud", "Welcome back.")));
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
    }

    [Fact]
    public void EmptyText_UpdatesBaselineWithoutEnqueue()
    {
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
        Assert.False(_tracker.ShouldEnqueue(Current("Alphinaud", string.Empty)));
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
    }

    [Fact]
    public void UnavailableSnapshot_DoesNotChangeBaseline()
    {
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
        Assert.False(_tracker.ShouldEnqueue(Unavailable()));
        Assert.False(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
    }

    [Fact]
    public void Reset_ClearsStandardAndBattleTalkBaselines()
    {
        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
        Assert.True(_tracker.ShouldEnqueue(new BattleTalkResult(true, true, "Voice", "Same", 1)));

        _tracker.Reset();

        Assert.True(_tracker.ShouldEnqueue(Current("Alphinaud", "Welcome back.")));
        Assert.True(_tracker.ShouldEnqueue(new BattleTalkResult(true, true, "Voice", "Same", 1)));
    }

    [Fact]
    public void BattleTalk_UsesSequenceAndIgnoresUnavailableHiddenOrEmptySnapshots()
    {
        Assert.False(_tracker.ShouldEnqueue(new BattleTalkResult(false, true, "Voice", "Fear.", 10)));
        Assert.False(_tracker.ShouldEnqueue(new BattleTalkResult(true, false, "Voice", "Fear.", 10)));
        Assert.False(_tracker.ShouldEnqueue(new BattleTalkResult(true, true, "Voice", string.Empty, 10)));

        Assert.True(_tracker.ShouldEnqueue(new BattleTalkResult(true, true, "Voice", "Fear.", 10)));
        Assert.False(_tracker.ShouldEnqueue(new BattleTalkResult(true, true, "Voice", "Fear.", 10)));
        Assert.True(_tracker.ShouldEnqueue(new BattleTalkResult(true, true, "Voice", "Fear.", 11)));
    }

    [Fact]
    public void DialogueSources_KeepIndependentBaselines()
    {
        Assert.True(_tracker.ShouldEnqueue(Current("Voice", "Same")));
        Assert.True(_tracker.ShouldEnqueue(new BattleTalkResult(true, true, "Voice", "Same", 1)));
    }

    private static TalkResult Current(string speaker, string text)
    {
        return new TalkResult(true, speaker, text, TalkSource.Current, true);
    }

    private static TalkResult Last(string speaker, string text)
    {
        return new TalkResult(true, speaker, text, TalkSource.Last, false);
    }

    private static TalkResult Unavailable()
    {
        return new TalkResult(false, string.Empty, string.Empty, TalkSource.None, false);
    }
}
