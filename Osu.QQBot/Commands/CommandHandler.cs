using System.Globalization;
using System.Text.Json;
using Osu.QQBot.Game;
using Osu.QQBot.Messaging;

namespace Osu.QQBot.Commands;

internal sealed class CommandHandler(GameClient game, ILogger<CommandHandler> logger)
{
    private const int BindingCodeLength = 32;
    private const string BindHint = "在官网提交内测申请，或打开账号设置，生成绑定命令后私聊发给我。请勿发送密码或登录凭证。";
    private const string QueryFailure = "本服查询暂时不可用，请稍后再试。";
    private const string Help = """
        本服 osu! 查询
        /me 我的资料
        /r 最近成绩（含 Fail）
        /pr 最近通关
        /info [玩家编号] 玩家资料
        /bp [玩家编号] 最佳成绩
        /most [玩家编号] 常玩谱面
        省略编号时查询自己的绑定账号。
        /bind 仅限私聊，从官网获取绑定命令
        /ping 检查机器人连接
        """;

    public async Task<string?> ExecuteAsync(IncomingCommand command, CancellationToken token)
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
                case "ping": return "Pong!";
                case "help": return Help;
                case "bind":
                    if (command.Group is not null) return "请私聊我绑定账号。如果已把绑定码发到群里，请回官网重新生成。";
                    if (argument is not { Length: BindingCodeLength } || !argument.All(char.IsAsciiHexDigitLower))
                    {
                        return BindHint;
                    }

                    var bound = await game.BindAsync(command.Sender, argument, token);
                    return PlayerText.WithName(bound.Nickname, $"绑定成功\n{Status(bound.Status)}");
                case "me":
                case "r":
                case "pr":
                    if (argument is not null) return $"/{name} 仅查询本人的绑定账号，无需提供编号。";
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
                        return $"请使用 /{name} <本服玩家编号>，编号只包含数字。";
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
                "invalid_qq_code" => "绑定码无效或已过期，请回官网重新生成。",
                "qq_not_bound" => BindHint,
                "qq_already_bound" => "该 QQ 或本服账号已有绑定，请使用 /me 核对。",
                "not_allowed" => "当前账号无法执行此操作。",
                "player_not_found" => "未找到可查看的本服玩家，请核对玩家编号。",
                "rate_limited" => "请求过于频繁，请稍后再试。",
                "qq_not_configured" or "unauthorized" => "机器人暂时无法访问绑定服务，请联系管理员。",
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
            return name == "bind" ? "暂时无法确认绑定结果，请先用 /me 核对。" : QueryFailure;
        }
    }

    private static string Status(LinkedPlayer player) => PlayerText.WithName(player.Nickname, Status(player.Status));

    private static string Status(string status) => status switch
    {
        "approved" => "内测申请已通过，请回官网刷新申请状态，完成注册。",
        "waiting" => "内测申请正在等待人工审核，可回官网查看进度。",
        "registered" => "已注册，可使用 /me、/r 和 /pr 查询。",
        "rejected" => "申请未通过，请回官网查看状态。",
        _ => throw new InvalidDataException("Invalid application status.")
    };
}
