# AgentHub · 本机多 Agent 工作台

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
![Platform: Windows](https://img.shields.io/badge/Platform-Windows-0078D6)

把 **豆包 / Trae CN / WorkBuddy** 三个桌面客户端托管进一个窗口，用标签切换。

## 界面预览

<!-- 把截图放到 docs/images/main.png 后，取消下面这行注释即可显示 -->
<!-- ![AgentHub 主界面](docs/images/main.png) -->

## 核心特性

- **窗口托管**：用 owned-window 把三个 Electron 客户端挂到自己的窗口下方，标签切换；关窗只是隐藏，进程仍在，宿主可以重新接回来。
- **启动与关闭客户端**：点标签即可启动客户端；在设置里可以打开「启动时自动拉起全部 Agent」。
- **多账号**：同一客户端可以建多份账号档案（独立数据目录），各自占一个标签，切号不丢记录。
- **进程退出清理**：只关闭能够确认由宿主启动或派生的客户端进程，按 PID、启动时间和 exe 校验；移除标签或重启宿主不会丢失尚未退出的进程记录，用户事先打开的单实例客户端不会被误关。

## 工作原理

宿主启动后用 Win32 owned-window 把客户端窗口挂到自己的面板上，标签切换时只显示当前客户端的窗口。

## 环境要求

- Windows 10 / 11（.NET Framework 4.8，系统自带，无需安装 SDK）
- 已安装并登录至少一个客户端：豆包、Trae CN、WorkBuddy（安装路径不限）

## 安装

仓库只提交源码（`.gitignore` 排除了编译产物），拿到 exe 有两种方式，任选其一。

### 方式一：下载 Release 包

从 [Releases](https://github.com/rookiebug1216/AgentHub/releases) 下载 `AgentHub-*.zip`，解压到任意目录，然后执行下方「快速开始」的 1~3 步。

### 方式二：从源码编译

```powershell
git clone https://github.com/rookiebug1216/AgentHub.git
cd AgentHub
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

> `build.ps1` 编译前会自动关掉正在运行的 `AgentHub.exe`，避免文件被占用；编译前请保存好当前对话。

## 快速开始

```powershell
# 1) 安装：把程序目录写进用户 PATH
powershell -ExecutionPolicy Bypass -File .\install.ps1

# 2) 双击 AgentHub.exe
#    首次没有 agents.json 会扫描正在运行的进程，把认得的客户端加成标签；
#    一个都没扫到也会给三条出厂标签（只带进程名），点标签选一次程序即可
# 3) 打开客户端，点标签让宿主接上窗口
```

不想加 PATH 时用 `install.ps1 -SkipPath`。

## 常见问题

### 点「配置」后终端一闪而过，什么都没配上

旧版 `install.ps1` 是 UTF-8 无 BOM，Windows PowerShell 5.1 在中文系统下会按 ANSI 读取，中文注释导致语法解析失败，脚本还没执行就退出。当前版本已修复并给脚本加了 BOM，请使用最新 Release 包。

## 已知限制

- 仅支持 Windows；自动窗口匹配主要针对 Electron / Chromium 客户端，其他框架可手动选窗。
- 单实例客户端如果把启动请求转交给用户事先打开的旧进程，宿主不会把这个旧进程当作自己拉起的进程强制关闭。
- 未签名 exe 首次运行会被 SmartScreen 拦截，选择「仍要运行」即可。

## 安全与隐私

- 本程序会**切换前台窗口**，只建议在自己机器上托管自己安装的应用。
- `.gitignore` 已排除 `agents.json`、`*.log` 等运行时状态，这些文件包含本机真实路径，不要提交。

## 项目结构

```
AgentHub.cs             宿主窗口、配置、标签栏、窗口托管与进程归属
app.manifest            Windows 清单（DPI 感知 + 管理员可选）
build.ps1               编译 AgentHub.exe（会先关掉正在运行的实例）
install.ps1             一键安装（PATH）
agents.example.json     出厂配置（只有进程名，不含绝对路径）
LICENSE                 MIT
```

编译产物：

```
AgentHub.exe            宿主（窗口托管 + 标签 + 启动/关闭客户端）
```

运行时自动生成（已忽略提交）：

```
agents.json             你的真实配置（客户端路径等）
profiles/               多账号档案
wb-archive/             WorkBuddy 会话归档
*.log                   调试日志
```

## 许可

本项目基于 MIT 协议开源，详见 [LICENSE](LICENSE)。
