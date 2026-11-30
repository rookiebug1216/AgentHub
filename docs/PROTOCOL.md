﻿﻿﻿﻿﻿﻿﻿# AgentHub 消息总线协议（bus）

三个托管客户端（Doubao / Trae CN / WorkBuddy）彼此看不见对方的上下文，靠这个目录交换**任务、结论和文件路径**。

## 目录

```
bus\
  agents.json          在线表与能力表（人写也认，读不到就当空）
  inbox\
    doubao\            豆包收件箱
    trae\              Trae CN 收件箱
    workbuddy\         WorkBuddy 收件箱
  archive\            已完成的消息按日期归档
  README.md
```

## 一条消息 = 一个 json 文件

文件名就是消息 id：`20261129-175728181-0001.json` = `年-月-日-时分秒毫秒-序号`。带毫秒是为了同一秒给不同 agent 发消息也不撞 id（id 跨目录全局唯一，宿主和 CLI 生成时都会扫一遍所有收件箱和 archive）。

```json
{
  "id": "20261129-175728181-0001",
  "from": "doubao",
  "to": "trae",
  "type": "task",
  "reply_to": "",
  "subject": "把这份需求拆成页面",
  "body": "正文，纯文本，可以带 markdown",
  "files": ["C:\\work\\req.md"],
  "created": "2026-11-28T23:10:00+08:00",
  "state": "new"
}
```

字段约定：

| 字段 | 取值 | 说明 |
|---|---|---|
| `from` / `to` | `doubao` / `trae` / `workbuddy` | 固定 id，不用中文名 |
| `type` | `task` `result` `question` `note` | task=派活，result=交结果，question=要澄清，note=纯通知 |
| `reply_to` | 消息 id 或空 | 回复别人的消息时填对方的 id |
| `files` | 绝对路径数组 | 只放路径，不放内容；文件本身留在原地 |
| `state` | `new` `read` `done` | 收件方读过后改 read，处理完改 done |

## 规则

1. **只追加，不改写别人的消息**。同 id 冲突时序号自动递增（`-0001`→`-0002`）。
2. `state` 只有收件方和宿主能改。
3. 文件路径必须是绝对路径；不要在这里放二进制内容。
4. 全部留在本地，不联网、不上传。
5. 归档由宿主或人工把 `state=done` 的消息移到 `archive\<YYYY-MM>\`。

## MCP 服务端（AgentHubMcp.exe）

`AgentHubMcp.exe`（和宿主同一个目录）是 stdio 版 MCP 服务端，让 agent 自己收发总线消息，不依赖宿主 UI。

四个工具：

| 工具 | 入参 | 作用 |
|---|---|---|
| `agents_list` | — | 返回 agent 列表、能力、未读数 |
| `msg_send` | `to, body`（可选 `type` `subject` `reply_to` `files`） | 往对方 inbox 写一条消息 |
| `msg_inbox` | `agent?` `unread_only?`（默认 true）`limit?`（默认 10，上限 50） | 读收件箱 |
| `msg_mark` | `id, state`（`read` / `done`） | 标记已读 / 完成 |

身份靠环境变量 `AGENTHUB_AGENT`（`doubao` / `trae` / `workbuddy`）；不加就得在参数里传 `from` / `agent`。

打印每个客户端的配置片段：

```
AgentHubMcp.exe --config
```

把对应那段贴进客户端的 MCP 设置即可（`command` 是 exe 绝对路径，`env` 里指定身份）。

**只有 Trae 能吃 MCP**（VS Code 风格 `mcp.json`，已经接上并实测过）。豆包和 WorkBuddy 都没有 MCP 能力，它们走下面的 `--cli` + skill 路径。

协议细节：`stdin` 逐行读 JSON-RPC 2.0，`stdout` 只写回包，日志走 `stderr`，不会污染协议流。

## 命令行（`--cli`，给没有 MCP 的客户端）

豆包和 WorkBuddy 没有 MCP，但它们的 agent 能执行命令。所以同一个 exe 兼做 CLI：

```
AgentHubMcp.exe --cli agents
AgentHubMcp.exe --cli inbox  --agent doubao [--all] [--limit N]
AgentHubMcp.exe --cli send   --from doubao --to trae --type task --subject 标题 --body 正文 [--files "A;B"] [--reply-to ID]
AgentHubMcp.exe --cli mark   --agent doubao --id 20261129-000942-0001 --state read|done
AgentHubMcp.exe --cli help
```

输出是给人/模型直接读的纯文本（CLI 模式下不往 stderr 打启动日志）。身份用 `--from` / `--agent`，或环境变量 `AGENTHUB_AGENT`。

配套 skill：`skills\agenthub-bus\SKILL.md`（源文件就在程序的 `skills\agenthub-bus\` 下，`install.ps1` 会按各客户端的技能目录装进去：豆包 `.user_skills\agenthub-bus\`、WorkBuddy `.workbuddy\skills\agenthub-bus\`）。skill 里就是上面这四条命令的用法和规矩。

## 自动投递（新消息直接把对方唤醒）

光把消息写进收件箱没用——对方的 agent 不知道有事，人不在就没人处理。所以宿主每 3 秒扫一次总线，发现某个 agent 的未读数增加时：

1. 切到它的标签，把它的窗口提到前台
2. 普通客户端按 `agents.json` 里的 `boxX / boxY` 依次探几个高度：`boxY`、`boxY-0.14`、`boxY-0.28`、`boxY-0.42`；Trae 只使用当前窗口已确认的校准点，不向其他区域试探
3. 每个候选点都执行"点一下 → 粘贴 → 清空剪贴板 → Ctrl+A / Ctrl+C 读回比对"，复制不到目标文本就不回车
4. 所有候选点都未通过校验就不发送，把消息登记为本地失败重试

第 3 步必须先清空预置在剪贴板里的任务文本：如果点空后直接复制，剪贴板可能仍保留任务文本，旧实现会因此误判为粘贴成功。读回比对是本地操作，零 token。普通客户端保留多档探测用于适应布局变化；Trae 为防止误入 IDE，不探测未确认的位置。

**Trae 不通过启动参数强制 Agent/IDE 模式，也不写死项目。** 同进程的新窗口只登记，不自动替换当前目标；用户需通过「这个应用的其他窗口」手动选择 Agent 聊天窗口，再执行「校准当前 Trae 聊天输入框」。校准绑定当前窗口对象，切换窗口或重启宿主后需重新确认；未确认时消息保留在收件箱，不粘贴、不回车，校准后只重新排队这些被阻断的消息。

只有本地粘贴校验或回车明确失败才重试，最多 2 次，并写入 `paste.log`。成功回车后即结束本地投递，不再把远端长时间保持 `new` 解释为失败，避免正在执行的任务被重复投递。重投文案仍带「【AgentHub 总线·重投】」前缀。

粘进去的内容长这样：

```
【AgentHub 总线】来自 Trae CN 的消息（id 20261129-005627-0001，task）
主题：比例校准测试
正文：看到这条请直接回：收到，id 是多少。

