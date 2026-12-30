# 跨平台实现与验收

## 目标与基线

2026-11-07：最终目标是 Windows 与 macOS 对齐当前全部已实现功能。先交付可用的 Mac 基础版，再补齐全部行为。产品要求只在 `product-requirements.md` 维护，本文记录技术选择及验证证据，不改变功能语义。

原平台基线为开始迁移时的 Windows 1.0.45（提交 `0f88802`，可用 `git show` 查看原 WinUI 实现）。共用版已取代原 WinUI 工程，后者已从仓库删除；Windows 适配沿用的资源管理器跟踪、文件对话框导航和录制器源码已移入 `Platform/windows`。

## 共用实现

- `Tbox.Core`：继续复用标注命令、撤销/重做、区域映射、拖动控制点、贴图缩放/裁剪、长截图拼接、录屏参数、缓存与设置规则。
- `Tbox.Desktop`：Avalonia 11.3.22 管理的跨平台界面、输入交互、截图会话、贴图窗口、结果窗、菜单、剪贴板、文件选择器和图像渲染。平台代码不得复制这些工作流。
- `Platform/IPlatformServices.cs`：截图原始像素、识别、系统快捷键及特殊桌面窗口行为的边界。冻结画面与长截图区域使用紧密排列的 BGRA 像素，缓存和导出按需编码 PNG；桌面位置使用左上原点的系统桌面单位（Mac 为点、Windows 为物理像素），适配层提供 DIP 换算，输出图像始终使用原始像素坐标。
- `Platform/macos`：macOS 自身提供的 ScreenCaptureKit、Vision、全局快捷键以及跨 Space 浮窗适配。桥接库与主应用同进程，不单独保存整屏图像或识别文字。
- `Platform/windows`：Win32 原始像素捕获、窗口位置与全局快捷键（默认组合见 `ShortcutPolicy`）；系统 OCR 使用 Windows.Media.Ocr，仍要求 MSIX 包身份和已安装语言。共用工程在 Windows 自动选择 Windows TFM，也可在 Mac 以 `-p:TboxWindows=true` 编译检查。
- `tests/Tbox.Core.Tests`、`tests/Tbox.Desktop.Tests`：两平台共用规则和实际渲染测试；系统权限及真实桌面集成另做本机验证。

采用 Avalonia 是为了延续 C# 核心并共用桌面交互。应用和检查项目使用 .NET 10 LTS。Mac Bundle、Swift 桥接、合盖唤醒组件与媒体构建以 macOS 26 为最低部署版本，主程序仅含 arm64 架构。Windows 托管程序集和 MSIX 使用相同的 Windows 11 x64 最低系统版本（build 22000）。

## 平台依赖选择

| 能力 | 共用部分 | 必要的平台适配 |
| --- | --- | --- |
| 主窗口、结果窗、菜单栏/托盘 | Avalonia | 平台窗口惯例 |
| 剪贴板图片/文件/文字、复制、文件选择器 | Avalonia | 使用框架后端；Windows 复制图片由平台层自行发布 `CF_DIB` 与 `PNG`，避开框架写入的单色 `CF_BITMAP` |
| 截图选区、标注、贴图缩放和裁剪 | C# + 既有 Core 规则 | 原始像素捕获、特殊置顶行为 |
| OCR | 请求生命周期、原图、编辑、行号、复制 | macOS Vision；Windows 系统 OCR |
| 长截图 | 稳定帧与双向拼接、预览 | 实时取帧 |
| 录屏 | 状态机、时间、参数、导出工作流 | 屏幕与系统音频捕获、编码器 |
| 文件夹跳转 | 最近可信目录、校验、失败反馈 | Finder / Explorer 与各自标准文件对话框 |

