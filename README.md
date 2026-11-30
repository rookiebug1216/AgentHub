# AgentHub · 本机多 Agent 工作台

把**豆包 / Trae CN / WorkBuddy** 三个桌面客户端塞进一个窗口，用标签切换；
再给它们中间接一条**本地文件总线**：谁给谁发消息，宿主自动切到对方界面、把内容粘进输入框并回车，让对方的 agent 自己开始干活。人不在也能接力。

全程本地：消息就是 `bus\inbox\<agent>\*.json` 文件，不联网、不上传、不依赖任何云服务。

## 它是怎么做的

- **托管窗口**：用 owned-window 把三个 Electron 客户端的窗口挂到自己窗口下方，标签切换；关窗只是隐藏，进程还在，宿主能重新接回来。
- **文件总线**：一条消息 = 一个 json 文件（`id / from / to / type / subject / body / files / state`），谁都能直接写文件、读文件。
- **双通道**：`AgentHubMcp.exe` 同时是 stdio MCP 服务端（给有 MCP 的客户端）和 `--cli` 命令行工具（给只有 skill 的客户端）。
- **协同中心**：顶栏「协同」集中管理三个层级的开关（协同总开关 → 自动投递总开关 → 逐 Agent 开关）和连接器状态；能力页仅预留位置，不伪造插件或 Skill 数据
  - **协同总开关**：关闭后停止总线扫描和自动投递，只保留窗口托管
  - **自动投递总开关**：关闭后保留收件箱和角标，但不让任何 Agent 自动执行；新配置默认关闭
  - **逐 Agent 开关**：在协同中心里给每个 Agent 单独决定是否允许自动粘贴并回车
- **自动投递**：每 3 秒扫未读，发现新消息就切标签、抢前台、按校准好的相对位置点输入框、粘贴、回车
  - 粘贴后先清空剪贴板，再用 `Ctrl+A / Ctrl+C` 读回比对；复制不到目标文本就不回车，避免旧剪贴板造成成功误判
  - **Trae 安全限制**：不会自动在 Agent、IDE 或不同项目窗口之间切换；必须手动选择窗口并校准当前聊天输入框，未校准就只保留消息，不粘贴、不回车
  - 只有本地粘贴或回车明确失败才重试，最多 2 次；成功回车后不会因为任务执行时间长而重复投递
  - `note` 只亮角标不唤醒、同 agent 60 秒冷却、多条合并成一条 —— 都是为了省对方的 token

## 环境要求

- Windows 10 / 11（.NET Framework 4.8，系统自带）
- 已安装并登录：豆包、Trae CN、WorkBuddy（装哪都行，不要求固定路径）
- WorkBuddy 里要打开「**允许完全访问**」，否则它读得到消息却执行不了 `--cli`，回执链路会断

## 快速开始

仓库里只有源码，没有 exe（`.gitignore` 排除了编译产物）。两种拿到 exe 的方式任选：

**A. 下 Release 包（最省事）**：从 Releases 下 `AgentHub-*.zip`，解压到任意目录，跳到第 2 步。

**B. 从源码编（clone 仓库的话走这条）**：需要 .NET Framework 4.8（Win10/11 自带，不用装 SDK）。

```powershell
git clone <repo-url> AgentHub
cd AgentHub
powershell -ExecutionPolicy Bypass -File .\build.ps1   # 产出 AgentHub.exe + AgentHubMcp.exe
```

> **注意**：`build.ps1` 编译前会自动关掉正在运行的 `AgentHub.exe` 和 `AgentHubMcp.exe`，避免文件被占用导致编译失败。编译前如果 AgentHub 开着，会被强制关闭。

然后：

```powershell
# 1) 装：把目录写进用户 PATH、装 skill、配 Trae 的 MCP
powershell -ExecutionPolicy Bypass -File .\install.ps1

# 2) 双击 AgentHub.exe
#    首次没有 agents.json 时会扫一遍正在运行的进程，把认得的客户端（豆包 / Trae CN / WorkBuddy）加成标签；
#    一个都没扫到也会给三条出厂标签（只带进程名），点标签选一次程序即可。配置里只记进程名，不记路径

# 3) 三个客户端都打开着，点标签让宿主接上窗口
# 4) 点顶栏「协同」查看连接器状态，可按客户端单独配置；再运行「协同自检」补齐缺失项
```


