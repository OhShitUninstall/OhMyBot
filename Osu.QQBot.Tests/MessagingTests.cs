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
    public async Task UnmentionedGroupCommandsCannotBindAnAccount()
    {
        var command = IncomingCommand.From(Message(Group, content: "/bind 0123456789abcdef0123456789abcdef"));
        Assert.IsNotNull(command);
        using var http = new HttpClient();
        var handler = new CommandHandler(new GameClient(http, AppId, ""), NullLogger<CommandHandler>.Instance);
        var reply = (await handler.ExecuteAsync(command, CancellationToken.None))?.ToString();
        Assert.Contains("私聊", reply!);
        Assert.DoesNotContain("0123456789abcdef", reply!);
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
        Assert.AreEqual(3, body.GetProperty("msg_type").GetInt32());
        var ark = body.GetProperty("ark");
        Assert.AreEqual(23, ark.GetProperty("template_id").GetInt32());
        var fields = ark.GetProperty("kv").EnumerateArray().ToDictionary(field => field.GetProperty("key").GetString()!);
        Assert.AreEqual("Pong!", fields["#PROMPT#"].GetProperty("value").GetString());
        var rows = fields["#LIST#"].GetProperty("obj");
        Assert.AreEqual("Pong!", rows[0].GetProperty("obj_kv")[0].GetProperty("value").GetString());
        Assert.Contains("机器人在线", rows[1].GetProperty("obj_kv")[0].GetProperty("value").GetString()!);
        Assert.AreEqual(1, body.GetProperty("msg_seq").GetInt32());
        Assert.AreEqual("second", transport.Requests[1].Body.GetProperty("msg_id").GetString());
    }

    [TestMethod]
    [DataRow(304004)]
    [DataRow(304011)]
    [DataRow(304014)]
    public async Task RejectedArkUsesNativeMarkdownOnlyForAffectedScene(int code)
    {
        using var transport = new ReplyTransport(code);
        using var http = new HttpClient(transport);
        using var qq = new QQBotClient(http, new QQBotClientOptions { AppId = AppId, AppSecret = FixtureSecret });
        var handler = new CommandHandler(new GameClient(http, AppId, ""), NullLogger<CommandHandler>.Instance);
        using var worker = new ReplyWorker(new CommandInbox(TimeProvider.System), handler, qq, NullLogger<ReplyWorker>.Instance);
        var card = new ReplyCard("Player_[name] · 最近成绩", "Song [Hard]", "S · 99.00%");
        var source = IncomingCommand.From(Message(Group))!;
        await worker.SendCardAsync(source, card, CancellationToken.None);
        await worker.SendCardAsync(source with { MessageId = "second" }, card, CancellationToken.None);
        await worker.SendCardAsync(IncomingCommand.From(Message(C2C))!, card, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { 3, 2, 2, 3 }, transport.Requests.Select(r => r.Body.GetProperty("msg_type").GetInt32()).ToArray());
        var response = transport.Requests[1].Body;
        Assert.AreEqual("source", response.GetProperty("msg_id").GetString());
        Assert.AreEqual(1, response.GetProperty("msg_seq").GetInt32());
        Assert.IsFalse(response.TryGetProperty("content", out _));
        Assert.IsFalse(response.TryGetProperty("ark", out _));
        var content = response.GetProperty("markdown").GetProperty("content").GetString();
        Assert.StartsWith(@"## Player\_\[name\]", content!);
        Assert.Contains(@"Song \[Hard\]", content!);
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

    private sealed class ReplyTransport(int? rejection = null) : HttpMessageHandler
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
            if (Requests.Count == 1 && rejection is not null)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { code = rejection }))
                };
            }

            if (Requests.Count == 1) throw new HttpRequestException("Unknown delivery outcome");
            Second.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":"sent"}""") };
        }
    }
}
