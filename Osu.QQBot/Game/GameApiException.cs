namespace Osu.QQBot.Game;

internal sealed class GameApiException(string? code) : Exception("The game server rejected the request.")
{
    public string? Code { get; } = code;
}
