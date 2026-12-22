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

    public static ReplyCard Profile(PlayerProfile profile)
    {
        var player = profile.User;
        var country = string.IsNullOrWhiteSpace(player.CountryCode) ? "" : $" · {Label(player.CountryCode)}";
        var name = $"{Label(player.Nickname)}{country} · 玩家资料";
        if (player.Statistics is not { } stats) return new(name, "暂无成绩统计。");
        var accuracy = stats.Accuracy is { } value ? FormattableString.Invariant($"{value:F2}%") : "—";
        var time = TimeSpan.FromSeconds(stats.PlayTimeSeconds);
        var total = ulong.TryParse(stats.TotalScore, NumberStyles.None, CultureInfo.InvariantCulture, out var score)
            ? score.ToString("N0", CultureInfo.InvariantCulture) : "—";
        return new(name,
            FormattableString.Invariant($"{stats.TotalPp:N2} pp · ACC {accuracy}"),
            $"全球 {Rank(stats.GlobalRank)} · 地区 {Rank(stats.CountryRank)}",
            $"总分  {total}",
            $"游玩  {(long)time.TotalHours} 小时 {time.Minutes} 分钟");
    }

    public static ReplyCard Best(PlayerProfile profile)
    {
        var title = WithName(profile.User.Nickname, "最佳成绩");
        var items = profile.BestScores.Items;
        if (items.Length == 0) return new(title, "暂无最佳成绩。");
        var rows = new string[Math.Min(items.Length, MaxItems)];
        var beatmaps = new int[rows.Length];
        for (var index = 0; index < rows.Length; index++)
        {
            var play = items[index];
            beatmaps[index] = play.BeatmapId;
            rows[index] = $"{index + 1}. {Map(play.BeatmapId, play.Artist, play.Title, play.Difficulty)}\n{Result(play)}";
        }

        return new(title, rows) { BeatmapIds = beatmaps };
    }

    public static ReplyCard Most(MostPlayed page)
    {
        var title = WithName(page.Nickname, "常玩谱面");
        if (page.Items.Length == 0) return new(title, "暂无常玩谱面。");
        var rows = new string[Math.Min(page.Items.Length, MaxItems)];
        var beatmaps = new int[rows.Length];
        for (var index = 0; index < rows.Length; index++)
        {
            var map = page.Items[index];
            beatmaps[index] = map.BeatmapId;
            rows[index] = $"{index + 1}. {Map(map.BeatmapId, map.Artist, map.Title, map.Difficulty)} · {map.PlayCount} 次";
        }

        return new($"{title}（共 {page.Total} 张）", rows) { BeatmapIds = beatmaps };
    }

    public static ReplyCard Recent(LinkedPlayer player, bool passedOnly)
    {
        var title = WithName(player.Nickname, passedOnly ? "最近通关" : "最近成绩");
        if (player.Score is not { } play)
        {
            return new(title, passedOnly ? "暂无通关成绩。" : "暂无最近成绩。");
        }

        if (play.Passed is null || (passedOnly && play.Passed != true)) throw new InvalidDataException("Inconsistent recent score.");
        return new(title,
            RecentMap(play),
            Result(play),
            FormattableString.Invariant($"得分  {play.Score:N0}"),
            FormattableString.Invariant($"300 / 100 / 50 / Miss\n{play.Great} / {play.Ok} / {play.Meh} / {play.Miss}"),
            FormattableString.Invariant($"{play.PlayedAtUtc.ToOffset(DisplayOffset):yyyy-MM-dd HH:mm:ss} (UTC+8)")) { BeatmapIds = [play.BeatmapId] };
    }

    private static string RecentMap(Play play)
    {
        var title = Map(play.BeatmapId, play.Artist, play.Title, play.Difficulty);
        if (play.StarRating is null && play.Ar is null && play.Cs is null && play.Hp is null && play.Od is null)
        {
            return title;
        }

        static string Value(double? number, string format = "0.##") => number?.ToString(format, CultureInfo.InvariantCulture) ?? "—";

        return $"{title}\n★ {Value(play.StarRating, "0.00")} AR {Value(play.Ar)} CS {Value(play.Cs)} HP {Value(play.Hp)} OD {Value(play.Od)}";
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
