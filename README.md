# Osu.QQBot

本服的 QQ 官方机器人。独立入口 [Osu.QQBot](Osu.QQBot/) 直接引用 [OhMyBot.QQBot](OhMyBot.QQBot/) 协议库。业务逻辑只访问本服 API，无需启动上游 Core、网关、插件、PostgreSQL 或 RabbitMQ。

## 玩家命令

私聊或在群里 @ 机器人发送命令。群里开启「接收所有消息」后，直接发送 `/ping`、`/me` 等命令即可。普通聊天不会触发回复。群内查询结果会发到该群，显示本服昵称。绑定命令也支持群聊，建议私聊发送。

| 命令 | 中文别名 | 用途 |
| --- | --- | --- |
| `/bind <一次性码>` | `/绑定` | 私聊或群聊发送官网生成的完整命令，关联发送者的 QQ 身份与本服账号 |
| `/me` | `/我的资料` | 我的资料或申请状态 |
| `/r` | `/最近` | 本人最近一局已验真的成绩，包含 Fail |
| `/pr` | `/最近通关` | 本人最近一次通关，可包含未刷新最佳的成绩 |
| `/info [UID]` | `/资料` | 本服公开资料、排名和游玩统计 |
| `/bp [UID]` | `/最佳` | 默认成绩分区的前 5 条最佳成绩 |
| `/most [UID]` | `/常玩` | 最常玩的前 5 张谱面与次数 |
| `/help`、`/ping` | `/帮助` | 查看用法、检查机器人是否响应 |

方括号表示可选参数。UID 是本服玩家编号，省略时使用已绑定账号。例如 `/bp 123`。成绩时间以 UTC+8 显示，查询结果顺序和统计分区以服务端为准。

官网使用 osu! OAuth 授权并提交内测申请后，点击「生成绑定命令」。已注册的玩家可以从账号设置进入。私聊发送整条命令可直接查看审核状态。群聊发送也可绑定，群内只确认绑定结果。群成员能看到命令，在机器人使用绑定码前，别人也可能抢先提交。建议私聊发送，切勿转发他人的绑定命令。回到申请页刷新，在网页上完成注册。不要发送密码、登录票据或注册凭证。绑定码过期或泄露时在官网重新生成。

## 原生卡片

最近成绩和最近通关在谱面标题下显示原谱星级、AR、CS、HP 和 OD。星级保留两位小数。缺少单项参数时显示「—」，缺少整组数据时省略难度行。判定按 300、100、50、Miss 的顺序分两行显示名称和数量。

