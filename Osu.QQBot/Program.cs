using Microsoft.Extensions.Logging.Abstractions;
using OhMyBot.QQBot;
using Osu.QQBot.Commands;
using Osu.QQBot.Game;
using Osu.QQBot.Messaging;

var query = args is ["--query", _];
if (args.Length != 0 && !query)
{
    Console.Error.WriteLine("Usage: Osu.QQBot [--query \"/info 123\"]");
    return 2;
}

HttpClient http;
try
{
    http = GameClient.CreateHttpClient(Environment.GetEnvironmentVariable("OSU_SERVER_URL"));
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

using var gameHttp = http;
if (query)
{
    var handler = new CommandHandler(new GameClient(gameHttp, "", ""), NullLogger<CommandHandler>.Instance);
    var text = args[1].Trim();
    if (text.Length == 0 || text[0] != '/') return 2;
    var result = await handler.ExecuteAsync(new IncomingCommand("", "", null, text), CancellationToken.None);
    if (result is null) return 2;
    Console.WriteLine(result);
    return 0;
}

var appId = Environment.GetEnvironmentVariable("QQOfficial__AppId")?.Trim();
var secret = Environment.GetEnvironmentVariable("QQOfficial__AppSecret")?.Trim();
var token = Environment.GetEnvironmentVariable("QQBot__AccessToken")?.Trim();
var transport = Environment.GetEnvironmentVariable("QQOfficial__Transport") ?? "WebSocket";
const int minimumTokenLength = 32;
const int maximumTokenLength = 256;
const int maximumAppIdLength = 32;
if (appId is not { Length: > 0 and <= maximumAppIdLength } || !appId.All(char.IsAsciiDigit) || string.IsNullOrEmpty(secret) ||
    token is not { Length: >= minimumTokenLength and <= maximumTokenLength } || token == secret ||
    token.Any(c => !char.IsAscii(c) || char.IsControl(c) || char.IsWhiteSpace(c)) ||
    transport is not ("WebSocket" or "Webhook"))
{
    Console.Error.WriteLine("Check QQOfficial__AppId, QQOfficial__AppSecret, QQBot__AccessToken and QQOfficial__Transport (WebSocket or Webhook).");
    return 2;
}

void Configure(IServiceCollection services)
{
    services.AddSingleton(TimeProvider.System);
    services.AddSingleton(new GameClient(gameHttp, appId, token));
    services.AddSingleton(_ => QQBotClient.Create(new QQBotClientOptions { AppId = appId, AppSecret = secret }));
    services.AddSingleton<CommandInbox>();
    services.AddSingleton<CommandHandler>();
    services.AddHostedService<ReplyWorker>();
}

if (transport == "Webhook")
{
    var builder = WebApplication.CreateSlimBuilder();
    Configure(builder.Services);
    builder.Services.AddSingleton(new QQBotWebhookProcessor(appId, secret));
    await using var web = builder.Build();
    web.MapPost("/qq/webhook", WebhookReceiver.ReceiveAsync);
    web.MapGet("/healthz", () => Results.Ok());
    await web.RunAsync();
}
else
{
    var builder = Host.CreateApplicationBuilder();
    Configure(builder.Services);
    builder.Services.AddHostedService<WebSocketReceiver>();
    using var host = builder.Build();
    await host.RunAsync();
}

return 0;
