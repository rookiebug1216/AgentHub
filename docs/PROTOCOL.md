﻿﻿﻿﻿﻿﻿﻿# AgentHub 消息总线协议（bus）

三个托管客户端（Doubao / Trae CN / WorkBuddy）彼此看不见对方的上下文，靠这个目录交换**任务、结论和文件路径**。

## 目录

```
bus\
  agents.json          宿主发布的稳定身份与能力表（按 busId 去重；手工维护也兼容）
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
2. `state` 由收件方、宿主或本机可信的管理命令修改；`done` 不会被普通 `read` 回退，`new` 可用于重新待处理。
3. 文件路径必须是绝对路径；不要在这里放二进制内容。
4. 全部留在本地，不联网、不上传。总线没有用户级权限隔离，`from`、`agent` 参数仅用于本机身份指定，不能当作安全认证。
5. 归档由人工或外部工具把 `state=done` 的消息移到 `archive\<YYYY-MM>\`；当前版本不会自动移动已完成消息，但 ID 查重会递归扫描月度归档目录。
6. 发送和状态更新使用本地命名互斥锁、同目录临时文件及原子替换，避免并发写入产生半截 JSON 或用旧内容覆盖新状态。

## MCP 服务端（AgentHubMcp.exe）

`AgentHubMcp.exe`（和宿主同一个目录）是 stdio 版 MCP 服务端，让 agent 自己收发总线消息，不依赖宿主 UI。

四个工具：

| 工具 | 入参 | 作用 |
|---|---|---|
| `agents_list` | — | 返回 agent 列表、能力、未读数 |
| `msg_send` | `to, body`；可选 `type` `subject` `reply_to` `from` `project_id`；`files` 为字符串数组 | 往对方 inbox 写一条消息；回复自动继承项目和工作流关联 |
| `msg_inbox` | `agent?`；`unread_only` 为布尔值（默认 true）；`limit` 为整数（默认 10，上限 50） | 读收件箱，返回项目、工作流和投递状态 |
| `msg_mark` | `id, state`（`read` / `working` / `input_required` / `done` / `failed` / `new`）；可选 `agent` | 更新任务状态，不改写宿主投递证据 |

身份优先使用显式 `from` / `agent`，否则使用环境变量 `AGENTHUB_AGENT`（`doubao` / `trae` / `workbuddy`）。`files` 也兼容单个路径或分号分隔字符串，但标准 MCP 客户端应按 schema 传字符串数组。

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
AgentHubMcp.exe --cli send   --from doubao --to trae --type task --subject 标题 --body 正文 [--files "A;B"] [--reply-to ID] [--project-id ID]
AgentHubMcp.exe --cli mark   --agent doubao --id 20261129-000942-0001 --state read|working|input_required|done|failed|new
AgentHubMcp.exe --cli help
```

输出是给人/模型直接读的纯文本（CLI 模式下不往 stderr 打启动日志）。身份用 `--from` / `--agent`，或环境变量 `AGENTHUB_AGENT`。

