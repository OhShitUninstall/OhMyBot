using System.Threading.Channels;
using OhMyBot.QQBot;
using Osu.QQBot.Commands;

namespace Osu.QQBot.Messaging;

internal sealed class ReplyWorker(CommandInbox inbox, CommandHandler handler, QQBotClient client, ILogger<ReplyWorker> logger) : BackgroundService
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(12);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(inbox.Readers.Select(reader => ReadAsync(reader, stoppingToken)));

    private async Task ReadAsync(ChannelReader<IncomingCommand> reader, CancellationToken token)
    {
        await foreach (var command in reader.ReadAllAsync(token))
        {
            try
            {
                var text = await handler.ExecuteAsync(command, token);
                if (text is null) continue;
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                budget.CancelAfter(SendTimeout);
                var reply = new QQBotMessageRequest { Content = text, MessageId = command.MessageId, MessageSequence = 1 };
                if (command.Group is { } group)
                {
                    await client.SendGroupMessageAsync(group, reply, budget.Token);
                }
                else
                {
                    await client.SendC2CMessageAsync(command.Sender, reply, budget.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                // 发送超时不代表未投递。只记录异常类型，避免重发和泄露聊天内容。
                logger.LogWarning("QQ command failed ({ErrorType}).", error.GetType().Name);
            }
        }
    }
}
