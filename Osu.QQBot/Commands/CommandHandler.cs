using System.Globalization;
using System.Text.Json;
using Osu.QQBot.Game;
using Osu.QQBot.Messaging;

namespace Osu.QQBot.Commands;

internal sealed class CommandHandler(GameClient game, ILogger<CommandHandler> logger)
{
    private const int BindingCodeLength = 32;
    private static readonly ReplyCard BindHint = new("绑定本服账号",
        "从官网内测申请页或账号设置生成绑定命令。",
        "私聊或群聊均可绑定。群成员能看到绑定码，建议私聊发送。请勿发送密码或登录凭证。");
    private static readonly ReplyCard QueryFailure = new("查询失败", "本服查询暂时不可用，请稍后再试。");
    private static readonly ReplyCard Help = new("osu! · 指令指南",
        "/me  我的资料",
        "/r  最近成绩（含 Fail）  ·  /pr  最近通关",
        "/info  玩家资料  ·  /bp  最佳成绩  ·  /most  常玩谱面",
        "以上三项可加本服玩家编号，省略时查询本人。",
        "/bind  从官网获取绑定命令，支持私聊和群聊",
        "/ping  检查机器人连接");

    public async Task<ReplyCard?> ExecuteAsync(IncomingCommand command, CancellationToken token)
    {
        var parts = command.Text[1..].Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        var name = parts[0].ToLowerInvariant() switch
        {
            "绑定" => "bind", "帮助" => "help", "我的资料" => "me", "资料" => "info",
            "最佳" => "bp", "常玩" or "mostplayed" => "most", "最近" => "r", "最近通关" => "pr",
            var other => other
        };
        var argument = parts.Length > 1 ? parts[1] : null;
        try
        {
            switch (name)
            {
                case "ping": return new("Pong!", "机器人在线  ·  /help 查看指令");
                case "help": return Help;
                case "bind":
                    if (argument is not { Length: BindingCodeLength } || !argument.All(char.IsAsciiHexDigitLower))
                    {
                        return BindHint;
                    }

                    var bound = await game.BindAsync(command.Sender, argument, token);
                    // 群成员都能看到回复，只在私聊显示昵称与审核详情。
                    return command.Group is null
                        ? new(PlayerText.WithName(bound.Nickname, "绑定成功"), Status(bound.Status))
                        : new("绑定成功", "请回官网查看账号状态，或私聊发送 /me。");
                case "me":
                case "r":
                case "pr":
                    if (argument is not null) return new("仅限本人查询", $"直接发送 /{name}，无需提供编号。");
                    if (name == "me")
                    {
                        var player = await game.MeAsync(command.Sender, token);
                        return player.Status == "registered"
                            ? PlayerText.Profile(await game.ProfileAsync(player.UserId, token))
                            : Status(player);
                    }

                    var recent = await game.RecentAsync(command.Sender, name == "pr", token);
                    return recent.Status == "registered" ? PlayerText.Recent(recent, name == "pr") : Status(recent);
                case "info":
                case "bp":
                case "most":
                    int userId;
                    if (argument is null)
                    {
                        var self = await game.MeAsync(command.Sender, token);
                        if (self.Status != "registered") return Status(self);
                        userId = self.UserId;
                    }
                    else if (!int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out userId) || userId <= 0)
                    {
                        return new("查询格式", $"请使用 /{name} <本服玩家编号>，编号只包含数字。");
                    }

                    if (name == "most") return PlayerText.Most(await game.MostAsync(userId, token));
                    var profile = await game.ProfileAsync(userId, token);
                    return name == "bp" ? PlayerText.Best(profile) : PlayerText.Profile(profile);
                default:
                    return null;
            }
        }
        catch (GameApiException error)
        {
            return error.Code switch
            {
                "invalid_qq_code" => new("绑定码已失效", "绑定码无效或已过期，请回官网重新生成。"),
                "qq_not_bound" => BindHint,
                "qq_already_bound" when command.Group is not null =>
                    new("未完成绑定", "请私聊发送 /me 核对已有绑定。若需重试，请回官网重新生成绑定命令。"),
                "qq_already_bound" => new("账号已有绑定", "该 QQ 或本服账号已有绑定，请使用 /me 核对。"),
                "not_allowed" => new("操作受限", "当前账号无法执行此操作。"),
                "player_not_found" => new("无法查看资料", "未找到可查看的本服玩家，请核对玩家编号。"),
                "rate_limited" => new("请求频繁", "请求过于频繁，请稍后再试。"),
                "qq_not_configured" or "unauthorized" => new("绑定服务不可用", "机器人暂时无法访问绑定服务，请联系管理员。"),
                _ => QueryFailure
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
        {
            logger.LogWarning("Game API request failed ({ErrorType}).", error.GetType().Name);
            return name == "bind" ? new("绑定结果未知", "请先私聊发送 /me 核对账号状态。") : QueryFailure;
        }
    }

    private static ReplyCard Status(LinkedPlayer player) => new(PlayerText.WithName(player.Nickname, "账号状态"), Status(player.Status));

    private static string Status(string status) => status switch
    {
        "approved" => "内测申请已通过，请回官网刷新申请状态，完成注册。",
        "waiting" => "内测申请正在等待人工审核，可回官网查看进度。",
        "registered" => "已注册，可使用 /me、/r 和 /pr 查询。",
        "rejected" => "申请未通过，请回官网查看状态。",
        _ => throw new InvalidDataException("Invalid application status.")
    };
}