评估过 SharpHook：它可跨平台处理全局键盘事件，但 macOS 需要辅助功能权限。全局快捷键仍用小范围系统注册接口（Windows `RegisterHotKey`、Mac Carbon `RegisterEventHotKey`），不额外监听全部键盘事件。组合键模型、默认值、校验与原生键码在 `Tbox.Core/ShortcutPolicy.cs`；`IPlatformServices.RegisterHotkey/UnregisterHotkey` 按动作逐项注册，录制器只在主窗口内读取按键。macOS 使用独占注册以检测系统报告的独占冲突，Carbon 仍可能接受其他进程以共享方式注册的组合。

## 权限与发布

屏幕捕获缺少授权时只显示说明；仅显式授权按钮可以申请屏幕录制权限，每次运行最多一次。已有图片的 OCR 和贴图不依赖此权限。macOS 使用登录钥匙串中持久的 `Tbox Local Development` 自签代码签名身份，固定 Bundle ID `com.xsddpx.tbox` 和首次选定的安装位置；不使用随二进制变化的 ad hoc 身份，不改变系统根证书信任。私钥不进仓库、不分发。签名探针已验证指定要求为标识符和稳定证书根哈希；本机连续升级后的屏幕权限已验证，见 `macos-permission-upgrade-verification.md`。此签名不等于 Apple Developer ID 或公证。Windows 版本使用持久证书签名 MSIX，并按相同身份覆盖升级。

跨平台代码、编译通过、模拟测试通过、本机实际验收是不同状态，必须分别记录。Intel Mac、混合缩放多屏和 Windows 实机没有证据时标记未验证。

权限升级验收：先从 Finder 或正常应用启动方式打开固定安装位置的 Tbox，再运行 `~/Applications/Tbox.app/Contents/MacOS/Tbox.Desktop --permission-probe`。命令通过仅当前用户可用的命名管道查询已运行应用，由该应用进程检查权限并在内存中取帧；输出只有进程、路径、版本、授权状态和图像尺寸。禁止以直接启动测试进程继承到的终端/Codex 授权代替此结果。每次覆盖升级前后保存探测结果、应用二进制哈希与签名要求，至少比较两个不同构建；探测不会请求或重置授权，不保存屏幕图像。

截图检测在打开遮罩前冻结窗口顺序并排除自身进程；界面元素查询使用 Windows MSAA / macOS AX。Mac 仅在切换元素模式时请求辅助功能权限，拒绝时回退窗口检测。查询在后台进行，丢弃过期结果，不得覆盖手动调整或已有标注；窗口列表与元素边界不写入磁盘。

长截图共用 `ScrollCaptureStitcher` 与稳定帧缓冲；macOS 区域采集通过 ScreenCaptureKit 排除当前应用，Windows 控制窗设置捕获排除并让区域边框穿透鼠标。预览与输出采用同一套 Avalonia 界面。真实连续滚动、音视频录制仍未验收。

录屏新增 `IRegionRecorder` 小型平台边界：Windows 沿用原 `ScreenRegionRecorder`，Mac 以 ScreenCaptureKit 取屏幕/系统输出、AVAssetWriter 编码 H.264。`RecordingOperation` 统一准备、音频降级、暂停计时、取消与文件所有权转移；取消等待原生写入退出，不提前删除母版。回放使用 LibVLCSharp.Avalonia；首次媒体初始化放到后台，关闭按停止、卸载视图、关闭窗口、释放媒体、删除会话的顺序执行。GIF/WebP 在应用临时目录转换，成功后使用目标目录的临时文件原子替换，取消不会破坏用户已有文件。

