using System.Globalization;
using System.Text;
using System.Text.Json;
using OhMyBot.QQBot;
using Osu.QQBot.Commands;

namespace Osu.QQBot.Messaging;

internal static class NativeCard
{
    private const int ArkType = 3;
    private const int MarkdownType = 2;
    private const int ListTemplate = 23;
    private const int ReplySequence = 1;
    private const int JumpAction = 0;
    private const int Everyone = 2;
    private const int ButtonsPerRow = 2;

    private static IEnumerable<(string Label, string Url)> Targets(ReplyCard card)
    {
        if (card.LinkToSettings)
        {
            yield return ("前往获取", "https://rhythmgame.pw/settings");
            yield break;
        }

        for (var index = 0; index < card.BeatmapIds.Count; index++)
        {
            var id = card.BeatmapIds[index];
            if (id <= 0) continue;
            var label = card.BeatmapIds.Count == 1 ? "查看谱面" : $"查看谱面 {index + 1}";
            yield return (label, FormattableString.Invariant($"https://osu.ppy.sh/beatmaps/{id}"));
        }
    }

    private static QQBotKeyboard Keyboard(ReplyCard card)
    {
        var buttons = Targets(card).Select((target, index) => new QQBotButton
        {
            Id = (index + 1).ToString(CultureInfo.InvariantCulture),
            RenderData = new() { Label = target.Label, VisitedLabel = target.Label, Style = 1 },
            Action = new()
            {
                Type = JumpAction, Data = target.Url, Permission = new() { Type = Everyone },
                UnsupportTips = "请更新 QQ 后打开链接。"
            }
        });
        return new QQBotKeyboard
        {
            Content = new() { Rows = buttons.Chunk(ButtonsPerRow).Select(row => new QQBotKeyboardRow { Buttons = row }).ToArray() }
        };
    }

    public static QQBotMessageRequest Ark(ReplyCard card, string messageId, bool links)
    {
        var list = new List<object>();
        foreach (var row in new[] { card.Title }.Concat(card.Rows))
        {
            list.Add(new { obj_kv = new[] { new { key = "desc", value = row } } });
        }

        if (links)
        {
            foreach (var target in Targets(card))
            {
                list.Add(new { obj_kv = new[] { new { key = "desc", value = target.Label }, new { key = "link", value = target.Url } } });
            }
        }

        return new QQBotMessageRequest
        {
            MessageId = messageId, MessageSequence = ReplySequence, MessageType = ArkType,
            Ark = JsonSerializer.SerializeToElement(new
            {
                template_id = ListTemplate,
                kv = new object[]
                {
                    new { key = "#DESC#", value = card.Title },
                    new { key = "#PROMPT#", value = card.Title },
                    new { key = "#LIST#", obj = list }
                }
            })
        };
    }

    public static QQBotMessageRequest Markdown(ReplyCard card, string messageId, bool buttons, bool links)
    {
        var text = new StringBuilder("## ");
        AppendLiteral(text, card.Title);
        foreach (var row in card.Rows)
        {
            text.Append("\n\n");
            AppendLiteral(text, row);
        }

        if (!buttons && links)
        {
            foreach (var target in Targets(card))
            {
                text.Append("\n[").Append(target.Label).Append("](").Append(target.Url).Append(')');
            }
        }

        return new QQBotMessageRequest
        {
            MessageId = messageId, MessageSequence = ReplySequence, MessageType = MarkdownType,
            Markdown = new QQBotMarkdown { Content = text.ToString() },
            Keyboard = buttons ? Keyboard(card) : null
        };
    }

    public static QQBotMessageRequest Text(ReplyCard card, string messageId) =>
        new() { MessageId = messageId, MessageSequence = ReplySequence, Content = card.ToString() };

    private static void AppendLiteral(StringBuilder builder, string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (c == '\n')
            {
                builder.Append("  \n");
                continue;
            }

            // QQ 会原样显示方括号前的反斜杠，仅转义可能组成链接的左圆括号。
            if (c is '\\' or '*' or '_' or '`' or '<' or '>' or '~' or '&' ||
                (c == '(' && index > 0 && text[index - 1] == ']') ||
                (c is '#' or '+' or '-' && (index == 0 || text[index - 1] == '\n')))
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }
    }
}
