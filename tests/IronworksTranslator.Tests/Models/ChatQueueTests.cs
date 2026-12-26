using IronworksTranslator.Models;
using IronworksTranslator.Models.Enums;

namespace IronworksTranslator.Tests.Models;

public class ChatQueueTests
{
    public ChatQueueTests()
    {
        while (ChatQueue.TryDequeueDialogue(out _))
        {
        }
    }

    [Fact]
    public void EnqueueDialogue_PreservesFifoOrderAcrossSpeakersAndReportsEmptyWhenDrained()
    {
        Assert.False(ChatQueue.TryDequeueDialogue(out _));

        ChatQueue.EnqueueDialogue(new DialogueEntry(DialogueKind.StandardTalk, "Alphinaud", "Same"));
        ChatQueue.EnqueueDialogue(new DialogueEntry(DialogueKind.BattleTalk, "Tataru", "Same"));

        Assert.True(ChatQueue.TryDequeueDialogue(out var first));
        Assert.True(ChatQueue.TryDequeueDialogue(out var second));
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal("Alphinaud", first.Speaker);
        Assert.Equal("Same", first.Text);
        Assert.Equal(DialogueKind.StandardTalk, first.Kind);
        Assert.Equal("Tataru", second.Speaker);
        Assert.Equal("Same", second.Text);
        Assert.Equal(DialogueKind.BattleTalk, second.Kind);
        Assert.False(ChatQueue.TryDequeueDialogue(out _));
    }

    [Fact]
    public void EnqueueDialogue_NormalizesNullSpeaker()
    {
        ChatQueue.EnqueueDialogue(new DialogueEntry(DialogueKind.BattleTalk, null, "Narration"));

        Assert.True(ChatQueue.TryDequeueDialogue(out var queued));
        Assert.NotNull(queued);
        Assert.Equal(string.Empty, queued.Speaker);
        Assert.Equal("Narration", queued.Text);
    }

    [Fact]
    public void EnqueueDialogue_TrimsOldEntriesWhenQueueIsFull()
    {
        for (var i = 0; i < 105; i++)
        {
            ChatQueue.EnqueueDialogue(
                new DialogueEntry(DialogueKind.StandardTalk, $"Speaker {i}", $"Message {i}"));
        }

        var dequeued = new List<DialogueEntry>();
        while (ChatQueue.TryDequeueDialogue(out var entry))
        {
            Assert.NotNull(entry);
            dequeued.Add(entry);
        }

        Assert.Equal(100, dequeued.Count);
        Assert.Equal("Speaker 5", dequeued[0].Speaker);
        Assert.Equal("Message 5", dequeued[0].Text);
        Assert.Equal("Speaker 104", dequeued[^1].Speaker);
        Assert.Equal("Message 104", dequeued[^1].Text);
        Assert.False(ChatQueue.TryDequeueDialogue(out _));
    }
}
