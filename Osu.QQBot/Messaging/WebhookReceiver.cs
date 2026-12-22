using System.Buffers;
using OhMyBot.QQBot;

namespace Osu.QQBot.Messaging;

internal static class WebhookReceiver
{
    private static readonly int MaxBodyBytes = new QQBotWebhookOptions().MaximumBodyBytes;

    public static async Task<IResult> ReceiveAsync(HttpRequest request, QQBotWebhookProcessor processor, CommandInbox inbox, CancellationToken token)
    {
        if (request.ContentLength > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var bytes = ArrayPool<byte>.Shared.Rent(MaxBodyBytes + 1);
        try
        {
            var length = await request.Body.ReadAtLeastAsync(bytes.AsMemory(0, MaxBodyBytes + 1), MaxBodyBytes + 1, false, token);
            if (length > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

            var headers = request.Headers;
            var result = processor.Process(bytes.AsMemory(0, length), headers["X-Bot-Appid"], headers["X-Signature-Timestamp"],
                headers["X-Signature-Ed25519"]);
            if (result.Event is { } envelope && !inbox.Accept(envelope))
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Text(result.ResponseBody, "application/json", statusCode: result.StatusCode);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }
}
