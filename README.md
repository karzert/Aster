# Aster

**Windows 11 上的原生 SSH 终端管理器**

在 SSH 终端运行 **rz** 上传或 **sz 文件名** 下载，支持批量传输。服务器需安装 lrzsz。

Aster 把本地命令行、远程服务器和文件传输放在同一个工作区。用标签切换主机，左右分屏对照日志，直接从已连接的会话打开 SFTP 或建立端口转发。界面使用 C# 和 WinUI 3，终端由原生 TermControl 渲染。

[下载正式版](https://github.com/karzert/Aster/releases/latest) · [使用说明](docs/使用说明.md) · [发布流程](docs/发布流程.md) · [反馈问题](https://github.com/karzert/Aster/issues)

![Aster 的 SSH 终端与日志着色](docs/screenshots-aster/resume.jpg)

## 快速开始

**从旧版迁移**　使用 MSI 安装的用户，请先备份配置、退出 Aster，在 Windows 的“已安装的应用”中卸载旧版，再手动运行一次 EXE 安装包。已卸载可直接安装。保留原 Windows 账户下的 Aster 数据目录，后续可在应用内在线更新。

1. 在 Windows 11 x64 上安装 **Aster-Setup-x64.exe**，可选择安装目录和桌面快捷方式。也可完整解压 **Aster-win-x64.zip**，运行其中的 Aster.exe。程序随附所需运行库。
2. 按 **Ctrl+Shift+T**，选择本地终端，或输入 <code>user@host:22</code> 临时登录。按 **Ctrl+Shift+M** 保存常用主机、选择认证方式或导入 OpenSSH 配置。
3. 第一次连接先通过可信渠道核对主机指纹。已保存的主机可以选择登录成功后加密保存密码。修改服务器密码后，按提示验证并更新本地记录。

## 常用功能

| 场景 | 支持内容 |
| --- | --- |
| 管理连接 | SSH 分组、收藏与搜索，密码、私钥、Agent 和交互式认证，跳板机 |
| 对照多个环境 | 可拖动排序的横向标签、多层分屏、工作区恢复。启动时只连接选中的会话标签，其他标签首次切换时连接 |
| 排查故障 | 八套终端配色、SSH 提示符与日志着色。历史默认 10 万行，最多 100 万行 |
| 传输与转发 | SFTP 文件与目录上传下载、单文件暂停续传、本地转发、远程转发和 SOCKS |
| 恢复工作 | 意外断线后切回标签尝试重连一次，保留滚动历史。新会话不会重放旧命令 |

| 新建会话 | 终端设置 |
| --- | --- |
| ![新建会话](docs/screenshots-aster/home.jpg) | ![终端设置](docs/screenshots-aster/options.jpg) |

## 更新与数据安全

按 **Ctrl+Shift+S**，打开 **关于 → 检查更新**。阅读说明，下载并验证安装包，然后确认是否退出安装。正式版只接收正式更新。已安装 1.4.1 至 1.5.1 的用户可通过此入口升级到 1.5.2。不会后台静默安装。

- 配置保存在当前 Windows 用户的本地应用数据目录下。凭据使用 Windows DPAPI 加密，配置备份不含密码和私钥。升级前建议先备份配置。
- 应用内更新会核验发布者的独立签名、文件大小和 SHA-256。首次安装请使用本仓库 Releases 并核对 SHA256SUMS.txt。
- 当前正式版为 **1.5.2**。应用和安装器暂无 Authenticode 签名，已验证文件占用中断升级时恢复旧版。全新系统安装、断电恢复、多显示器缩放和长时间运行仍待验证。部署前建议先备份配置。
- 反馈问题时，请移除日志、截图和配置中的密码、密钥及真实主机信息。

## 从源码构建

在 Windows 11 x64 上安装 .NET 10 SDK 和 PowerShell 7，使用可访问 NuGet 的环境。从解压后的工程根目录运行以下命令。建议使用新的输出目录，避免残留文件被打入安装包。

```powershell
pwsh -File .\Build.ps1 -Installer
```

省略 `-Installer` 仅生成自包含应用。构建优先使用 .tools/sdk10 和 NuGet 锁文件。打包需要 [Inno Setup](https://jrsoftware.org/isdl.php) 7.1.1 x64，使用默认安装目录、.tools/inno7 或将 ISCC.exe 加入 PATH。简体中文语言文件随编译器提供。安装向导和卸载器均为原生 x64，直接处理程序文件。构建不包含签名，发布时另行生成应用内更新签名。

## 测试

分别检查更新、快捷键和历史缓存可执行下列命令。

```powershell
dotnet build Tests -c Release
dotnet Tests/bin/Release/net10.0/Tests.dll --updates
dotnet Tests/bin/Release/net10.0/Tests.dll --shortcuts
dotnet Tests/bin/Release/net10.0/Tests.dll --history
```

完整回环测试需在获准的隔离环境运行。测试使用 Python 3.14、AsyncSSH 2.24.2 和 bcrypt 5.1.0。建议在独立 Python 虚拟环境安装依赖。

```powershell
python -m pip install asyncssh==2.24.2 bcrypt==5.1.0
pwsh -File .\Build.ps1 -Test
```

测试脚本临时在 127.0.0.1 上开启两个随机端口，生成一次性密钥、口令和当前用户专用的随机 Agent 管道，结束时关闭服务并清理临时目录。无需提供真实服务器或账户。`Tests\Install.ps1` 会实际更改安装状态，未纳入默认测试。`Tests\DesktopChecks.cs` 仅在显式启用 `DesktopChecks` 时编译。

## 源码结构与依赖

| 位置 | 内容 |
|---|---|
| `Aster` | WinUI 窗口、标签和终端、Views、Services、Models、图标、NuGet 锁文件及第三方声明 |
| `Vendor` | Tmds.Ssh 0.90.1 源码归档、兼容修订、项目文件与许可 |
| `Packaging` | 当前用户原生 x64 EXE 安装向导和更新发布脚本 |
| `Tests` | 服务测试、临时 SSH 服务、Agent 测试端与独立桌面检查代码 |
| `docs` | 使用说明、界面截图和版本发布流程 |

构建使用 .NET SDK 10.0.405、.NET 运行时 10.0.16、Microsoft.WindowsAppSDK.WinUI 2.7.2、Windows SDK 引用 10.0.26100.86、BuildTools 10.0.28000.3231。原生终端控件由 XamlToolkit.WinUI.Terminal 0.3.0-alpha 提供，属于预发布依赖。本地 shell 走 ConPTY。SSH 使用 Tmds.Ssh 及 BouncyCastle.Cryptography 2.7.0，通过原生终端连接接口收发数据，PTY、SFTP、转发共享已校验的连接。凭据用当前 Windows 用户的 DPAPI 保护。

Tmds.Ssh 原始归档对应提交 `e05c57ace917709f51ef9387d10d39eefc5305a2`。构建时用 [UserAuthContext.cs](Vendor/UserAuthContext.cs) 处理认证阶段收到的 SSH_MSG_IGNORE，修复隔离环境中的互操作问题。另用 Vendor/SshSession.Authentication.cs 接入 [InteractiveCredential.cs](Vendor/InteractiveCredential.cs) 的 [RFC 4256](https://www.rfc-editor.org/rfc/rfc4256.html) 交互认证，以及 [KnownHostCheck.cs](Vendor/KnownHostCheck.cs) 的附加只读校验。第三方声明见 [NOTICE.txt](Aster/NOTICE.txt)。
