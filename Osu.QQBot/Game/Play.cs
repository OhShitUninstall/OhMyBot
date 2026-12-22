namespace Osu.QQBot.Game;

internal sealed record Play(int BeatmapId, string? Artist, string? Title, string? Difficulty, string Rank, long Score,
    double? Pp, double Accuracy, int MaxCombo, Play.Mod[] Mods, DateTimeOffset PlayedAtUtc,
    bool? Passed = null, int Great = 0, int Ok = 0, int Meh = 0, int Miss = 0)
{
    internal sealed record Mod(string Acronym);
}
