namespace Osu.QQBot.Game;

internal sealed record PlayerProfile(PlayerProfile.Player User, PlayerProfile.ScoreList BestScores)
{
    internal sealed record Player(int Id, string Nickname, string? CountryCode, bool IsBanned, Statistics? Statistics);
    internal sealed record Statistics(int? GlobalRank, int? CountryRank, double TotalPp, double? Accuracy, long PlayTimeSeconds, string? TotalScore);
    internal sealed record ScoreList(Play[] Items);
}
