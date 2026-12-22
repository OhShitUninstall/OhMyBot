namespace Osu.QQBot.Commands;

internal sealed record ReplyCard(string Title, params string[] Rows)
{
    public override string ToString() => string.Join('\n', Title, string.Join('\n', Rows));
}
