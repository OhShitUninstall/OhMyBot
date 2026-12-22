using System.Text.Json;
using OhMyBot.QQBot;

namespace Osu.QQBot.Messaging;

internal sealed record IncomingCommand(string MessageId, string Sender, string? Group, string Text)
{
    public static IncomingCommand? From(QQBotEvent envelope)
    {
        const string groupMention = "GROUP_AT_MESSAGE_CREATE";
        if (envelope.Op != 0 || envelope.Type is not ("C2C_MESSAGE_CREATE" or groupMention))
        {
            return null;
        }

        QQBotIncomingMessage? message;
        try
        {
            message = envelope.DeserializeData<QQBotIncomingMessage>();
        }
        catch (JsonException)
        {
            return null;
        }

        if (message?.Author is not { Bot: false } author || string.IsNullOrWhiteSpace(message.Id))
        {
            return null;
        }

        var group = envelope.Type == groupMention;
        var sender = group ? author.MemberOpenId : author.UserOpenId;
        var text = message.Content?.Trim();
        if (string.IsNullOrWhiteSpace(sender) || (group && string.IsNullOrWhiteSpace(message.GroupOpenId)) ||
            string.IsNullOrEmpty(text) || text[0] is not ('/' or '!' or '.'))
        {
            return null;
        }

        return new IncomingCommand(message.Id, sender, group ? message.GroupOpenId : null, text);
    }
}