想跳过某些步骤：`install.ps1 -SkipPath`、`-SkipSkill`、`-SkipTrae`；只配置一个 Skill 使用 `-SkillTarget Doubao` 或 `-SkillTarget WorkBuddy`。

## 第一次用建议做的两件事

1. **校准输入框**：右键标签 →「协同」→「校准输入框」→ 按提示把鼠标放到对方输入框上，3 秒后自动记录。Trae 要先手动选定 Agent 聊天窗口；校准只绑定当前窗口，切换窗口或重启宿主后需要重新确认。
2. **协同自检**：顶栏「协同」→「协同自检」，会逐项告诉你进程在不在、窗口找不找得到、Trae MCP 有没有登记、skill 装没装。

## 谁跟谁怎么说话

| 客户端 | 通道 | 说明 |
|---|---|---|
| Trae CN | MCP（stdio） | `agents_list / msg_send / msg_inbox / msg_mark`，由 AI 自己调 |
| 豆包 | `--cli` + skill | 装 `skills\agenthub-bus`，agent 敲命令收发 |
| WorkBuddy | `--cli` + skill | 同上，另外要开「允许完全访问」 |

命令行示例：

```powershell
AgentHubMcp.exe --cli agents
AgentHubMcp.exe --cli inbox --agent doubao
AgentHubMcp.exe --cli send --from doubao --to trae --type task --subject "拆页面" --body "需求见附件"
AgentHubMcp.exe --cli mark --agent doubao --id 20261129-101010123-0001 --state done
```

## 已知限制

- 只支持 Windows；三个客户端必须是 Electron 的那套窗口（`Chrome_WidgetWin_*`），客户端换框架会失效。
- 靠"点相对位置 + 粘贴 + 回车"驱动对方界面，**客户端大改版后可能需要重新校准**；这也是这个方案的天花板。
- 单实例客户端不支持多开（`--user-data-dir` 起不来第二实例），所以一个客户端只挂一个窗口。
- 未签名的 exe 首次运行会被 SmartScreen 提示，选择"仍要运行"即可。
- 从源码编译时，`build.ps1` 会强制关掉正在运行的 `AgentHub.exe` 和 `AgentHubMcp.exe`，编译前记得保存好当前对话。

## 注意

- 这套东西会**抢前台、读剪贴板、模拟键盘输入**。它只在你自己的机器上驱动你自己装的应用，请勿用于绕过任何服务条款或批量操控他人账号。
- 总线消息存在本地明文 json 里，不要往里写密钥、密码、客户隐私。
- `.gitignore` 已排除 `bus/`、`agents.json`、`*.log` —— 这些是**运行时状态**，里面会有你的真实任务内容，别一起提交。

## 目录

```
AgentHub.cs             宿主源码（单文件，csc 可编）
AgentHubMcp.cs          MCP/CLI 源码
app.manifest            Windows 清单（DPI 感知 + 管理员可选）
build.ps1               编译两个 exe（会先关掉正在运行的实例）
install.ps1             一键安装（PATH / skill / Trae MCP）
agents.example.json     出厂配置（只有进程名）
skills/agenthub-bus/    给豆包 / WorkBuddy 用的 skill
docs/PROTOCOL.md        消息格式、四个 MCP 工具、CLI 用法、自动投递规则
LICENSE                 MIT
```

编译后会多出：

```
AgentHub.exe            宿主（窗口托管 + 标签 + 协同中心 + 自动投递）
AgentHubMcp.exe         MCP 服务端 / CLI
```

运行时自动生成（已 `.gitignore`）：

```
agents.json             你的真实配置（客户端路径、校准点等）
bus/                    总线目录（消息 json）
profiles/               多账号档案
wb-archive/             WorkBuddy 归档
*.log                   投递日志
```

## 开源发布

仓库只提交源码，不提交编译产物。发布流程：

1. `powershell -ExecutionPolicy Bypass -File .\build.ps1` 编译出两个 exe
2. 把 `AgentHub.exe` + `AgentHubMcp.exe` + `install.ps1` + `skills/` + `docs/` + `README.md` + `LICENSE` 打成 zip
3. 上传到 GitHub Releases，命名 `AgentHub-<version>.zip`

`.gitignore` 已排除所有运行时状态，clone 后直接 `build.ps1` 即可。

## 许可

MIT，见 `LICENSE`。