处理完请执行：AgentHubMcp.exe --cli mark --agent workbuddy --id 20261129-005627-0001 --state done
```

顶栏「协同」提供协同总开关、自动投递总开关和逐 Agent 控制；新配置的自动投递默认关闭。协同总开关关闭时不扫描总线；自动投递总开关或某个 Agent 的开关关闭时，只保留收件箱和角标。右键标签仍可切换当前 Agent 的自动投递，也可点「现在投递最新一条（含回车）」手动触发。

省额度（token）的三条规矩：

- **`note` 不唤醒**：闲聊、通知（"在吗""收到了"）只亮角标，不投进输入框，不花对方那一轮推理
- **同一个 agent 60 秒冷却**：冷却期内到达的新消息只登记不投递，等冷却结束后一起投
- **多条合并**：冷却期结束或一轮积压多条时，合成一条（编号 + from + type + id + 主题 + 正文摘要），附一句「每条处理完各标一次」

扫描本身零 token：那是宿主在读本地 json，不是模型在轮询。

普通客户端使用配置里的默认相对比例（workbuddy `0.61/0.84`、豆包 `0.50/0.905`），换分辨率或窗口大小不用改，只有客户端改版布局时才需要重调。Trae 配置里的 `0.36/0.915` 仅是校准起点，不会绕过当前窗口校准直接用于自动投递；点击缓存按窗口句柄隔离，窗口移动或缩放时立即失效。

两个前提：对方的客户端要允许执行命令（WorkBuddy 界面上那个「允许完全访问」），否则它只能看到消息、跑不了 `--cli`；宿主得在跑。另外宿主里不走 UI Automation 找输入框——在 Chromium 客户端上 `AutomationElement.FromHandle` 会卡 60 秒以上，直接拖死主线程，所以用比例点击。

## 谁在读

- **宿主（AgentHub）**：右键菜单「协同 → 把剪贴板内容发给 …」写消息；标签角标显示未读数（3 秒扫一次）；「粘到它输入框」把消息送进对方输入框。
- **MCP（AgentHubMcp.exe，stdio）**：Trae 的 AI 自己调 `agents_list / msg_send / msg_inbox / msg_mark` 收发。
- **CLI（AgentHubMcp.exe --cli）**：豆包 / WorkBuddy 的 agent 通过 `agenthub-bus` skill 敲命令收发。
- **人**：直接往 `inbox\<id>\` 丢一个 json 也行，格式对就认。

宿主和 MCP 共用同一个目录和同一套 schema，所以 agent 发出来的消息会立刻反映到宿主的角标上，反之亦然。

## 换台机器 / 别人拿去用

整个程序不依赖写死的绝对路径，配置里只要进程名就能认出窗口：

- **程序位置随便放**：`bus` 目录按 `exe` 所在位置推算（也可以用环境变量 `AGENTHUB_BUS` 指定），`skills`、`agents.json` 同理，跟盘符无关。
- **`agents.json` 里 `exe` 可以为空**：只写 `procName`（进程名，如 `Doubao` / `Trae CN` / `WorkBuddy`）。宿主会按进程名找窗口；需要真路径时（比如启动客户端）会从正在运行的进程里把路径找回来并写回配置。
- **窗口挑选**：优先按 `titleLike` 前缀，其次同进程的 `Chrome_WidgetWin_*` 主窗；同时按面积挑最大的、自动跳过 `AI__plugin` 之类的小悬浮窗，所以不用像以前那样把会话标题写进配置。
- **装 skill / 写 Trae MCP**：跑一次 `install.ps1`，它按自己所在目录算路径、把目录写进用户 PATH、设置 `AGENTHUB_HOME`、按需更新两个客户端的 skill、把 `agenthub` 写进 Trae 的 `mcp.json`（原文件备份 `.bak`）。不想改的项用 `-SkipPath / -SkipSkill / -SkipTrae`。
- **skill 找程序**：不写死路径，依次看 `AGENTHUB_MCP` → PATH 里的 `AgentHubMcp.exe` → `AGENTHUB_HOME`。
- **输入框位置还是每台机器可能不同**：普通客户端会自动尝试四档相对高度，也可以右键手动校准；Trae 必须在每个当前聊天窗口上单独校准，且不会自动切换到 Agent 或其他项目窗口。客户端大改版仍需要重调。