文件夹跳转通过 `IFolderNavigation` 接入共用模块，跳转栏和全局快捷键独立启停。仅模块和 `FolderJumpHotkeyEnabled` 同时开启时才尝试注册，旧设置缺少此字段时按关闭处理。Windows 沿用原 `ExplorerFolderTracker`、`ExplorerShellViewResolver`、`FileDialogNavigator`，避免重写已验证的活动标签逻辑。Mac 使用辅助功能接口观察 Finder 的选中窗口。窗口未提供目录地址时，从同一窗口的图标或列表视图读取文件 URL，要求父目录一致并与窗口标题相符。分栏视图读取末尾内容栏，跳过文件预览，用上一栏选中项的完整路径核对当前栏项目和标题。空目录可通过上一栏选中项与标题核实。无法核实的目录保留上一次可信记录。系统文件面板可能以宿主应用的辅助功能节点呈现。Tbox 用实际 AppKit 服务控件核实面板来源，仅向该服务进程发送导航按键。确认“前往文件夹”子面板获得焦点并选中完整目标路径后才提交，再检查原面板已显示目标目录。快捷键冲突在对应设置项提示，不影响跳转栏的鼠标操作。

CI 覆盖 Windows/macOS 的核心与共用 UI 测试；CI 测试不代替屏幕授权、真实文件对话框、混合 DPI 和安装升级验收。

## 主要官方依据

