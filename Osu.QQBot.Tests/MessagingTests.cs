using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyBot.QQBot;
using Osu.QQBot.Commands;
using Osu.QQBot.Game;
using Osu.QQBot.Messaging;

namespace Osu.QQBot.Tests;

[TestClass]
public sealed class MessagingTests
{
    private const string AppId = "123";
    private const string FixtureSecret = "local-test-fixture";
    private const string C2C = "C2C_MESSAGE_CREATE";
    private const string GroupMention = "GROUP_AT_MESSAGE_CREATE";
    private const string Group = "GROUP_MESSAGE_CREATE";

    private static QQBotEvent Message(string type, string id = "source", string content = "/ping") =>
        QQBotEvent.Parse(JsonSerializer.Serialize(new
        {
            op = 0, t = type, d = new
            {
                id, content, author = new { user_openid = "sender", member_openid = "member", id = "other" }, group_openid = "room"
            }
        }));

    [TestMethod]
    public void SkipsUnsupportedMessagesAndMalformedEvents()
    {
        Assert.IsNull(IncomingCommand.From(Message("MESSAGE_CREATE")));
        Assert.IsNull(IncomingCommand.From(Message(Group, content: "hello /ping")));
        Assert.IsNull(IncomingCommand.From(QQBotEvent.Parse("""{"op":0,"t":"GROUP_MESSAGE_CREATE","d":{"id":"m","author":{"member_openid":"a"},"content":"/me"}}""")));
        Assert.IsNull(IncomingCommand.From(QQBotEvent.Parse("""{"op":0,"t":"GROUP_MESSAGE_CREATE","d":{"id":"m","group_openid":"g","author":{"user_openid":"a"},"content":"/me"}}""")));
        Assert.IsNull(IncomingCommand.From(Message(C2C, content: "hello")));
        Assert.IsNull(IncomingCommand.From(QQBotEvent.Parse("""{"op":0,"t":"C2C_MESSAGE_CREATE","d":{"author":true}}""")));
        Assert.IsNull(IncomingCommand.From(QQBotEvent.Parse("""{"op":0,"t":"C2C_MESSAGE_CREATE","d":{"id":"m","author":{"id":"1"},"content":"/me"}}""")));
        Assert.IsNull(IncomingCommand.From(QQBotEvent.Parse("""{"op":0,"t":"C2C_MESSAGE_CREATE","d":{"id":"m","author":{"bot":true,"user_openid":"a"},"content":"/me"}}""")));
        Assert.AreEqual("member", IncomingCommand.From(Message(Group))?.Sender);
    }

    [TestMethod]
    [DataRow(Group, GroupMention)]
    [DataRow(GroupMention, Group)]
    public void DuplicateGroupEventsShareOneReplyContext(string first, string second)
    {
        var inbox = new CommandInbox(TimeProvider.System);
        Assert.IsTrue(inbox.Accept(Message(first, content: "  /r  ")));
        Assert.IsTrue(inbox.Readers.Any(r => r.TryPeek(out _)));
        Assert.IsTrue(inbox.Accept(Message(second, content: "/r")));
        var reader = inbox.Readers.Single(r => r.TryPeek(out _));
        Assert.IsTrue(reader.TryRead(out var command));
        Assert.AreEqual(new IncomingCommand("source", "member", "room", "/r"), command);
        Assert.IsFalse(inbox.Readers.Any(r => r.TryPeek(out _)));
    }

    [TestMethod]
    [DataRow(Group, GroupMention)]
    [DataRow(GroupMention, Group)]
    public void GroupBindUsesMemberIdentityAndDeduplicatesBothDeliveryTypes(string first, string second)
    {
        const string content = "/bind 0123456789abcdef0123456789abcdef";
        var inbox = new CommandInbox(TimeProvider.System);
        Assert.IsTrue(inbox.Accept(Message(first, content: content)));
        Assert.IsTrue(inbox.Accept(Message(second, content: content)));
        var reader = inbox.Readers.Single(r => r.TryPeek(out _));
        Assert.IsTrue(reader.TryRead(out var command));
        Assert.AreEqual("member", command.Sender);
        Assert.AreEqual("room", command.Group);
        Assert.AreEqual(content, command.Text);
        Assert.IsFalse(inbox.Readers.Any(r => r.TryPeek(out _)));
    }

