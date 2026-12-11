using CatClawMusic.Core.AI;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class ChatSessionRegenerateTests
{
    private sealed class Harness
    {
        public List<string> Persisted { get; } = new();
        public int Deleted { get; private set; }
        public int Sends { get; private set; }
        public ChatSession Session { get; }

        public Harness()
        {
            Session = new ChatSession(
                agentSend: (text, onPartial, ct) =>
                {
                    Sends++;
                    return Task.FromResult(new ChatMessage("assistant", "回复" + Sends));
                },
                isConfigured: () => true,
                persist: (role, content, ct) =>
                {
                    Persisted.Add(role + ":" + content);
                    return Task.CompletedTask;
                },
                deleteNewest: (count, ct) =>
                {
                    Deleted += count;
                    return Task.CompletedTask;
                });
        }
    }

    [Fact]
    public async Task RetryLast_ReplacesRoundAndDeletesPersistedRows()
    {
        var harness = new Harness();
        await harness.Session.OpenAsync();
        await harness.Session.SendAsync("你好");

        int before = harness.Session.Messages.Count;
        await harness.Session.RetryLastAsync();

        Assert.Equal(before, harness.Session.Messages.Count);
        Assert.Equal(2, harness.Deleted);
        Assert.Single(harness.Session.Messages, message => message.Role == "user");
        Assert.Equal("你好", harness.Session.Messages.First(message => message.Role == "user").Content);
        Assert.Contains(harness.Session.Messages, message => message.Content == "回复2");
        Assert.DoesNotContain(harness.Session.Messages, message => message.Content == "回复1");
    }

    [Fact]
    public async Task RetryLast_NoUserMessage_DoesNothing()
    {
        var harness = new Harness();
        await harness.Session.OpenAsync();

        await harness.Session.RetryLastAsync();

        Assert.Equal(0, harness.Deleted);
        Assert.Equal(0, harness.Sends);
        Assert.Single(harness.Session.Messages);
    }
}
