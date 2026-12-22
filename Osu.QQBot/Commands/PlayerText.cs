using System.Globalization;
using System.Text;
using Osu.QQBot.Game;

namespace Osu.QQBot.Commands;

internal static class PlayerText
{
    private const int MaxItems = 5;
    private const int MaxLabelLength = 64;
    private static readonly TimeSpan DisplayOffset = TimeSpan.FromHours(8);

    public static string WithName(string? nickname, string text) =>
        string.IsNullOrWhiteSpace(nickname) ? text : $"{Label(nickname)} · {text}";

    public static string Profile(PlayerProfile profile)
    {
        var player = profile.User;
        var country = string.IsNullOrWhiteSpace(player.CountryCode) ? "" : $" · {Label(player.CountryCode)}";
        var name = $"{Label(player.Nickname)}{country}";
        if (player.Statistics is not { } stats) return $"{name}\n暂无成绩统计。";
        var accuracy = stats.Accuracy is { } value ? FormattableString.Invariant($"{value:F2}%") : "—";
        var time = TimeSpan.FromSeconds(stats.PlayTimeSeconds);
        var total = ulong.TryParse(stats.TotalScore, NumberStyles.None, CultureInfo.InvariantCulture, out var score)
            ? score.ToString("N0", CultureInfo.InvariantCulture) : "—";
        return FormattableString.Invariant($"""
            {name}
            全球 {Rank(stats.GlobalRank)} · 地区 {Rank(stats.CountryRank)}
            {stats.TotalPp:N2} pp · ACC {accuracy}
            总分 {total}
            游玩 {(long)time.TotalHours} 小时 {time.Minutes} 分钟
            """);
    }

    public static string Best(PlayerProfile profile)
    {
        var builder = new StringBuilder(WithName(profile.User.Nickname, "最佳成绩"));
        if (profile.BestScores.Items.Length == 0) return builder.Append("\n暂无最佳成绩。").ToString();
        var index = 0;
        foreach (var play in profile.BestScores.Items.Take(MaxItems))
        {
            builder.Append($"\n{++index}. {Map(play.BeatmapId, play.Artist, play.Title, play.Difficulty)}\n{Result(play)}");
        }

        return builder.ToString();
    }

    public static string Most(MostPlayed page)
    {
        if (page.Items.Length == 0) return WithName(page.Nickname, "暂无常玩谱面。");
        var builder = new StringBuilder(WithName(page.Nickname, $"常玩谱面（共 {page.Total} 张）"));
        var index = 0;
        foreach (var map in page.Items.Take(MaxItems))
        {
            builder.Append($"\n{++index}. {Map(map.BeatmapId, map.Artist, map.Title, map.Difficulty)} · {map.PlayCount} 次");
        }

        return builder.ToString();
    }

    public static string Recent(LinkedPlayer player, bool passedOnly)
    {
        var title = passedOnly ? "最近通关" : "最近成绩";
        if (player.Score is not { } play)
        {
            return WithName(player.Nickname, passedOnly ? "暂无通关成绩。" : "暂无最近成绩。");
        }
        if (play.Passed is null || (passedOnly && play.Passed != true)) throw new InvalidDataException("Inconsistent recent score.");
        return FormattableString.Invariant($"""
            {WithName(player.Nickname, title)}
            {Map(play.BeatmapId, play.Artist, play.Title, play.Difficulty)}
            {Result(play)}
            得分 {play.Score:N0}
            300 / 100 / 50 / Miss · {play.Great} / {play.Ok} / {play.Meh} / {play.Miss}
            {play.PlayedAtUtc.ToOffset(DisplayOffset):yyyy-MM-dd HH:mm:ss} (UTC+8)
            """);
    }

    private static string Result(Play play)
    {
        var mods = play.Mods.Length > 0 ? $" +{Label(string.Concat(play.Mods.Select(mod => mod.Acronym)))}" : "";
        var grade = play.Passed == false ? "Fail" : Label(play.Rank);
        var pp = play.Passed != false && play.Pp is { } value ? FormattableString.Invariant($" · {value:F2} pp") : "";
        return FormattableString.Invariant($"{grade}{mods} · {play.Accuracy:F2}% · {play.MaxCombo}×{pp}");
    }

    private static string Map(int id, string? artist, string? title, string? difficulty)
    {
        var song = string.IsNullOrWhiteSpace(title) ? $"BID {id}" :
            string.IsNullOrWhiteSpace(artist) ? Label(title) : $"{Label(artist)} - {Label(title)}";
        return string.IsNullOrWhiteSpace(difficulty) ? song : $"{song} [{Label(difficulty)}]";
    }

    private static string Rank(int? rank) => rank.HasValue ? $"#{rank}" : "—";

    private static string Label(string text)
    {
        var builder = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (builder.Length >= MaxLabelLength) return builder.Append('…').ToString();
            if (Rune.IsControl(rune) || Rune.IsWhiteSpace(rune)) builder.Append(' ');
            else builder.Append(rune.ToString());
        }

        return builder.ToString().Trim();
    }
}