    [TestMethod]
    public void FullInboxDoesNotMarkRejectedEventsSeen()
    {
        var inbox = new CommandInbox(TimeProvider.System);
        var index = 0;
        while (index < 1000 && inbox.Accept(Message(C2C, index.ToString()))) index++;
        Assert.IsTrue(index is > 0 and < 1000);
        Assert.IsTrue(inbox.Accept(Message(C2C, "0")));
        var reader = inbox.Readers.Single(r => r.TryPeek(out _));
        Assert.IsTrue(reader.TryRead(out var first));
        Assert.AreEqual("0", first.MessageId);
        Assert.IsTrue(inbox.Accept(Message(C2C, index.ToString())));
        IncomingCommand? last = null;
        while (reader.TryRead(out var next)) last = next;
        Assert.AreEqual(index.ToString(), last?.MessageId);
    }

    [TestMethod]
    [DataRow(C2C)]
    [DataRow(Group)]
    public async Task WebhookAuthenticatesRawBodyBeforeEnqueuing(string type)
    {
        var inbox = new CommandInbox(TimeProvider.System);
        var receiver = new QQBotWebhookProcessor(AppId, FixtureSecret);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Message(type), QQBotJson.Options);
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = new QQBotSignature(FixtureSecret).Sign(time, bytes);
        async Task<int?> PostAsync(byte[] body, bool signed)
        {
            var request = new DefaultHttpContext().Request;
            request.Body = new MemoryStream(body);
            request.Headers["X-Bot-Appid"] = AppId;
            if (signed)
            {
                request.Headers["X-Signature-Timestamp"] = time;
                request.Headers["X-Signature-Ed25519"] = signature;
            }

            var result = await WebhookReceiver.ReceiveAsync(request, receiver, inbox, CancellationToken.None);
            return ((IStatusCodeHttpResult)result).StatusCode;
        }

