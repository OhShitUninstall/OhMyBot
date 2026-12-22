namespace Osu.QQBot.Game;

internal sealed record LinkedPlayer(int UserId, string Status, Play? Score = null, string? Nickname = null);
