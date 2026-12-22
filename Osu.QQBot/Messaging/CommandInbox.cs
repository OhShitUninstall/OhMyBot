using System.Threading.Channels;
using OhMyBot.QQBot;

namespace Osu.QQBot.Messaging;

internal sealed class CommandInbox(TimeProvider clock)
{
    private const int WorkerCount = 4;
    private const int CapacityPerWorker = 64;
    private const int MaxRemembered = 10_000;
    private static readonly TimeSpan DeduplicationWindow = TimeSpan.FromHours(1);
    private readonly Lock gate = new();
    private readonly Dictionary<MessageKey, DateTimeOffset> seen = [];
    private readonly Queue<MessageKey> accepted = [];
    private readonly Channel<IncomingCommand>[] partitions = Enumerable.Range(0, WorkerCount)
        .Select(_ => Channel.CreateBounded<IncomingCommand>(new BoundedChannelOptions(CapacityPerWorker) { SingleReader = true }))
        .ToArray();

    public IEnumerable<ChannelReader<IncomingCommand>> Readers => partitions.Select(channel => channel.Reader);

    // 同一会话串行处理。仅在成功入队后登记消息，队满时允许上游再次投递。
    public bool Accept(QQBotEvent envelope)
    {
        if (IncomingCommand.From(envelope) is not { } command) return true;
        var key = new MessageKey(command.Group is not null, command.Group ?? command.Sender, command.MessageId);
        var partition = (StringComparer.Ordinal.GetHashCode(key.Target) & int.MaxValue) % WorkerCount;
        lock (gate)
        {
            var now = clock.GetUtcNow();
            while (accepted.TryPeek(out var first) && seen[first] <= now)
            {
                seen.Remove(accepted.Dequeue());
            }

            if (seen.ContainsKey(key)) return true;
            if (!partitions[partition].Writer.TryWrite(command)) return false;
            if (accepted.Count >= MaxRemembered) seen.Remove(accepted.Dequeue());
            seen.Add(key, now + DeduplicationWindow);
            accepted.Enqueue(key);
            return true;
        }
    }

    private readonly record struct MessageKey(bool IsGroup, string Target, string Id);
}