- [Avalonia 11 平台支持](https://v11.docs.avaloniaui.net/docs/overview/supported-platforms/)
- [Avalonia 剪贴板 API](https://docs.avaloniaui.net/docs/how-to/clipboard-how-to)
- [Apple ScreenCaptureKit](https://developer.apple.com/documentation/screencapturekit)
- [Apple Vision 文字识别](https://developer.apple.com/documentation/vision/recognizing-text-in-images)
- [Apple AX 元素坐标查询](https://developer.apple.com/documentation/applicationservices/1462077-axuielementcopyelementatposition)
- [Windows OCR 的应用身份要求](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr?view=winrt-26100)
- [SharpHook 平台权限约束](https://sharphook.tolik.io/articles/os-constraints.html)

## Windows 共用版打包与设置升级

`Platform/windows/Package.appxmanifest` 保留原包名、发布者、App ID 和 StartupTask ID，改为共用桌面入口。`package-desktop-windows.ps1` 在 Windows 使用自包含发布与 SDK MakeAppx（不跳过语义校验），检查版本、原生运行库和许可文件，并针对实际发布目录做媒体解码/导出后解包再次检查。正式模式要求显式提供原有证书指纹，签名验证后调用安装脚本；安装脚本校验包身份、已有发布者及签名，再覆盖安装并通过包身份运行离线 OCR、像素裁剪与界面渲染检查。只有通过后才登记最终包和哈希。

CI 的 `-VerifyOnly` 不签名、不导入证书、不安装、不发布完成版；仅保留验证 JSON 报告。默认正式模式不会悄悄降级成未签名包。安装、启动项、屏幕集成与升级保留数据仍需 Windows 实机验证。

`SettingsMigration` 仅在 Windows 正常启动且 `desktop-settings.json` 缺失时尝试导入 `settings.json`。校验有效 JSON 后通过同目录临时文件和不覆盖重命名落盘，保留旧文件原始字节；已有新版设置优先，损坏/无权限的旧配置不删除且返回非致命状态。系统开机启动状态单独读取，不把旧配置字段当作系统授权。

官方机制：[MakeAppx 打包和解包](https://learn.microsoft.com/en-us/windows/msix/package/create-app-package-with-makeappx-tool)、[包身份下运行验证进程](https://learn.microsoft.com/en-us/powershell/module/appx/invoke-commandindesktoppackage?view=windowsserver2025-ps)。

## SSH 互连

登录和设备授权使用[独立的自建服务](../src/Tbox.SshServer/README.md)。构建参数 `TboxSshOrigin` 指定唯一 HTTPS 登录源。默认使用项目的正式登录域名，显式传入空值时登录和组网停用，不接受外部链接指定服务地址。安装包附带独立的 `Tbox.SshNetwork` 用户态组网进程，服务地址和一次性入网凭据经父进程管道传递。只访问本人组网设备的固定 TCP 2222。Headscale 内置 DERP 使用独立区域，关闭公共中继表、自动更新、外部策略和日志上报，公网反代禁止访问管理接口。

- 每个新登录会话最多申请一次两分钟有效的非复用预授权。服务端以 Headscale 返回的用户和预授权记录确定节点，将其与本机产生的独立 SSH 公钥绑定。撤销立即作废设备令牌，组网节点删除失败时继续重试。普通用户设置不保存密码和设备凭据。
- 发起端给已授权目标建立仅回环可用的本地入口，使用专用密钥和固定的目标主机身份。SSH 配置只加入受管的 Include 段，发现同名主机、已有外部 Include 或主机密钥改变时拒绝覆盖。配置冲突时停用本机发起端并提示，接收和撤销独立核验。退出应用时移除受管配置。终端与编辑器使用同一别名。
- 仅正常启动的应用持有 SSH 客户端。关闭主窗口不影响接收，退出时释放。打包验证和独立页面测试不读取本人设备授权。应用不在用户登录桌面前启动服务。
- 新登录默认允许本人已绑定设备连接当前用户。「本机设置」用一个开关控制接收，开启后直接保存，关闭时确认停止。`SshPageClient` 启动时先识别当前用户，完成接收预检和本地授权恢复后才处理排队的登录请求。新登录时只为已识别的用户保存 `LocalAccount` 和首次同步标记 `FirstSync`。预检未通过时不新增接收授权、不启动接收。原用户可保留开启选择或主动关闭，重开 Tbox 后再次预检。发起连接不依赖接收权限。
- 首次同步核对本人账号、节点、设备、平台和当前用户，仅在预检通过且目录中的登录名和主机公钥均为空时发布接收授权。发布后重读目录，确认登录名和本机公钥一致才接收。身份不一致时不覆盖已有授权。旧版未开启且没有首次同步标记的设备无法区分权限不足与主动关闭，升级时保持关闭。停收和退出登录时清除首次同步标记，先在用户专属目录记录停收意愿，系统凭据更新成功后移除该记录。
- Mac 接收端根据受信网络节点和在线授权快照选定唯一允许的设备公钥，逐连接以当前用户身份运行包内签名的 Portable OpenSSH 10.6p2。主机密钥、配置与系统远程登录独立，不开放系统监听或修改已有的 authorized_keys。服务失联时拒绝新连接，保留已有通道。在线时每六秒检查撤销并按设备关闭。本机停收时先取消入站授权和连接，再关闭组网组件的接收开关，未确认的关闭在刷新时重试。
- Windows 每次启动用包内 `Tbox.SshNetwork.exe --check-receive` 预检一次。桌面进程经管道发送用户 SID 和登录名，要求 12 秒内收到 `OK` 且进程正常退出。含空格或中文等不符合 SSH 登录名规则的账户使用 `tbox-user`，授权仍绑定完整 SID。空白、`0`、`root` 和 `Administrator` 不参与映射且禁止接收。新建的 Tbox 私钥归当前用户，保留既有 SSH 文件及权限。
- Windows 预检和实际接收使用同一权限检查。普通权限进程直接处理请求。提权进程优先使用同一用户的普通权限关联令牌，无法使用时从自身令牌派生不含管理权限的临时令牌。接收子进程必须属于同一 SID 和同一桌面会话。父进程在恢复子进程前核验令牌，子进程在读取管道前再次核验。无法确认身份、中等完整性和普通权限时拒绝接收。禁止系统、服务或来宾身份接收，不改变原进程令牌、系统账户权限或用户账户控制设置。
- 每条授权连接单独启动 `--receive`，通过管道传递 SID、登录名、来源公钥和专用主机密钥路径。接收进程验证主机密钥所有者与访问权限，再由 Go SSH 库核验来源签名。命令、交互终端、SFTP 和本机回环转发均在普通权限下运行。每个终端使用独立作业对象，断开时终止关联进程。系统自带 OpenSSH 客户端负责密钥生成和终端连接，无需启用系统 SSH 服务或修改入站防火墙。

### SSH 验收

- 已用 Linux ARM64 无外部网卡虚拟机验证 Headscale 0.29.9 与两个 Tbox 组网进程双向登记、自建中继收发、来源身份核验和移除。另一次使用官方客户端及临时登录模块的容量试验中，一核、192 MiB 下，调优后三轮 1 MiB 强制中继传输峰值为 179.90–181.77 MiB。该组仅余约 10 MiB，未验证线上与 NAV 共存的长期负载。
- 已通过公网 HTTPS、登录、登记、权限保存、真实 OpenSSH 命令和两端撤销。两个隔离的 Mac 客户端各自生成凭据，普通路径和强制自建中继路径各执行两次，测试后在线节点、有效设备和待清理节点均为零。服务组峰值约 172.2 MiB，192 MiB 上限内没有内存耗尽事件。同机两个临时客户端经 GitHub 桌面登录后，用独立的 VS Code 配置和 Remote-SSH 扩展，通过受管别名打开、修改、保存并读回临时文件。未验证两地实机或从应用菜单唤起编辑器的完整路径。
- Windows 权限验收在已登录桌面的普通用户和提权用户下分别进行。在 `src/Tbox.SshNetwork` 运行 `go test -mod=readonly -v -count=1 -run '^TestWindows(Account|Command|Receiver.*)$' .`，检查预检拒绝错误身份、提权进程无法直接接收、命令保持原用户和桌面会话、SFTP 无法读取仅管理员可读的临时文件、断开后子进程退出。提权桌面另验无关联令牌时的权限收缩。跳过的项目单独记录。

## 本地开发与打包

在仓库根目录运行命令。使用 `global.json` 固定的 .NET 10 SDK、Python 3 和 `src/Tbox.SshNetwork/go.mod` 指定的 Go 工具链。交付安装包自带 .NET 10 运行时。Mac 首次构建会用 Xcode 命令行工具从已校验的固定版本源码编译 OpenSSH 及其静态 OpenSSL 依赖。可提前运行 `bash scripts/prepare-macos-openssh.sh`。接收端只使用应用同目录中的三个可执行文件，不查找外部命令。

```sh
dotnet test tests/Tbox.Core.Tests/Tbox.Core.Tests.csproj -c Release
dotnet test tests/Tbox.Desktop.Tests/Tbox.Desktop.Tests.csproj -c Release
python3 -m unittest discover -s tests/release -v
```

运行桌面测试时设置 `TBOX_UI_PREVIEWS=<目录>` 可导出真实控件的渲染预览。`tests/Tbox.FolderSmoke` 和 `tests/Tbox.MediaSmoke` 分别用于 Windows 文件对话框集成检查与媒体解码、导出检查。构建及验证的中间产物放在 Git 忽略的 `TEMP/`。

### macOS

需要 Apple Command Line Tools、`make` 和 `pkg-config`（`brew install pkgconf`）。首次构建会校验并下载固定版本的媒体源码，构建 FFmpeg 与 libwebp 并准备 VLC 回放插件。后续构建复用 `TEMP/` 中的媒体依赖。SDK 不在 PATH 时可设置 `TBOX_DOTNET=/完整路径/dotnet`。

```bash
bash scripts/setup-macos-signing.sh   # 仅全新项目首次生成证书；换机/重装应导入已备份的持久 .p12，勿重新生成
bash scripts/build-macos.sh osx-arm64
bash scripts/package-macos.sh osx-arm64
bash scripts/install-macos.sh
```

`scripts/build-macos.sh` 会在构建前校验本机登录钥匙串中 `Tbox Local Development` 的 SHA-1 指纹与项目统一发布证书（`4B2D4179C2B2ACA858E1C69D94511DCB41A97E9C`，加密 `.p12` 备份位于私有仓库 `xsddpx/ME` 的 `密钥/tbox-macos-signing/`，详见 [自动发布说明](automatic-releases.md)）一致，防止本机构建与 GitHub Release 使用不同证书导致 macOS 隐私权限（屏幕录制、辅助功能）在覆盖升级后失效。

构建产物为 `TEMP/build.noindex/osx-arm64/Tbox.app`。打包脚本运行测试、构建、签名和验签，启动应用验证离线 OCR 与像素裁剪，再在 `artifacts/` 生成 ZIP 并登记哈希。安装脚本发现单份已有 Tbox 时沿用原路径，全新安装默认使用 `~/Applications/Tbox.app`。若系统和用户 Applications 目录各有一份，使用 `bash scripts/install-macos.sh --destination /Applications/Tbox.app`（或明确指定用户目录中的副本）选择要升级的实例。脚本先显示目标路径，覆盖前检查同一签名身份。升级后的权限检查见 [权限升级验证](macos-permission-upgrade-verification.md)。

在装有正式版的 Mac 上，交互验收从固定安装位置启动。同一标识符的临时应用副本可能被系统记为登录项或合盖组件的来源。测试结束后只清理本轮副本，检查登录项、实际进程路径和合盖服务。若 `launchctl print system/com.xsddpx.tbox.lid-sleep` 持续报告启动失败，先核对签名和路径。经用户同意，先另存临时素材，再在系统设置的登录项中关闭并重新开启 Tbox 后台活动，重新打开已安装的应用。分别核对开关、`pmset -g` 的 `SleepDisabled` 和恢复记录。旧版服务仍在正常运行时无需重置授权。

媒体检查使用合成视频。准备好媒体运行库后运行以下命令。

```sh
dotnet run --project tests/Tbox.MediaSmoke/Tbox.MediaSmoke.csproj -c Release -- assets/media-test/fixture.mp4 TEMP/media-smoke TEMP/media-runtime/FFmpeg/bin/ffmpeg TEMP/media-runtime/VLC
```

### Windows

需要 Windows 11 x64 与 Windows SDK 10.0.26100。将 CI 的 `windows-media-runtime` 产物解压到 `TEMP/media-runtime/windows` 并运行 `python scripts/verify-windows-media.py` 校验。也可在 Linux 上通过 `bash scripts/prepare-windows-media.sh` 从固定源码构建。Windows 上默认选择 Windows 目标。在 Mac 上准备好同一套 Windows 媒体依赖后，可用 `dotnet build src/Tbox.Desktop/Tbox.Desktop.csproj -c Release -p:TboxWindows=true` 检查 Windows 目标编译。

```powershell
# 验证版本、运行库、媒体导出及 MSIX 结构
.\scripts\package-desktop-windows.ps1 -VerifyOnly

# 复用已有持久证书签名、安装并验证
.\scripts\package-desktop-windows.ps1 -CertificateThumbprint '<证书指纹>'

# 安装受信任的签名包，可用 -DependencyPath 提供 VCLibs 框架包
.\scripts\install-desktop-windows.ps1 -PackagePath '.\artifacts\Tbox_<版本>_win-x64.msix'

# 标准文件对话框集成检查在 GitHub 托管 Windows runner 上执行
.\scripts\test-windows-folders.ps1

# 使用合成视频验证解码和导出
dotnet run --project tests/Tbox.MediaSmoke/Tbox.MediaSmoke.csproj -c Release -- assets/media-test/fixture.mp4 TEMP/media-smoke TEMP/media-runtime/windows/bin/ffmpeg.exe
```

首次安装需要信任证书时，按 [安装与权限说明](releases/INSTALL.md#windows) 处理。

### 正式发布

同步更新项目文件、Windows 包清单与 macOS Info.plist 的版本号，每个交付包使用从未打包过的新版本。代码合入主分支后，通过推送版本标签或手动运行发布工作流触发双平台构建、签名和验收。具体流程见 [自动发布](automatic-releases.md)，包的打包时间和 SHA-256 见 [发布历史](release-history.md)。
