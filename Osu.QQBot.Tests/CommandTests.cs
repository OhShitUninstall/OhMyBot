using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Osu.QQBot.Commands;
using Osu.QQBot.Game;
using Osu.QQBot.Messaging;

namespace Osu.QQBot.Tests;

[TestClass]
public sealed class CommandTests
{
    private const string Code = "0123456789abcdef0123456789abcdef";
    private const string Token = "fixture-service-token";
    private const string Profile = """
        {"user":{"id":42,"nickname":"Example","countryCode":"CN","isBanned":false,
            "statistics":{"globalRank":7,"countryRank":null,"totalPp":3000.2,"accuracy":99.5,"playTimeSeconds":3670,"totalScore":"9999999999"}},
         "bestScores":{"items":[{"beatmapId":9,"artist":"A","title":"B","difficulty":"C","rank":"A","score":600000,"accuracy":93.2,
            "maxCombo":85,"pp":199.1,"mods":[{"acronym":"HD"},{"acronym":"HR"}],"playedAtUtc":"2026-01-01T18:00:00Z"}]}}
        """;

    private sealed class Api(Func<HttpRequestMessage, string?, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return reply(request, request.Content is null ? null : await request.Content.ReadAsStringAsync(token));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private static async Task<string?> RunAsync(string command, Api api, bool group = false)
    {
        using var http = new HttpClient(api, false) { BaseAddress = new Uri("https://example.invalid") };
        var handler = new CommandHandler(new GameClient(http, "123", Token), NullLogger<CommandHandler>.Instance);
        return (await handler.ExecuteAsync(new IncomingCommand("msg", "sender", group ? "group" : null, command), CancellationToken.None))?.ToString();
    }

    [TestMethod]
    [DataRow("/info 42", "全球 #7", "99.50%")]
    [DataRow("/资料 42", "地区 —", "9,999,999,999")]
    [DataRow("!BP 42", "A - B [C]", "+HDHR")]
    [DataRow(".最佳 42", "199.10 pp", "93.20%")]
    public async Task PublicProfilesShareTheServerOrderAndNeverSendBotSecrets(string command, string first, string second)
    {
        using var api = new Api((request, body) =>
        {
            Assert.AreEqual("/api/v3/users/42/profile", request.RequestUri!.PathAndQuery);
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.IsFalse(request.Headers.Contains("X-QQ-Bot-Token"));
            Assert.IsNull(body);
            return Json(Profile);
        });
        var text = await RunAsync(command, api);
        Assert.Contains("Example", text!);
        Assert.DoesNotContain("UID", text!);
        Assert.DoesNotContain("42", text!);
        Assert.Contains(first, text!);
        Assert.Contains(second, text!);
        Assert.AreEqual(1, api.Calls);
    }

    [TestMethod]
    public async Task MostPlayedFallsBackToBeatmapIdAndPreservesLargeCounts()
    {
        using var api = new Api((request, _) =>
        {
            Assert.AreEqual("/api/v3/users/42/most-played", request.RequestUri!.PathAndQuery);
            return Json("""{"nickname":"Example","total":1,"items":[{"beatmapId":19,"playCount":3000000000}]}""");
        });
        var text = await RunAsync("/常玩 42", api);
        Assert.Contains("BID 19 · 3000000000 次", text!);
        Assert.Contains("Example", text!);
        Assert.DoesNotContain("42", text!);
        Assert.AreEqual(1, api.Calls);
    }

    [TestMethod]
    [DataRow("/me 2")]
    [DataRow("/r 111")]
    [DataRow("/pr me")]
    [DataRow("/bp -1")]
    [DataRow("/most 0")]
    [DataRow("/info 3/../4")]
    [DataRow("/bind " + Code + " extra")]
    [DataRow("/绑定 invalid")]
    [DataRow("/bind")]
    public async Task RejectsTargetOverridesAndInvalidGroupCodesBeforeApiCall(string input)
    {
        using var api = new Api((_, _) => throw new AssertFailedException());
        var text = await RunAsync(input, api, true);
        Assert.IsFalse(string.IsNullOrEmpty(text));
        Assert.DoesNotContain(Code, text!);
        Assert.AreEqual(0, api.Calls);
    }

    [TestMethod]
    [DataRow("approved", "刷新申请状态")]
    [DataRow("waiting", "人工审核")]
    [DataRow("registered", "已注册")]
    public async Task PrivateBindUsesOnlyTheSenderAndOneTimeCode(string status, string expected)
    {
        using var api = new Api((request, body) =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("/api/v3/auth/qq/bind", request.RequestUri!.PathAndQuery);
            Assert.AreEqual(Token, request.Headers.GetValues("X-QQ-Bot-Token").Single());
            using var json = JsonDocument.Parse(body!);
            var value = json.RootElement;
            Assert.AreEqual("123", value.GetProperty("appId").GetString());
            Assert.AreEqual("sender", value.GetProperty("openId").GetString());
            Assert.AreEqual(Code, value.GetProperty("code").GetString());
            return Json(JsonSerializer.Serialize(new { userId = 42, nickname = "绑定玩家", status }));
        });
        var text = await RunAsync("/bind " + Code, api);
        Assert.Contains("绑定玩家", text!);
        Assert.DoesNotContain("42", text!);
        Assert.Contains(expected, text!);
        Assert.DoesNotContain(Code, text!);
    }