        Assert.AreEqual(401, await PostAsync(bytes, false));
        Assert.AreEqual(401, await PostAsync([.. bytes, (byte)' '], true));
        Assert.IsFalse(inbox.Readers.Any(r => r.TryPeek(out _)));
        Assert.AreEqual(200, await PostAsync(bytes, true));
        Assert.AreEqual(200, await PostAsync(bytes, true));
        var queue = inbox.Readers.Single(r => r.TryRead(out _));
        Assert.IsFalse(queue.TryRead(out _));
    }

    [TestMethod]
    [DataRow(C2C, "/v2/users/sender/messages")]
    [DataRow(GroupMention, "/v2/groups/room/messages")]
    [DataRow(Group, "/v2/groups/room/messages")]
    public async Task PassiveRepliesUseOriginalMessageAndDoNotRetryAmbiguousFailures(string kind, string path)
    {
        using var transport = new ReplyTransport();
        using var http = new HttpClient(transport);
        using var qq = new QQBotClient(http, new QQBotClientOptions { AppId = AppId, AppSecret = FixtureSecret });
        var inbox = new CommandInbox(TimeProvider.System);
        var handler = new CommandHandler(new GameClient(http, AppId, ""), NullLogger<CommandHandler>.Instance);
        using var worker = new ReplyWorker(inbox, handler, qq, NullLogger<ReplyWorker>.Instance);
        Assert.IsTrue(inbox.Accept(Message(kind)));
        Assert.IsTrue(inbox.Accept(Message(kind)));
        Assert.IsTrue(inbox.Accept(Message(kind, "second")));
        await worker.StartAsync(CancellationToken.None);
        await transport.Second.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);
        Assert.HasCount(2, transport.Requests);
        Assert.AreEqual(path, transport.Requests[0].Path);
        var body = transport.Requests[0].Body;
        Assert.AreEqual("source", body.GetProperty("msg_id").GetString());
        Assert.IsFalse(body.TryGetProperty("content", out _));
        Assert.AreEqual(2, body.GetProperty("msg_type").GetInt32());
        Assert.IsFalse(body.TryGetProperty("keyboard", out _));
        Assert.Contains("## Pong!", body.GetProperty("markdown").GetProperty("content").GetString()!);
        Assert.AreEqual(1, body.GetProperty("msg_seq").GetInt32());
        Assert.AreEqual("second", transport.Requests[1].Body.GetProperty("msg_id").GetString());
    }

    [TestMethod]
    [DataRow(304004)]
    [DataRow(304011)]
    [DataRow(304014)]
    [DataRow(40034126)]
    public async Task BothCardsRejectedFallsBackToTextOnlyInAffectedScene(int code)
    {
        using var transport = new ReplyTransport(50056, code);
        using var http = new HttpClient(transport);
        using var qq = new QQBotClient(http, new QQBotClientOptions { AppId = AppId, AppSecret = FixtureSecret });
        var handler = new CommandHandler(new GameClient(http, AppId, ""), NullLogger<CommandHandler>.Instance);
        using var worker = new ReplyWorker(new CommandInbox(TimeProvider.System), handler, qq, NullLogger<ReplyWorker>.Instance);
        var card = new ReplyCard("Player_[name] · 最近成绩", "Song [Hard]", "S · 99.00%") { BeatmapIds = [123] };
        var source = IncomingCommand.From(Message(Group))!;
        await worker.SendCardAsync(source, card, CancellationToken.None);
        await worker.SendCardAsync(source with { MessageId = "second" }, card, CancellationToken.None);
        await worker.SendCardAsync(IncomingCommand.From(Message(C2C))!, card, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { 2, 3, 0, 0, 2 }, transport.Requests.Select(r => r.Body.GetProperty("msg_type").GetInt32()).ToArray());
        var body = transport.Requests[0].Body;
        var content = body.GetProperty("markdown").GetProperty("content").GetString();
        Assert.StartsWith(@"## Player\_[name]", content!);
        Assert.Contains("Song [Hard]", content!);
        var button = body.GetProperty("keyboard").GetProperty("content").GetProperty("rows")[0].GetProperty("buttons")[0];
        Assert.AreEqual("查看谱面", button.GetProperty("render_data").GetProperty("label").GetString());
        Assert.AreEqual(0, button.GetProperty("action").GetProperty("type").GetInt32());
        Assert.AreEqual("https://osu.ppy.sh/beatmaps/123", button.GetProperty("action").GetProperty("data").GetString());
        var ark = transport.Requests[1].Body.GetProperty("ark");
        Assert.AreEqual(23, ark.GetProperty("template_id").GetInt32());
        var link = ark.GetProperty("kv")[2].GetProperty("obj")[3].GetProperty("obj_kv");
        Assert.AreEqual("查看谱面", link[0].GetProperty("value").GetString());
        Assert.AreEqual("https://osu.ppy.sh/beatmaps/123", link[1].GetProperty("value").GetString());
        foreach (var request in transport.Requests.Take(3))
        {
            Assert.AreEqual("source", request.Body.GetProperty("msg_id").GetString());
            Assert.AreEqual(1, request.Body.GetProperty("msg_seq").GetInt32());
        }

        var fallback = transport.Requests[2].Body;
        Assert.AreEqual(card.ToString(), fallback.GetProperty("content").GetString());
        Assert.IsFalse(fallback.TryGetProperty("ark", out _));
        Assert.IsFalse(fallback.TryGetProperty("keyboard", out _));
    }

    [TestMethod]
    [DataRow(C2C, "/bind", 304037)]
    [DataRow(Group, "/绑定", 304003)]
    public async Task BindingHintLinksToSettingsAndKeepsBeatmapLinksAvailable(string kind, string text, int rejection)
    {
        using var transport = new ReplyTransport(rejection);
        using var http = new HttpClient(transport);
        using var qq = new QQBotClient(http, new QQBotClientOptions { AppId = AppId, AppSecret = FixtureSecret });
        var handler = new CommandHandler(new GameClient(http, AppId, ""), NullLogger<CommandHandler>.Instance);
        using var worker = new ReplyWorker(new CommandInbox(TimeProvider.System), handler, qq, NullLogger<ReplyWorker>.Instance);
        var source = IncomingCommand.From(Message(kind, content: text))!;
        var hint = await handler.ExecuteAsync(source, CancellationToken.None);
        Assert.IsNotNull(hint);
        await worker.SendCardAsync(source, hint, CancellationToken.None);
        var request = transport.Requests[0].Body;
        Assert.AreEqual("## 绑定本服账号\n\n从官网个人设置页面获取绑定码。\n\n私聊或群聊均可绑定。",
            request.GetProperty("markdown").GetProperty("content").GetString());
        var button = request.GetProperty("keyboard").GetProperty("content").GetProperty("rows").EnumerateArray().Single()
            .GetProperty("buttons").EnumerateArray().Single();
        Assert.AreEqual("前往获取", button.GetProperty("render_data").GetProperty("label").GetString());
        Assert.AreEqual(0, button.GetProperty("action").GetProperty("type").GetInt32());
        Assert.AreEqual("https://rhythmgame.pw/settings", button.GetProperty("action").GetProperty("data").GetString());
        var fallback = transport.Requests[1].Body.GetProperty("markdown").GetProperty("content").GetString()!;
        if (rejection == 304037) Assert.Contains("[前往获取](https://rhythmgame.pw/settings)", fallback);
        else
        {
            Assert.DoesNotContain("https:", fallback);
        }

        var score = new ReplyCard("最近成绩", "Song") { BeatmapIds = [123] };
        await worker.SendCardAsync(source with { MessageId = "second" }, score, CancellationToken.None);
        Assert.Contains("https://osu.ppy.sh/beatmaps/123", transport.Requests[2].Body.ToString());
    }

    [TestMethod]
    public async Task DeniedKeyboardAndUrlKeepMarkdownAndDoNotAffectOtherScenes()
    {
        using var transport = new ReplyTransport(304037, 304003);
        using var http = new HttpClient(transport);
        using var qq = new QQBotClient(http, new QQBotClientOptions { AppId = AppId, AppSecret = FixtureSecret });
        var handler = new CommandHandler(new GameClient(http, AppId, ""), NullLogger<CommandHandler>.Instance);
        using var worker = new ReplyWorker(new CommandInbox(TimeProvider.System), handler, qq, NullLogger<ReplyWorker>.Instance);
        var card = new ReplyCard("Example", "Song [Hard]") { BeatmapIds = [12, 0, 43] };
        await worker.SendCardAsync(IncomingCommand.From(Message(C2C))!, card, CancellationToken.None);
        await worker.SendCardAsync(IncomingCommand.From(Message(C2C, "second"))!, card, CancellationToken.None);
        await worker.SendCardAsync(IncomingCommand.From(Message(Group))!, card, CancellationToken.None);
        Assert.HasCount(5, transport.Requests);
        Assert.IsTrue(transport.Requests.All(r => r.Body.GetProperty("msg_type").GetInt32() == 2));
        var buttons = transport.Requests[0].Body.GetProperty("keyboard").GetProperty("content").GetProperty("rows")[0].GetProperty("buttons");
        Assert.AreEqual(2, buttons.GetArrayLength());
        Assert.AreEqual("查看谱面 3", buttons[1].GetProperty("render_data").GetProperty("label").GetString());
        Assert.Contains("[查看谱面 3](https://osu.ppy.sh/beatmaps/43)", transport.Requests[1].Body.GetProperty("markdown").GetProperty("content").GetString()!);
        Assert.IsFalse(transport.Requests[1].Body.TryGetProperty("keyboard", out _));
        Assert.DoesNotContain("https:", transport.Requests[2].Body.ToString());
        Assert.DoesNotContain("https:", transport.Requests[3].Body.ToString());
        Assert.IsTrue(transport.Requests[4].Body.TryGetProperty("keyboard", out _));
    }

    [TestMethod]
    public async Task RejectedMarkdownFallsBackToArkWithoutSendingText()
    {
        using var transport = new ReplyTransport(40034012);
        using var http = new HttpClient(transport);
        using var qq = new QQBotClient(http, new QQBotClientOptions { AppId = AppId, AppSecret = FixtureSecret });
        var handler = new CommandHandler(new GameClient(http, AppId, ""), NullLogger<CommandHandler>.Instance);
        using var worker = new ReplyWorker(new CommandInbox(TimeProvider.System), handler, qq, NullLogger<ReplyWorker>.Instance);
        var card = new ReplyCard("Pong!", "OK");
        await worker.SendCardAsync(IncomingCommand.From(Message(C2C))!, card, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { 2, 3 }, transport.Requests.Select(r => r.Body.GetProperty("msg_type").GetInt32()).ToArray());
    }

    [TestMethod]
    public async Task RateLimitDoesNotCauseAnotherMessage()
    {
        using var transport = new ReplyTransport(22009);
        using var http = new HttpClient(transport);
        using var qq = new QQBotClient(http, new QQBotClientOptions { AppId = AppId, AppSecret = FixtureSecret });
        var handler = new CommandHandler(new GameClient(http, AppId, ""), NullLogger<CommandHandler>.Instance);
        using var worker = new ReplyWorker(new CommandInbox(TimeProvider.System), handler, qq, NullLogger<ReplyWorker>.Instance);
        await Assert.ThrowsExactlyAsync<QQBotApiException>(() =>
            worker.SendCardAsync(IncomingCommand.From(Message(Group))!, new ReplyCard("Example", "Test"), CancellationToken.None));
        Assert.HasCount(1, transport.Requests);
    }

    private sealed class ReplyTransport(params int[] rejections) : HttpMessageHandler
    {
        public List<(string Path, JsonElement Body)> Requests { get; } = [];
        public TaskCompletionSource Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/app/getAppAccessToken")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"access_token":"example","expires_in":7200}""", Encoding.UTF8, "application/json")
                };
            }

            var body = await request.Content!.ReadAsStringAsync(token);
            Requests.Add((path, JsonSerializer.Deserialize<JsonElement>(body)));
            if (Requests.Count <= rejections.Length)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { code = rejections[Requests.Count - 1] }))
                };
            }

            if (Requests.Count == 1) throw new HttpRequestException("Unknown delivery outcome");
            Second.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":"sent"}""") };
        }
    }
}
