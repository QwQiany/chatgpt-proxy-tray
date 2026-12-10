# ChatGPT 独立代理托盘工具

Windows 托盘小工具，为微软商店版 ChatGPT/Codex 单独设置本地 HTTP 代理。支持配合 FlClash 的规则模式使用，无需把 `HTTP_PROXY`、`HTTPS_PROXY` 保存为 Windows 用户或系统环境变量。

这是一个独立开发的辅助工具。

## 功能

- 驻留系统托盘，双击查看状态，右键打开操作菜单。
- 登录 Windows 后启动工具，等待本地代理端口就绪，再启动 ChatGPT 并收起到托盘，最长等待三分钟。
- 手动打开代理版 ChatGPT，并通过单实例机制避免重复运行托盘程序。
- 显示 ChatGPT 运行状态、启动时设置的代理、本地端口状态和自启动状态。
- 手动通过代理检测 OpenAI 连接。
- 在托盘菜单中修改本地代理端口，或开启、关闭登录自启动。
- 退出托盘工具时保留 ChatGPT。手动退出 ChatGPT 后不会被工具反复拉起。

## 环境要求

- Windows 10/11，64 位。
- .NET Framework 4.8。
- 当前用户安装的微软商店版 ChatGPT/Codex。程序查找 `OpenAI.Codex` 或 `OpenAI.ChatGPT-Desktop` 包中的 `ChatGPT.exe`。
- FlClash 或其他本地 HTTP 代理。默认地址为 `http://127.0.0.1:7890`，支持在菜单中修改端口。

非微软商店版安装需要修改程序的应用发现逻辑。

## 下载与使用

1. 下载本仓库 ZIP 并解压到有写入权限的文件夹；也可以通过 Git 克隆仓库。
2. 打开 FlClash，确认 HTTP / 混合端口与本工具设置一致。
3. 运行根目录的 `ChatGPTProxyTray.exe`。
4. 在状态窗口或托盘菜单中点击“打开代理版 ChatGPT”。

找不到托盘图标时，展开任务栏右侧的隐藏图标区域。

仓库包含可直接运行的 EXE、对应配置文件和源代码。复制到其他电脑时保留 `ChatGPTProxyTray.exe.config`，也可以复制整个文件夹。安装位置和 Windows 用户名可以不同，工具会查询当前用户注册的商店包位置。

### 登录自启动

在托盘菜单勾选“登录后启动工具并将 GPT 收起到托盘”，并另行开启 FlClash 自启动。工具会在当前用户的“启动”文件夹创建 `ChatGPT代理自启动.lnk`。

登录自启动时先以不激活窗口的方式启动 ChatGPT，再隐藏本次新建进程的主窗口，保留进程及其托盘图标，任务栏不保留这个运行窗口。这里不发送关闭或退出命令。从托盘菜单手动打开时会恢复隐藏窗口；已运行的实例不会因自启动被收起。应用版本可能覆盖初始窗口状态，窗口仍可能短暂闪现。如果原来的 ChatGPT 图标已固定在任务栏，固定的启动图标会继续保留。

复制文件夹到另一台电脑后，需要在那台电脑重新勾选自启动。移动工具文件夹后，也需要取消再重新勾选，以更新快捷方式路径。如果 Windows 任务管理器禁用了该启动项，需要在那里重新启用。

### 已经打开的 ChatGPT

工具会保留已运行的实例。对于未由本工具启动的当前实例，状态显示“无法确认”，不会强制退出或重启 ChatGPT。

完全退出 ChatGPT（包括后台和托盘实例）后，再从本工具打开，工具才会给新的进程设置代理并记录启动身份。

## 状态如何判断

| 状态 | 含义 |
| --- | --- |
| ChatGPT 已运行 | 当前 Windows 会话中发现了匹配的商店版 ChatGPT 进程。 |
| ChatGPT 已在托盘运行 | 本工具记录的主窗口仍属于该进程，且当前已隐藏。 |
| GPT 代理“已设置” | 当前进程的 PID、启动时间、程序路径均匹配工具的启动记录，确认工具在启动时传入了代理变量。 |
| GPT 代理“无法确认” | 当前进程没有匹配的启动记录；工具无法确认其代理环境。 |
| FlClash 端口“可连接” | 本地 TCP 端口正在监听。节点、规则、登录和对话是否可用还需要分别验证。 |
| OpenAI 连接检测 | 通过配置的代理对 `https://auth.openai.com/` 发起不带账户凭据的 HEAD 请求，显示响应或错误。 |

代理状态依据启动记录判断，不是每条请求的实时流量记录。HTTP 302、403 等响应也不保证账户登录或模型对话可用。

## 代理作用范围

程序通过新进程的启动环境设置 `HTTP_PROXY` 和 `HTTPS_PROXY`，变量会由 ChatGPT 的子进程继承。本工具不修改 Windows 用户级、系统级代理环境变量。

如果之前手动设置过全局代理变量，需要自行清除，才能消除这些旧变量对其他应用的影响。状态窗口会提示是否仍检测到全局代理变量。

登录流程中打开的外部浏览器使用它自身与 FlClash 原有的网络设置。具体网络组件是否遵循环境变量，仍取决于应用行为。

## 从源代码构建

Windows PowerShell 中执行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\source\build.ps1
```

脚本使用 Windows 自带的 .NET Framework 64 位 C# 编译器，生成根目录的 `ChatGPTProxyTray.exe`。无需 NuGet 依赖。重新编译前请从托盘菜单退出工具，避免 EXE 被占用。

## 文件说明

| 文件 / 目录 | 用途 |
| --- | --- |
| `ChatGPTProxyTray.exe` | 托盘主程序。 |
| `ChatGPTProxyTray.exe.config` | .NET Framework 运行时与 TLS 配置。 |
| `ChatGPT.ico` | 构建时使用的程序图标。 |
| `source/ChatGPTProxyTray.cs` | C# 源码。 |
| `source/build.ps1` | 构建脚本。 |
| `source/app.manifest` | 普通用户权限、Windows 兼容性和 DPI 清单。 |
| `Start-ChatGPT-Proxy.cmd` | 兼容启动入口，转交托盘工具打开 ChatGPT。 |
| `start-chatgpt-proxy.ps1` | 兼容 PowerShell 入口，支持 `-AutoStart` 和 `-CheckOnly`。 |
| `settings.json` | 本机代理端口设置，由工具生成，已忽略。 |
| `launch-state.json` | 本机启动记录，由工具生成，已忽略。 |
| `logs/` | 本机运行日志，已忽略。 |
| `backup/` | 本机旧版备份，已忽略。 |

## 取消自启动与移除

在托盘菜单取消“登录后启动工具并将 GPT 收起到托盘”，退出托盘工具后即可删除文件夹。也可以手动删除当前用户“启动”文件夹中的 `ChatGPT代理自启动.lnk`。
