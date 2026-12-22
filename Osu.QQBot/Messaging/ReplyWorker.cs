using System.Net;
using System.Threading.Channels;
using OhMyBot.QQBot;
using Osu.QQBot.Commands;

namespace Osu.QQBot.Messaging;

internal sealed class ReplyWorker(CommandInbox inbox, CommandHandler handler, QQBotClient client, ILogger<ReplyWorker> logger) : BackgroundService
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PermissionRecheck = TimeSpan.FromMinutes(10);
    private readonly SceneState groupState = new("group");
    private readonly SceneState privateState = new("C2C");

    private sealed class SceneState(string name)
    {
        public string Name { get; } = name;
        public long MarkdownUntil;
        public long ArkUntil;
        public long ButtonsUntil;
        public int FirstReply;
        private long settingsLinksUntil;
        private long beatmapLinksUntil;

        // QQ 分域名审核链接，官网链接被拒时仍应允许跳转到谱面。
        public bool AllowsLinks(ReplyCard card, long now) =>
            card.HasLinks && now >= (card.LinkToSettings ? Volatile.Read(ref settingsLinksUntil) : Volatile.Read(ref beatmapLinksUntil));

        public void SuspendLinks(ReplyCard card, long until)
        {
            if (card.LinkToSettings) Volatile.Write(ref settingsLinksUntil, until);
            else
            {
                Volatile.Write(ref beatmapLinksUntil, until);
            }
        }
    }

    private enum Rejection : long
    {
        InvalidMarkdown = 50055,
        MarkdownDenied = 50056,
        UrlDenied = 304003,
        ArkDenied = 304004,
        TemplateMissing = 304011,
        TemplateDenied = 304014,
        MarkdownTemplateDenied = 304036,
        KeyboardDenied = 304037,
        KeyboardMissing = 304038,
        KeyboardInvalid = 304039,
        ButtonInvalid = 304040,
        MarkdownRejected = 40034012,
        UrlRejected = 40034028,
        CardRejected = 40034126
    }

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
            catch (Exception error)
            {
                // 超时、限流和结果不明的请求不另发，日志不包含聊天内容。
                logger.LogWarning("QQ {Scene} command failed ({ErrorType}).", command.Group is null ? "C2C" : "group", error.GetType().Name);
            }
        }
    }

    internal async Task SendCardAsync(IncomingCommand command, ReplyCard card, CancellationToken token)
    {
        var state = command.Group is null ? privateState : groupState;
        var now = Environment.TickCount64;
        var until = now + (long)PermissionRecheck.TotalMilliseconds;
        var links = state.AllowsLinks(card, now);
        if (now >= Volatile.Read(ref state.MarkdownUntil))
        {
            var buttons = links && now >= Volatile.Read(ref state.ButtonsUntil);
            var markdown = NativeCard.Markdown(card, command.MessageId, buttons, links);
            var reason = await TrySendAsync(command, markdown, state, token);
            if (reason is null) return;
            if (buttons && reason is Rejection.KeyboardDenied or Rejection.KeyboardMissing or Rejection.KeyboardInvalid or Rejection.ButtonInvalid)
            {
                Volatile.Write(ref state.ButtonsUntil, until);
                reason = await TrySendAsync(command, NativeCard.Markdown(card, command.MessageId, false, links), state, token);
                if (reason is null) return;
            }

            if (links && reason is Rejection.UrlDenied or Rejection.UrlRejected)
            {
                state.SuspendLinks(card, until);
                links = false;
                reason = await TrySendAsync(command, NativeCard.Markdown(card, command.MessageId, false, false), state, token);
                if (reason is null) return;
            }

            if (reason is not Rejection.InvalidMarkdown) Volatile.Write(ref state.MarkdownUntil, until);
        }

        if (now >= Volatile.Read(ref state.ArkUntil))
        {
            var reason = await TrySendAsync(command, NativeCard.Ark(card, command.MessageId, links), state, token);
            if (reason is null) return;
            if (links && reason is Rejection.UrlDenied or Rejection.UrlRejected)
            {
                state.SuspendLinks(card, until);
                reason = await TrySendAsync(command, NativeCard.Ark(card, command.MessageId, false), state, token);
                if (reason is null) return;
            }

            Volatile.Write(ref state.ArkUntil, until);
        }

        await TrySendAsync(command, NativeCard.Text(card, command.MessageId), state, token);
    }

    // 只把已确认的格式拒绝返回给上层。改变格式时复用同一被动回复，不重复执行业务命令。
    private async Task<Rejection?> TrySendAsync(IncomingCommand command, QQBotMessageRequest reply, SceneState state, CancellationToken token)
    {
        var format = reply.Markdown is not null ? "Markdown" : reply.Ark is not null ? "Ark" : "text";
        try
        {
            if (command.Group is { } group)
            {
                await client.SendGroupMessageAsync(group, reply, token);
            }
            else
            {
                await client.SendC2CMessageAsync(command.Sender, reply, token);
            }
        }
        catch (QQBotApiException error)
        {
            logger.LogWarning("QQ {Scene} {Format} rejected (HTTP {Status}, code {Code}).",
                state.Name, format, (int?)error.StatusCode, error.ErrorCode);
            if (error.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.OK) ||
                error.ErrorCode is not { } code || (reply.Markdown is null && reply.Ark is null))
            {
                throw;
            }

            var reason = (Rejection)code;
            if (reason is Rejection.CardRejected or Rejection.TemplateDenied or Rejection.TemplateMissing) return reason;
            if (reason is Rejection.UrlDenied or Rejection.UrlRejected && reply.Content is null) return reason;
            if (reply.Ark is not null && reason == Rejection.ArkDenied) return reason;
            if (reply.Markdown is not null && reason is Rejection.MarkdownDenied or Rejection.MarkdownRejected or
                Rejection.InvalidMarkdown or Rejection.MarkdownTemplateDenied) return reason;
            if (reply.Keyboard is not null && reason is Rejection.KeyboardDenied or Rejection.KeyboardMissing or
                Rejection.KeyboardInvalid or Rejection.ButtonInvalid) return reason;
            throw;
        }

        if (Interlocked.Exchange(ref state.FirstReply, 1) == 0)
        {
            logger.LogInformation("QQ accepted first {Scene} reply ({Format}).", state.Name, format);
        }

        return null;
    }
}
