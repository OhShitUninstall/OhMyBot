using OhMyBot.QQBot;

namespace Osu.QQBot.Messaging;

internal sealed class WebSocketReceiver(QQBotClient client, CommandInbox inbox, ILogger<WebSocketReceiver> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var transport = new QQBotWebSocketClient(client, new QQBotWebSocketOptions { Intents = QQBotIntents.GroupAndC2C });
        transport.ConnectionError += error => logger.LogWarning("QQ connection interrupted ({ErrorType}).", error.GetType().Name);
        return transport.RunAsync((envelope, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (envelope.Type is "READY" or "RESUMED") logger.LogInformation("QQ WebSocket {State}.", envelope.Type);
            if (!inbox.Accept(envelope)) throw new InvalidOperationException("QQ command inbox is full.");
            return Task.CompletedTask;
        }, stoppingToken);
    }
}