群聊和私聊都优先发送[原生 Markdown](https://github.com/tencent-connect/bot-docs/blob/main/docs/develop/api-v2/server-inter/message/type/markdown.md)。QQ 明确拒绝时，改用 [Ark 列表模板 23](https://github.com/tencent-connect/bot-docs/blob/main/docs/develop/api-v2/server-inter/message/type/template/template_23.md)。仅当两种卡片均明确不可用时发送简洁文本。群聊和私聊分别记录权限拒绝，10 分钟后重新尝试。超时、限流和网络异常不重发。

绑定提示中的「前往获取」按钮直达[官网个人设置](https://rhythmgame.pw/settings)。最近成绩、最近通关、最佳成绩和常玩谱面支持「查看谱面」，使用本服返回的难度 ID 打开 osu! 官网。列表中的按钮编号与成绩行一致。若 QQ 拒绝发送[跳转按钮](https://github.com/tencent-connect/bot-docs/blob/main/docs/develop/api-v2/server-inter/message/trans/msg-btn.md)，使用卡片内链接；如域名未获准，保留不含链接的卡片。机器人管理员可在 QQ 开放平台确认消息格式、按钮权限及 `rhythmgame.pw` 和 `osu.ppy.sh` 的链接配置。

每次指令只执行业务逻辑一次，切换格式沿用原消息被动回复。日志记录场景、回复格式与错误码，不记录聊天内容、用户或群标识和绑定码。

## 启动

使用 .NET 11 SDK。在进程环境中提供以下设置。敏感值从部署环境注入，禁止写入仓库、命令行或日志。

| 环境变量 | 配置 |
| --- | --- |
| `OSU_SERVER_URL` | 提供游戏 API 的 HTTPS 根地址，例如 `https://api.example.org/`。本机回环调试可用 HTTP |
| `QQOfficial__AppId` | QQ 官方应用的数字 AppID，与服务端 `QQBot:AppId` 一致 |
| `QQOfficial__AppSecret` | QQ 官方应用密钥，仅保存在机器人端 |
| `QQBot__AccessToken` | 与服务端 Accounts 共享的独立高熵服务令牌，32 至 256 位可见 ASCII 字符 |
| `QQOfficial__Transport` | 默认 `WebSocket`。选择 `Webhook` 时需另配回调地址 |

```sh
dotnet run --project Osu.QQBot
```

按需启用 QQ 单聊、群聊 @ 机器人和全量群消息事件。WebSocket 模式只建立出站连接。Webhook 模式使用 `ASPNETCORE_URLS` 指定监听地址，通过 HTTPS 反向代理将原始请求体和签名头转发到 `POST /qq/webhook`。健康检查为 `GET /healthz`。验签成功并受理后才确认投递。进程内按会话保序、限量去重，队列满时返回 503。发送响应超时不会自动重发。

本服需提供公开资料、常玩谱面和受保护的 QQ 绑定、本人资料及最近成绩接口。自动审批由服务端管理。机器人只在访问受保护接口时发送服务令牌，禁止为该令牌配置默认 HTTP 请求头。请使用独立的 QQ 应用与服务令牌，不要将运营中的其他机器人接入同一事件流。

## 本地验证

仅设置 `OSU_SERVER_URL` 就可尝试公开查询。此入口不加载 QQ 凭据、不连接 QQ，也不能代替其他人进行绑定或查询私人记录。

```sh
dotnet run --project Osu.QQBot -- --query "/info 123"
dotnet test Osu.QQBot.Tests --filter "FullyQualifiedName~CommandTests|FullyQualifiedName~MessagingTests"
```

---

# 上游 OhMyBot

以下是保留的上游通用宿主说明，独立 osu 机器人请按上面的步骤启动。

.NET 10 多平台机器人核心、宿主与 Gateway。

本仓库包含平台无关的 Core、可执行 Host、跨进程 Contracts、Telegram/QQ Gateway、OneBot V11 和 QQ 官方 Bot 协议库以及插件公共 API。具体集成插件已经拆分到独立仓库：

- 公开插件仓库：<https://github.com/KyuubiRan/OhMyBot.Plugins>

## 项目结构

- `OhMyBot.Core`：用户、身份、权限、路由、命令、数据库和平台渲染。
- `OhMyBot.Core.Host`：gRPC、配置、数据库迁移、管理控制台和插件运行时。
- `OhMyBot.Plugin.Abstractions` / `OhMyBot.Plugin.Commanding`：Host 与插件共享的稳定 API。
- `OhMyBot.Contracts`：gRPC、DTO 和消息事件契约。
- `OhMyBot.TelegramGateway` / `OhMyBot.QQGateway`：平台接入层。
- `OhMyBot.OneBotV11`：QQ Gateway 使用的 OneBot V11 协议库。
- `OhMyBot.QQBot`：独立 QQ 官方 API v2 协议库，提供 Access Token、REST 消息接口、事件模型和 Ed25519 Webhook 验签。
- `OhMyBot.Tests`：Core、Host、Gateway 和协议测试。

## 构建与测试

```bash
dotnet build OhMyBot.slnx
dotnet test OhMyBot.Tests/OhMyBot.Tests.csproj
```

项目输出统一位于：

```text
build/<ProjectName>/bin/<Configuration>/<TargetFramework>/
build/<ProjectName>/obj/<Configuration>/<TargetFramework>/
```

## 启动 Core Host

把 `OhMyBot.Core.Host/appsettings.template.json` 复制为 `appsettings.json` 并填写配置，然后执行：

```bash
dotnet run --project OhMyBot.Core.Host/OhMyBot.Core.Host.csproj
```

Host 以自己的构建输出目录作为 content root。配置、`routes/route.json`、`.plugin-cache` 和 `Plugins/` 都按 Debug/Release 隔离在 Host 输出中。

连接已经运行的管理控制台：

```bash
dotnet run --project OhMyBot.Core.Host/OhMyBot.Core.Host.csproj -- --remote-console
```

远程控制台连接时默认回放最近 100 条日志。输入 `history` 可继续加载前 100 条，或用 `history <数量>` 指定本次加载条数（1-1000）。

## QQ 官方 Bot 接入

独立协议库与统一网关的配置分别见 [QQBot](OhMyBot.QQBot/README.md) 和 [QQGateway](OhMyBot.QQGateway/README.md)。`QQ:Mode` 可选 `OneBot`、`Official`、`Both`，默认保留原 OneBot 行为。官方模式使用独立的 `QqOfficial` 平台及 AppID 范围的 OpenID，通过原生按钮复用 TG 面板的行列与 Core 回调，并支持数字菜单降级。需要合并账号时仍通过 `/link` 显式绑定；控制台 `user`、`pushmsg` 的平台参数接受 `qqofficial`。

新路由默认可包含 `QQOfficial`；已有 `routes/route.json` 的平台白名单会继续生效。为现有命令开放官方 QQ 时，在对应 `supportPlatforms` 数组显式追加 `QQOfficial`，同时确保插件声明支持 `PluginSupportedPlatforms.QQOfficial` 或 `All`。仅声明 `QQ` 的 OneBot 专用插件不会自动开放到官方 QQ；已有插件需用新的公共 API 重新构建后才能获得 `All` 的新增平台标记。

Core 新增独立官方 QQ 通知投递地址，数据库升级使用生成的 `AddQQOfficialNotificationEndpoints` migration，仅增加两个可空列；在部署新 Core 前备份数据库并与网关、插件公共程序集一起升级。真实联调还需要开发者平台的 AppID/AppSecret 和匹配接入方式的网络配置。

## 插件开发

建议使用相邻目录布局：

```text
OhMyBot/
├── OhMyBot/
├── OhMyBot.Plugins/
└── OhMyBot.PrivatePlugins/
```

插件仓库默认通过 `../OhMyBot` 引用公共项目。插件构建完成后会自动部署到：

```text
OhMyBot/build/OhMyBot.Core.Host/bin/<Configuration>/net10.0/Plugins/<PluginName>/
```

已有 `pluginsettings.json` 不会被覆盖。控制台使用 `plugin ...`，bot 使用仅 Owner 可见的 `/plugin ...`；两者都支持 `list`、`status <id>`、`reload <id|all>`、`disable <id>` 和 `enable <id>`。

Owner 可在私聊中使用 `/task`（别名 `/tasks`、`/taskctl`）打开定时任务按钮面板，查看插件归属、Cron、下次调度、最近执行结果与脱敏后的错误详情。列表按插件分组，每页 10 项，任务名省略重复的插件前缀；点击每行 5 个的数字按钮进入详情，编号跨页连续。底部按“上一页、刷新、下一页”排列，不存在的翻页按钮不显示。详情支持执行一次、取消本次执行、启用或禁用后续调度；禁用不会取消当前执行，手动执行也不受启用开关限制。QQ 使用同一面板转换出的编号菜单。

任务启用状态、最后执行记录和最近错误保存在 Host 工作目录的 `managed-task-state.json`，更新时须保留此文件。Host 意外退出时尚未结束的执行会在下次启动后显示为“执行中断”，不会被算作成功。历史记录从此功能启用后开始收集，插件在单账号失败后继续处理其他账号时仍会记录部分失败。控制台的 `taskctl` 命令继续可用。

可以在 Host 的 `appsettings.json` 中持久化配置不应加载的插件：

```json
{
  "PluginRuntime": {
    "DisabledPluginIds": [
      "com.example.plugin"
    ]
  }
}
```

禁用的插件仍会显示为 `Disabled`，但不会创建实例、注册组件或执行插件 migration。控制台的 `enable/disable` 指令会立即加载或卸载插件，并把状态原子写入 `plugin-runtime-state.json`；该状态文件在下次启动时覆盖模板配置。直接修改 `appsettings.json` 中的列表则需要重启 Host。

## 运行依赖

- .NET 10
- PostgreSQL 15+
- Redis 7+（可选，留空时使用进程内缓存）
- RabbitMQ
- NapCat / OneBot v11（仅 QQ Gateway）

不支持 NativeAOT。
