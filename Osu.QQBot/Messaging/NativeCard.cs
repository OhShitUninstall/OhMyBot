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

    public static QQBotMessageRequest Ark(ReplyCard card, string messageId)
    {
        // 模板 23 的消息预览与实际列表分开。只提供 desc，不把玩家或谱面文本作为链接。
        var list = new[] { card.Title }.Concat(card.Rows).Select(line => new
        {
            obj_kv = new[] { new { key = "desc", value = line } }
        });
        return new QQBotMessageRequest
        {
            MessageId = messageId,
            MessageSequence = ReplySequence,
            MessageType = ArkType,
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

    public static QQBotMessageRequest Markdown(ReplyCard card, string messageId)
    {
        var text = new StringBuilder("## ");
        AppendLiteral(text, card.Title);
        foreach (var row in card.Rows)
        {
            text.Append("\n\n");
            AppendLiteral(text, row);
        }

        return new QQBotMessageRequest
        {
            MessageId = messageId,
            MessageSequence = ReplySequence,
            MessageType = MarkdownType,
            Markdown = new QQBotMarkdown { Content = text.ToString() }
        };
    }

    private static void AppendLiteral(StringBuilder builder, string text)
    {
        foreach (var c in text)
        {
            if (c == '\n')
            {
                builder.Append("  \n");
                continue;
            }

            if (c is '\\' or '*' or '_' or '`' or '[' or ']' or '<' or '>' or '#' or '~' or '|' or '!')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }
    }
}
