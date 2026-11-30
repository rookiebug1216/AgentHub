# AgentHub · 本机多 Agent 工作台

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
![Platform: Windows](https://img.shields.io/badge/Platform-Windows-0078D6)

把 **豆包 / Trae CN / WorkBuddy** 三个桌面客户端托管进一个窗口，用标签切换；同时给它们接一条**本地文件总线**：谁给谁发消息，宿主自动切到对方界面、把内容粘进输入框并回车，让对方 Agent 接着干活。

全程本地：一条消息就是一个 `bus\inbox\<agent>\*.json` 文件，不联网、不上传、不依赖任何云服务。

## 界面预览

<!-- 把截图放到 docs/images/main.png 后，取消下面这行注释即可显示 -->
<!-- ![AgentHub 主界面](docs/images/main.png) -->

## 核心特性

- **窗口托管**：用 owned-window 把三个 Electron 客户端挂到自己的窗口下方，标签切换；关窗只是隐藏，进程仍在，宿主可以重新接回来。
- **本地文件总线**：消息只落在本地 json 文件里，人可以直接读写，出问题也容易排查。
- **双通道接入**：`AgentHubMcp.exe` 同时是 stdio MCP 服务端（给 Trae CN）和 `--cli` 命令行工具（给豆包 / WorkBuddy 的 skill）。
- **协同中心**：顶栏「协同」集中管理三级开关和连接器状态。
  - 协同总开关：关闭后停止总线扫描和自动投递，只保留窗口托管。
  - 自动投递总开关：关闭后保留收件箱和角标，但不让任何 Agent 自动执行。
  - 逐 Agent 开关：单独决定每个 Agent 是否允许自动粘贴并回车。
- **自动投递**：每 3 秒扫描未读，有新消息就切标签、抢前台、按校准位置点输入框、粘贴、回车。
  - 粘贴后先清空剪贴板，再用 `Ctrl+A / Ctrl+C` 读回比对，复制不到目标文本就不回车。
  - Trae 有安全限制：不会自动在 Agent / IDE / 不同项目窗口之间切换，必须手动选定并校准当前聊天输入框。
  - 只有本地粘贴或回车明确失败才重试，最多 2 次。
  - `note` 只亮角标不唤醒、同 Agent 60 秒冷却、多条合并，都是为了省对方的 token。

自动投递的完整规则、消息格式和 MCP 工具说明见 [docs/PROTOCOL.md](docs/PROTOCOL.md)。

## 工作原理

1. 宿主启动后用 Win32 owned-window 把客户端窗口挂到自己的面板上。
2. 消息统一写成 `bus\inbox\<agent>\<id>.json`，字段为 `id / from / to / type / subject / body / files / reply_to / state`。
3. Trae CN 通过 MCP 工具调用收发；豆包和 WorkBuddy 通过 skill 指导 Agent 执行 `AgentHubMcp.exe --cli`。
4. 宿主扫描未读并自动投递，客户端处理完用 `state` 标记已读 / 完成。

## 环境要求

- Windows 10 / 11（.NET Framework 4.8，系统自带，无需安装 SDK）
- 已安装并登录至少一个客户端：豆包、Trae CN、WorkBuddy（安装路径不限）
- WorkBuddy 需在客户端里打开「**允许完全访问**」，否则它读得到消息却执行不了 `--cli`

## 安装

仓库只提交源码（`.gitignore` 排除了编译产物），拿到 exe 有两种方式，任选其一。

### 方式一：下载 Release 包

从 [Releases](https://github.com/rookiebug1216/AgentHub/releases) 下载 `AgentHub-*.zip`，解压到任意目录，然后执行下方「快速开始」的 1~4 步。

### 方式二：从源码编译

```powershell
git clone https://github.com/rookiebug1216/AgentHub.git
cd AgentHub
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

> `build.ps1` 编译前会自动关掉正在运行的 `AgentHub.exe` 和 `AgentHubMcp.exe`，避免文件被占用；编译前请保存好当前对话。编译时会读取 `skills\agenthub-bus\SKILL.md` 并内嵌进 `AgentHubMcp.exe`，所以源码目录里必须保留 `skills/`。

## 快速开始

```powershell
# 1) 安装：把程序目录写进用户 PATH、装 skill、写 Trae 的 MCP 配置
powershell -ExecutionPolicy Bypass -File .\install.ps1

# 2) 双击 AgentHub.exe
#    首次没有 agents.json 会扫描正在运行的进程，把认得的客户端加成标签；
#    一个都没扫到也会给三条出厂标签（只带进程名），点标签选一次程序即可
# 3) 打开三个客户端，点标签让宿主接上窗口
# 4) 点顶栏「协同」查看连接器状态，可按客户端单独配置；再运行「协同自检」补齐缺失项
```

只想跳过某些步骤时：`install.ps1 -SkipPath`、`-SkipSkill`、`-SkipTrae`；只配置单个 Skill 用 `-SkillTarget Doubao` 或 `-SkillTarget WorkBuddy`。

首次使用建议完成两件事：

1. **校准输入框**：右键标签 →「协同」→「校准输入框」，按提示把鼠标放到对方输入框上。Trae 需先手动选定 Agent 聊天窗口；校准绑定当前窗口，切换窗口或重启宿主后需重新确认。
2. **协同自检**：顶栏「协同」→「协同自检」，逐项检查进程、窗口、Trae MCP 登记和 skill 安装状态。

## 客户端接入方式

| 客户端 | 通道 | 说明 |
|---|---|---|
| Trae CN | MCP（stdio） | `agents_list / msg_send / msg_inbox / msg_mark`，由 AI 自己调用 |
| 豆包 | `--cli` + skill | 安装 `skills\agenthub-bus`，Agent 执行命令收发 |
| WorkBuddy | `--cli` + skill | 同上，另外需开启「允许完全访问」 |

命令行示例：

```powershell
AgentHubMcp.exe --cli agents
AgentHubMcp.exe --cli inbox --agent doubao
AgentHubMcp.exe --cli send --from doubao --to trae --type task --subject "拆页面" --body "需求见附件"
AgentHubMcp.exe --cli mark --agent doubao --id 20261129-101010123-0001 --state done
```

## 常见问题

### 点「配置」后终端一闪而过，什么都没配上

旧版 `install.ps1` 是 UTF-8 无 BOM，Windows PowerShell 5.1 在中文系统下会按 ANSI 读取，中文注释导致语法解析失败，脚本还没执行就退出。当前版本已修复并给脚本加了 BOM，请使用最新 Release 包。

### 豆包 / WorkBuddy 一直显示「Skill · 未安装」

1. 确认客户端至少启动过一次（需要它的用户数据目录已初始化）。
2. 用最新版重新点「配置」：新版会自动补建技能目录，并优先从 `AgentHubMcp.exe` 内嵌资源读取 SKILL.md，不再依赖发布包里是否带 `skills/`。
3. 仍失败时，手动把 `skills\agenthub-bus` 拷到对应目录：
   - 豆包：`%LOCALAPPDATA%\Doubao\User Data\Default\.doubao\agent_mode\workspace\.user_skills\`
   - WorkBuddy：`%USERPROFILE%\.workbuddy\skills\`
4. 安装后重开客户端，让它重新加载 skill。

### 改了 Trae 的 MCP 配置但没生效

Trae 只在启动时读取 `mcp.json`，配置后需要完全退出并重开 Trae。原文件会自动备份为 `mcp.json.bak`。

### 自动投递没有反应

依次检查：协同总开关 → 自动投递总开关 → 对应 Agent 的开关是否开启；Trae 是否已校准当前聊天窗口；WorkBuddy 是否开启「允许完全访问」；宿主进程是否在运行。

## 已知限制

- 仅支持 Windows，且客户端必须是 Electron 窗口（`Chrome_WidgetWin_*`），客户端换框架会失效。
- 依赖「点相对位置 + 粘贴 + 回车」驱动界面，客户端大改版后可能需要重新校准，这是方案本身的天花板。
- 单实例客户端不支持多开，因此一个客户端只挂一个窗口。
- 未签名 exe 首次运行会被 SmartScreen 拦截，选择「仍要运行」即可。

## 安全与隐私

- 本程序会**抢前台、读剪贴板、模拟键盘输入**，只建议在自己机器上驱动自己安装的应用，请勿用于绕过服务条款或批量操控他人账号。
- 总线消息以明文 json 存在本地，不要写入密钥、密码或客户隐私。
- `.gitignore` 已排除 `bus/`、`agents.json`、`*.log` 等运行时状态，这些文件包含真实任务内容，不要提交。

## 项目结构

```
AgentHub.cs             宿主源码（单文件，csc 可编）
AgentHubMcp.cs          MCP / CLI 源码（编译时内嵌 skill）
app.manifest            Windows 清单（DPI 感知 + 管理员可选）
build.ps1               编译两个 exe（会先关掉正在运行的实例）
install.ps1             一键安装（PATH / skill / Trae MCP）
agents.example.json     出厂配置（只有进程名，不含绝对路径）
skills/agenthub-bus/    给豆包 / WorkBuddy 用的 skill 源文件
docs/PROTOCOL.md        消息格式、MCP 工具、CLI 用法、自动投递规则
LICENSE                 MIT
```

编译产物：

```
AgentHub.exe            宿主（窗口托管 + 标签 + 协同中心 + 自动投递）
AgentHubMcp.exe         MCP 服务端 / CLI
```

运行时自动生成（已忽略提交）：

```
agents.json             你的真实配置（客户端路径、校准点等）
bus/                    总线目录（消息 json）
profiles/               多账号档案
wb-archive/             WorkBuddy 会话归档
*.log                   投递与调试日志
```

## 开发与发布

维护者发布新版本的流程：

1. 在源码目录执行 `powershell -ExecutionPolicy Bypass -File .\build.ps1`，产出 `AgentHub.exe` 和 `AgentHubMcp.exe`。
2. 打包以下内容为 zip：
   - `AgentHub.exe`
   - `AgentHubMcp.exe`（已内嵌 SKILL.md）
   - `install.ps1`
   - `agents.example.json`
   - `README.md`
   - `LICENSE`
   - `skills/`（运行时可选，保留便于查看与二次分发）
   - `docs/`
3. 上传到 GitHub Releases，命名 `AgentHub-v<version>-win-x64.zip`。

## 许可

本项目基于 MIT 协议开源，详见 [LICENSE](LICENSE)。
