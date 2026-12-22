namespace Osu.QQBot.Commands;

internal sealed record ReplyCard(string Title, params string[] Rows)
{
    public IReadOnlyList<int> BeatmapIds { get; init; } = [];
    public bool LinkToSettings { get; init; }
    public bool HasLinks => LinkToSettings || BeatmapIds.Any(id => id > 0);

    public override string ToString() => string.Join('\n', Title, string.Join('\n', Rows));
}
