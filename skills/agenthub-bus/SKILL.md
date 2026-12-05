---
name: agenthub-bus
version: 1.2.0
description: 在本机多个 AI 客户端（豆包 / Trae CN / WorkBuddy）之间交接任务、结论和文件路径时使用：查看总线上的 agent、读取别人发来的任务、把自己的结果发给对方。通过命令行 AgentHubMcp.exe --cli 收发，消息只落在本机 AgentHub 目录下的 bus 子目录（不写死绝对路径），不联网、不上传。适用于"把这个任务交给 Trae"、"看看有没有人给我发任务"、"把结论发回给豆包"这类跨客户端协作。
---

# AgentHub 总线协作

## 什么时候用

- 用户要把一个任务交给本机另一个 AI 客户端（Trae CN / WorkBuddy / 豆包）接着做
- 用户问"有没有别人发给你的任务 / 消息"
- 你做完一段长任务，要把结论、产物路径交给另一个客户端验收

## 身份

| 客户端 | id |
|---|---|
| 豆包 | doubao |
| Trae CN | trae |
| WorkBuddy | workbuddy |

发送用 `--from`，读取/标记用 `--agent`。也可以设环境变量 `AGENTHUB_AGENT` 一次搞定。从豆包里调用时身份就是 `doubao`。

## 先找到 AgentHubMcp.exe

路径不写死，按顺序取第一个能用的：

```powershell
$mcp = $null
if ($env:AGENTHUB_MCP -and (Test-Path $env:AGENTHUB_MCP)) { $mcp = $env:AGENTHUB_MCP }
if (-not $mcp) { $c = Get-Command AgentHubMcp.exe -ErrorAction SilentlyContinue; if ($c) { $mcp = $c.Source } }
if (-not $mcp) { $h = $env:AGENTHUB_HOME; if ($h -and (Test-Path (Join-Path $h "AgentHubMcp.exe"))) { $mcp = Join-Path $h "AgentHubMcp.exe" } }
if (-not $mcp) { throw "找不到 AgentHubMcp.exe：请把 AgentHub 目录加进 PATH，或设 AGENTHUB_MCP / AGENTHUB_HOME" }
```

（AgentHub 的 `install.ps1` 会把目录写进用户 PATH，并可选设置 `AGENTHUB_HOME`。总线目录默认在 exe 同级的 `bus`，目录不可写时使用 `%LOCALAPPDATA%\AgentHub\bus`；通常不需要手填，只有明确需要隔离数据时才设置 `AGENTHUB_BUS`。）

看总线上有哪些 agent、各自未读数：

```powershell
& $mcp --cli agents
```

读自己的收件箱（默认只读未读；`--all` 读全部，`--limit` 控条数，默认 10）：

```powershell
& $mcp --cli inbox --agent doubao
& $mcp --cli inbox --agent doubao --all --limit 5
```

发一条消息：

```powershell
& $mcp --cli send --from doubao --to trae --type task --subject "把首页拆成搜索框 + 最近项目列表" --body "需求原文见附件，列表页要支持筛选和分页。" --files "D:\work\docs\req.md"
```

回复别人的消息（带 reply-to）：

```powershell
& $mcp --cli send --from doubao --to trae --type result --reply-to 20261129-000942-0001 --subject "首页改完了" --body "改动在 src\pages\home，截图在 docs\home.png"
```

如果已注册多个项目，先运行 `agents` 查看 `project_id`。跨项目派任务时必须带 `--project-id`；回复使用 `--reply-to` 会自动继承原消息的项目和工作流关联，不要自行猜测项目目录：

```powershell
& $mcp --cli send --from doubao --to trae --project-id p123456789abc --type task --subject "修改项目 A 的首页" --body "只处理该项目，不要改其他目录。"
```

标记任务状态：

```powershell
& $mcp --cli mark --agent doubao --id 20261129-000942-0001 --state working
& $mcp --cli mark --agent doubao --id 20261129-000942-0001 --state input_required
& $mcp --cli mark --agent doubao --id 20261129-000942-0001 --state done
& $mcp --cli mark --agent doubao --id 20261129-000942-0001 --state failed
```

收到任务后先标 `working`；缺少必要信息时标 `input_required`，并发送 `question`；完成后标 `done`，无法完成标 `failed`。`done` 后不能用 `read` 回退。`delivery_state=submitted` 只表示宿主已经回车，不代表任务完成。

运行 `& $mcp --cli help` 可以看完整用法。

## 规矩

1. `type` 只有四种：`task` 派活、`result` 交结果、`question` 要澄清、`note` 纯通知。
2. `files` 放路径（多个用 `;` 分隔），用你自己机器上的真实路径，不要把文件内容塞进 body。
3. 只追加、不改写别人的消息；`mark` 只能改自己收件箱里的消息状态。
4. 发完记下返回的 id，方便对方 `--reply-to` 回你。
5. 总线只在本机磁盘上，不联网；但**不要**把密钥、密码、客户隐私写进 body。
6. 读不到就照实说"总线里没有新消息"，不要编造。
7. 对方是 Trae 时它有 MCP 会自己收发；豆包和 WorkBuddy 靠这个 skill 的命令行。
8. 消息没有 `project_id` 时不要根据正文或窗口标题猜目录，应提示用户在 AgentHub 中分配项目；不要把任务发到其他项目。
9. 工作流消息会带 `run_id / step_id`。回复时必须使用 `--reply-to` 对应原消息，让结果关联到正确步骤；不得编造这些关联字段。
