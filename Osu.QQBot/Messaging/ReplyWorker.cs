using System.Threading.Channels;
using OhMyBot.QQBot;
using Osu.QQBot.Commands;

namespace Osu.QQBot.Messaging;

internal sealed class ReplyWorker(CommandInbox inbox, CommandHandler handler, QQBotClient client, ILogger<ReplyWorker> logger) : BackgroundService
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PermissionRecheck = TimeSpan.FromMinutes(10);
    private const long ArkNotAllowed = 304004;
    private const long TemplateNotFound = 304011;
    private const long TemplateNotAllowed = 304014;
    private long groupMarkdownUntil;
    private long privateMarkdownUntil;
    private int firstPrivateReply;
    private int firstGroupReply;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(inbox.Readers.Select(reader => ReadAsync(reader, stoppingToken)));

    private async Task ReadAsync(ChannelReader<IncomingCommand> reader, CancellationToken token)
    {
        await foreach (var command in reader.ReadAllAsync(token))
        {
            try
            {
                var card = await handler.ExecuteAsync(command, token);
                if (card is null) continue;
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                budget.CancelAfter(SendTimeout);
                await SendCardAsync(command, card, budget.Token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (QQBotApiException error)
            {
                logger.LogWarning("QQ card send rejected (HTTP {Status}, code {Code}).", (int?)error.StatusCode, error.ErrorCode);
            }
            catch (Exception error)
            {
                // 发送超时不代表未投递。只记录异常类型，避免重发和泄露聊天内容。
                logger.LogWarning("QQ command failed ({ErrorType}).", error.GetType().Name);
            }
        }
    }

    internal async Task SendCardAsync(IncomingCommand command, ReplyCard card, CancellationToken token)
    {
        var group = command.Group is not null;
        var markdownUntil = group ? Volatile.Read(ref groupMarkdownUntil) : Volatile.Read(ref privateMarkdownUntil);
        if (Environment.TickCount64 >= markdownUntil)
        {
            try
            {
                await SendAsync(command, NativeCard.Ark(card, command.MessageId), token);
                return;
            }
            catch (QQBotApiException error) when (error.ErrorCode is ArkNotAllowed or TemplateNotFound or TemplateNotAllowed)
            {
                // 只在 QQ 明确拒绝模板时切换。单聊、群聊的权限互不影响。
                var until = Environment.TickCount64 + (long)PermissionRecheck.TotalMilliseconds;
                if (group) Volatile.Write(ref groupMarkdownUntil, until);
                else Volatile.Write(ref privateMarkdownUntil, until);
                logger.LogWarning("QQ Ark unavailable (code {Code}). Switching to Markdown for {Scene}.", error.ErrorCode, group ? "group" : "C2C");
            }
        }

        await SendAsync(command, NativeCard.Markdown(card, command.MessageId), token);
    }

    private async Task SendAsync(IncomingCommand command, QQBotMessageRequest reply, CancellationToken token)
    {
        if (command.Group is { } group)
        {
            await client.SendGroupMessageAsync(group, reply, token);
            if (Interlocked.Exchange(ref firstGroupReply, 1) != 0) return;
        }
        else
        {
            await client.SendC2CMessageAsync(command.Sender, reply, token);
            if (Interlocked.Exchange(ref firstPrivateReply, 1) != 0) return;
        }

        logger.LogInformation("QQ accepted first {Scene} card ({Format}).", command.Group is null ? "C2C" : "group", reply.Ark is null ? "Markdown" : "Ark");
    }
}
