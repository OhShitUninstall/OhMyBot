namespace Osu.QQBot.Game;

internal sealed record MostPlayed(int Total, MostPlayed.Map[] Items, string? Nickname = null)
{
    internal sealed record Map(int BeatmapId, string? Artist, string? Title, string? Difficulty, long PlayCount);
}