配套 skill：`skills\agenthub-bus\SKILL.md`（源文件就在程序的 `skills\agenthub-bus\` 下，`install.ps1` 会按各客户端的技能目录装进去：豆包 `.user_skills\agenthub-bus\`、WorkBuddy `.workbuddy\skills\agenthub-bus\`）。skill 里就是上面这四条命令的用法和规矩。

## 项目与工作流字段

消息 JSON 新增可选字段：`project_id / workspace / workflow_id / run_id / step_id / correlation_id`，以及宿主维护的 `delivery_state / delivery_error / delivered_at / delivery_attempts / task_updated_at`。旧消息缺少这些字段时按空值读取。

- `project_id` 必须存在于宿主发布的 `bus/projects.json`；`workspace` 是发送时的项目目录快照。
- `reply_to` 指向原消息时自动继承项目和工作流关联；显式项目与原项目冲突会被拒绝。
- 普通 Agent 不能自行设置 `run_id / step_id`；这些字段由宿主工作流创建任务时写入。
- `delivery_state=submitted` 只表示已经粘贴并回车，不代表 Agent 已接收或完成；任务是否完成看 `state`。
- 存在已注册项目后，自动投递严格按“客户端 + 项目 + 已确认 HWND”匹配；没有项目或没有有效绑定的消息会阻断，不回退到当前窗口。

## 自动投递（新消息直接把对方唤醒）

光把消息写进收件箱没用——对方的 agent 不知道有事，人不在就没人处理。所以宿主每 3 秒扫一次总线，发现某个 agent 的未读数增加时：

1. 未注册任何项目的过渡模式按 `busId` 选择一个可用窗口；一旦存在项目，必须按 `project_id + busId + 窗口绑定 HWND` 严格匹配。无项目、无绑定、证据失效、冲突或未校准时记录阻塞原因，禁止改投当前/上一个/第一个同类型窗口。一轮只操作一个前台窗口
2. 切到目标标签并确认目标窗口确实处于前台；前台切换失败立即中止，不发送键盘事件
3. 点击候选位置后先清空剪贴板并执行 `Ctrl+A / Ctrl+C`：只有读回为空才认为焦点区域可安全粘贴；读到任何已有文字都立即停止，避免覆盖草稿，也不继续试探其他区域
4. 粘贴任务文本，再次清空剪贴板并 `Ctrl+A / Ctrl+C` 读回比对；只有完整匹配（或长文本前缀匹配）才按回车，否则不发送。结束后尽力恢复调用前的文本或剪贴板对象
5. 所有候选点都未通过校验就不发送，把消息登记为本地失败重试；Trae 未校准属于阻断状态，不进入盲目重试

普通客户端只有在读回为空时才继续尝试其他高度：`boxY`、`boxY-0.14`、`boxY-0.28`、`boxY-0.42`；Trae 只使用当前窗口已确认的校准点，不向其他区域试探。读回比对是本地操作，零 token。

同一客户端的多个账号标签共享一个邮箱。逐 Agent 的 `autoDeliver` 只决定该标签能否被选为投递入口，不是账号级消息隔离；如果当前账号关闭了自动投递，宿主会尝试选择同类型的其他已启用标签。

**Trae 不通过启动参数强制 Agent/IDE 模式，也不写死项目。** 同进程的新窗口只登记，不自动替换当前目标；用户需通过「这个应用的其他窗口」手动选择 Agent 聊天窗口，再执行「校准当前 Trae 聊天输入框」。校准绑定当前窗口对象，切换窗口或重启宿主后需重新确认；未确认时消息保留在收件箱，不粘贴、不回车，校准后只重新排队这些被阻断的消息。

只有本地粘贴校验或回车明确失败才重试，最多 2 次，并写入 `paste.log`。成功回车后即结束本地投递，不再把远端长时间保持 `new` 解释为失败，避免正在执行的任务被重复投递。重投文案仍带「【AgentHub 总线·重投】」前缀。

粘进去的内容长这样：

```
【AgentHub 总线】来自 Trae CN 的消息（id 20261129-005627-0001，task）
主题：比例校准测试
正文：看到这条请直接回：收到，id 是多少。

处理完请执行：AgentHubMcp.exe --cli mark --agent workbuddy --id 20261129-005627-0001 --state done
```

顶栏「协同」提供协同总开关、自动投递总开关和逐 Agent 控制；新配置的全局及逐 Agent 自动投递均默认关闭。旧配置缺少逐 Agent `autoDeliver` 字段时按旧版行为迁移为允许；一旦用户显式关闭，后续升级不会重新打开。协同总开关关闭时不扫描总线；自动投递总开关关闭时只保留收件箱和角标。所有同类型标签都关闭逐 Agent 投递时，该邮箱不会自动执行；右键手动投递不受此限制。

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

- **程序位置随便放**：优先使用环境变量 `AGENTHUB_BUS`；未指定时，宿主和 MCP/CLI 都先尝试 exe 所在目录，若该目录不可写则统一回退到 `%LOCALAPPDATA%\AgentHub\bus`，配置文件也放在 `%LOCALAPPDATA%\AgentHub\agents.json`，不会出现两个程序各写一套总线。`skills` 仍由 `AGENTHUB_HOME` / 安装目录定位。
- **稳定总线身份**：每个标签的 `busId` 独立于随机标签 `id` 和显示名；旧配置首次加载时，内置 `doubao/trae/workbuddy` 按 `procName/exe` 找回规范身份，自定义客户端优先沿用旧显示名推导结果，补齐后写回。账号克隆复制来源的 `busId`，因此同一客户端类型继续共享邮箱。宿主按 `busId` 去重发布 `bus\agents.json`。
- **`agents.json` 里 `exe` 可以为空**：只写 `procName`（进程名，如 `Doubao` / `Trae CN` / `WorkBuddy`）。宿主会按进程名找窗口；需要真路径时（比如启动客户端）会从正在运行的进程里把路径找回来并写回配置。
- **窗口挑选**：优先按 `titleLike` 前缀，其次同进程的 `Chrome_WidgetWin_*` 主窗；同时按面积挑最大的、自动跳过 `AI__plugin` 之类的小悬浮窗，所以不用像以前那样把会话标题写进配置。
- **装 skill / 写 Trae MCP**：跑一次 `install.ps1`，它按自己所在目录算路径、把目录写进用户 PATH、设置 `AGENTHUB_HOME`、按需更新两个客户端的 skill、把 `agenthub` 写进 Trae 的 `mcp.json`（原文件备份 `.bak`）。不想改的项用 `-SkipPath / -SkipSkill / -SkipTrae`。
- **skill 找程序**：不写死路径，依次看 `AGENTHUB_MCP` → PATH 里的 `AgentHubMcp.exe` → `AGENTHUB_HOME`。
- **输入框位置还是每台机器可能不同**：普通客户端会自动尝试四档相对高度，也可以右键手动校准；Trae 必须在每个当前聊天窗口上单独校准，且不会自动切换到 Agent 或其他项目窗口。客户端大改版仍需要重调。