    [TestMethod]
    [DataRow("/bind", "approved")]
    [DataRow("/绑定", "waiting")]
    [DataRow("/bind", "registered")]
    public async Task GroupBindingUsesTheSenderAndKeepsAccountDetailsPrivate(string command, string status)
    {
        using var api = new Api((request, body) =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("/api/v3/auth/qq/bind", request.RequestUri!.PathAndQuery);
            Assert.AreEqual(Token, request.Headers.GetValues("X-QQ-Bot-Token").Single());
            using var json = JsonDocument.Parse(body!);
            var value = json.RootElement;
            Assert.AreEqual("123", value.GetProperty("appId").GetString());
            Assert.AreEqual("sender", value.GetProperty("openId").GetString());
            Assert.AreEqual(Code, value.GetProperty("code").GetString());
            Assert.AreEqual(3, value.EnumerateObject().Count());
            return Json(JsonSerializer.Serialize(new { userId = 42, nickname = "PrivateName", status }));
        });
        var reply = await RunAsync(command + " " + Code, api, true);
        Assert.AreEqual(1, api.Calls);
        Assert.AreEqual("绑定成功\n请回官网查看账号状态，或私聊发送 /me。", reply);
    }

    [TestMethod]
    [DataRow(400, "invalid_qq_code")]
    [DataRow(409, "qq_already_bound")]
    public async Task GroupBindingNeverEchoesTheCodeOrServerErrorDetails(int status, string reason)
    {
        using var api = new Api((_, _) => Json(JsonSerializer.Serialize(new { code = reason, message = Code }), (HttpStatusCode)status));
        var reply = await RunAsync("/bind " + Code, api, true);
        Assert.AreEqual(1, api.Calls);
        Assert.DoesNotContain(Code, reply!);
        Assert.Contains("重新生成", reply!);
    }

    [TestMethod]
    public async Task MyProfileResolvesTheBindingBeforeGettingPublicInformation()
    {
        using var api = new Api((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/me", StringComparison.Ordinal))
            {
                Assert.AreEqual("""{"appId":"123","openId":"sender"}""", body);
                return Json("""{"userId":42,"status":"registered"}""");
            }

            Assert.IsFalse(request.Headers.Contains("X-QQ-Bot-Token"));
            Assert.AreEqual("/api/v3/users/42/profile", request.RequestUri.AbsolutePath);
            return Json(Profile);
        });
        Assert.Contains("Example", (await RunAsync("/me", api))!);
        Assert.AreEqual(2, api.Calls);
    }

    [TestMethod]
    [DataRow("/r", false)]
    [DataRow("/pr", true)]
    public async Task RecentScoresAreFilteredByTheServerAndBoundToSender(string command, bool passedOnly)
    {
        using var api = new Api((request, body) =>
        {
            Assert.AreEqual("/api/v3/auth/qq/recent", request.RequestUri!.PathAndQuery);
            Assert.AreEqual(Token, request.Headers.GetValues("X-QQ-Bot-Token").Single());
            using var json = JsonDocument.Parse(body!);
            Assert.IsFalse(json.RootElement.TryGetProperty("userId", out _));
            Assert.AreEqual(passedOnly, json.RootElement.GetProperty("passedOnly").GetBoolean());
            Assert.AreEqual("sender", json.RootElement.GetProperty("openId").GetString());
            return Json(JsonSerializer.Serialize(new
            {
                userId = 42, nickname = "成绩玩家", status = "registered",
                score = new
                {
                    beatmapId = 4, rank = passedOnly ? "A" : "F", passed = passedOnly, score = 32, pp = 11, accuracy = 72.2,
                    maxCombo = 2, mods = Array.Empty<object>(), playedAtUtc = "2026-01-01T18:00:00Z",
                    title = "Song", difficulty = "Extra", starRating = 5.613, ar = 9, cs = 4, hp = 3, od = 8,
                    great = 527, ok = 77, meh = 7, miss = 12
                }
            }));
        });
        var text = await RunAsync(command, api, true);
        Assert.Contains("成绩玩家", text!);
        Assert.DoesNotContain("42", text!);
        Assert.AreEqual(1, api.Calls);
        Assert.Contains(passedOnly ? "11.00 pp" : "Fail", text!);
        Assert.Contains("2026-01-02 02:00:00", text!);
        Assert.Contains("Song [Extra]\n★ 5.61 AR 9 CS 4 HP 3 OD 8\n", text!);
        Assert.Contains("300 / 100 / 50 / Miss\n527 / 77 / 7 / 12\n", text!);
        if (!passedOnly) Assert.DoesNotContain(" pp", text!);
    }

    [TestMethod]
    [DataRow("{}", "Song")]
    [DataRow("""{"starRating":6,"ar":0,"cs":4.25,"hp":2.5,"od":9}""", "Song\n★ 6.00 AR 0 CS 4.25 HP 2.5 OD 9")]
    [DataRow("""{"ar":9.5,"hp":0}""", "Song\n★ — AR 9.5 CS — HP 0 OD —")]
    public void DifficultyAndJudgementsKeepLineBreaksInEveryReplyFormat(string attributes, string expectedMap)
    {
        var play = JsonSerializer.Deserialize<Play>(attributes, JsonSerializerOptions.Web)! with
        {
            BeatmapId = 17, Passed = true, Title = "Song", Mods = [], Rank = "A", Great = 527, Ok = 77, Meh = 7, Miss = 12
        };
        var card = PlayerText.Recent(new LinkedPlayer(42, "registered", play, "Player"), false);
        const string counts = "300 / 100 / 50 / Miss\n527 / 77 / 7 / 12";
        Assert.AreEqual(expectedMap, card.Rows[0]);
        Assert.Contains(counts, card.Rows);
        var text = NativeCard.Text(card, "m").Content!;
        Assert.Contains(expectedMap + "\n", text);
        Assert.Contains(counts, text);
        var md = NativeCard.Markdown(card, "m", true, true);
        Assert.Contains(expectedMap.Replace("\n", "  \n") + "\n\n", md.Markdown!.Content!);
        Assert.Contains(counts.Replace("\n", "  \n"), md.Markdown.Content!);
        Assert.AreEqual("https://osu.ppy.sh/beatmaps/17", md.Keyboard!.Content!.Rows[0].Buttons[0].Action!.Data);
        var list = NativeCard.Ark(card, "m", true).Ark!.Value.GetProperty("kv")[2].GetProperty("obj");
        var rows = list.EnumerateArray().Select(item => item.GetProperty("obj_kv")[0].GetProperty("value").GetString()).ToArray();
        Assert.AreEqual(expectedMap, rows[1]);
        Assert.Contains(counts, rows);
    }

    [TestMethod]
    [DataRow("/me", """{"userId":42,"nickname":"Player","status":"waiting"}""")]
    [DataRow("/pr", """{"userId":42,"nickname":"Player","status":"registered","score":null}""")]
    [DataRow("/most 42", """{"nickname":"Player","total":0,"items":[]}""")]
    public async Task StatusAndEmptyResultsUseNickname(string command, string response)
    {
        using var api = new Api((_, _) => Json(response));
        var text = await RunAsync(command, api);
        Assert.Contains("Player", text!);
        Assert.DoesNotContain("42", text!);
        Assert.DoesNotContain("UID", text!);
    }

    [TestMethod]
    [DataRow("/me", """{"userId":42,"status":"approved"}""")]
    [DataRow("/r", """{"userId":42,"status":"registered","score":null}""")]
    [DataRow("/most 42", """{"total":0,"items":[]}""")]
    public async Task MissingNicknameNeverFallsBackToNumericIdentity(string command, string response)
    {
        using var api = new Api((_, _) => Json(response));
        var text = await RunAsync(command, api);
        Assert.IsFalse(string.IsNullOrWhiteSpace(text));
        Assert.DoesNotContain("42", text);
        Assert.DoesNotContain("UID", text);
    }

    [TestMethod]
    [DataRow("/bp 1", 404, """{"code":"player_not_found"}""", "未找到")]
    [DataRow("/me", 404, """{"code":"qq_not_bound"}""", "从官网个人设置页面获取绑定码。")]
    [DataRow("/pr", 200, """{"userId":42,"status":"registered","score":null}""", "暂无通关")]
    [DataRow("/info 42", 200, """{"user":{"id":42,"nickname":"Example"},"bestScores":{"items":[]}}""", "暂无成绩统计")]
    [DataRow("/most 42", 200, """{"total":0,"items":[]}""", "暂无常玩")]
    [DataRow("/info 42", 503, "private-details", "暂时不可用")]
    [DataRow("/bind " + Code, 400, """{"code":"invalid_qq_code","message":"private-details"}""", "请回官网重新生成")]
    public async Task EmptyAndErrorResponsesDoNotLeakSensitiveDetails(string command, int status, string body, string expected)
    {
        using var api = new Api((_, _) => Json(body, (HttpStatusCode)status));
        var reply = await RunAsync(command, api);
        Assert.Contains(expected, reply!);
        Assert.DoesNotContain("private-details", reply!);
        Assert.DoesNotContain(Code, reply!);
    }

    [TestMethod]
    [DataRow("http://example.org/")]
    [DataRow("https://example.org/extra")]
    [DataRow("https://user@example.org/")]
    [DataRow("https://example.org/?test")]
    public void RefusesInsecureOrAmbiguousOrigins(string server)
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => GameClient.CreateHttpClient(server));
    }
}
