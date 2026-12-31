# 跨平台逐项验收表

最新公开安装包见 [GitHub Releases](https://github.com/xsddpx/Tbox/releases/latest)。

## 在 Mac 上用 UTM 验证 Windows

在 Mac 上可启动 UTM 中的 Windows 11 测试虚拟机，安装对应版本的签名 MSIX，在虚拟机桌面验证 Tbox 的实际交互。可以将已核对 SHA-256 的 MSIX 放入 ISO，再挂载到 UTM 光驱，从虚拟机内运行安装。测试快捷键时先让虚拟机接收键盘输入，再把另一个 Windows 应用切到前台，按实际组合键，观察 Tbox 选区或主窗口是否出现。需要验证全屏时，在虚拟机内让目标应用进入全屏，然后重复操作。

记录安装版本、Windows 版本和架构、测试组合键以及实际结果。分别记录 UTM 安装版验收与 GitHub Windows CI 的结果。

2026-11-24：在 UTM Windows 11 上覆盖安装 1.1.156.0 x64 MSIX。资源管理器进入 F11 全屏后，`Ctrl+Shift+1` 显示选区，`Esc` 退出并回到全屏窗口，`Ctrl+Shift+~` 随后呼出 Tbox 主界面。普通桌面也通过呼出快捷键。

## 2026-12-31 九个面板与浏览器保存窗口

### 1.1.227 候选版

- Windows 本地 Release 通过 318 项核心测试和 597 项桌面测试。4 项 Mac 专属接收端测试在 Windows 跳过。发布脚本 51 项中通过 49 项，2 项因平台跳过。两平台的版本与发布说明预检通过。
- 使用测试素材渲染[截图首页](images/desktop-capture.png)、[最小窗口](images/desktop-quick-compact.png)、[暂存台](images/desktop-shelf.png)、[多选](images/desktop-shelf-grid.png)、[缩放](images/desktop-quick-resize.png)、[转换](images/desktop-video.png)、[速览](images/desktop-quick-look.png)、[翻译](images/desktop-translation.png)与[设置](images/desktop-settings.png)。用控件输入测试检查鼠标切换、方向键、设置遮罩、焦点与选区恢复、键帽直达、旧收藏兼容及隐藏后重新打开。
- 独立 Windows 桌面中启动候选程序的真实主窗，依次进入九个面板，用测试图片验证缩放及设置返回。加载隔离的模型配置并完成离线翻译，外部服务调用为零。
- Chrome 下载只使用新建的隔离桌面、专用配置和本地生成的测试文件。测试提供该桌面的对话框句柄，用实际跟随逻辑显示跳转栏。初测第 4 次在显示跳转栏前已出现超时，随后读取文件名和关闭失败。读取超时不足以证明文件名曾被修改。其后分批对照，开启跳转栏完成 36 次，未启动跳转栏完成 32 次。两组各一半保存、一半取消。验证文件名和焦点、对话框移动、实际保存内容、取消后无文件，以及开启时跟随和关闭撤栏。对照未复现持续无响应，无法认定原始故障的唯一原因。尚需正常使用中的长期观察和混合缩放跨屏验收。

## 2026-12-30 自定义快捷栏与工具目录

### 1.1.226 正式版覆盖升级（2026-12-31 发布）

- [快捷栏和工具目录 #197](https://github.com/xsddpx/Tbox/pull/197) 已合并至 `58e7df0`，合并后的文件与通过测试的分支完全一致。[主线检查](https://github.com/xsddpx/Tbox/actions/runs/52764501378)在 Windows 和 macOS 各通过 314 项核心、585 项桌面测试。Windows 另跳过 4 项 Mac 专用测试。发布脚本回归在 Mac 上通过 51 项，在 Windows 上通过 49 项并跳过 2 项 Swift 测试。SSH 服务通过 33 项。
- [正式发布](https://github.com/xsddpx/Tbox/actions/runs/52776803672)已完成双平台签名和运行验证。Windows 测试机额外验证截图和录屏。Mac 测试机在 Apple Silicon 上启动签名应用，验证文字识别、像素裁剪、暂存台、快捷栏、工具搜索、图片预览和媒体导出。个人 Mac 覆盖升级与权限保留仍待实机验收。
- Windows 11 专业版 24H2 本机正常退出 1.1.225.0，覆盖安装 1.1.226.0。应用身份和证书不变，原有快捷方式和顺序全部保留。安装后以应用身份自检，验证文字识别、像素裁剪与快捷导航。800 × 600 的主窗、工具列表和缩放预览与验收包的渲染结果一致。主程序和网络辅助程序重启后正常驻留。本机未录制桌面。
- 匿名访问[最新版](https://github.com/xsddpx/Tbox/releases/latest)进入 [v1.1.226](https://github.com/xsddpx/Tbox/releases/tag/v1.1.226)，公开附件仅含两个安装包。在 Windows 上运行 Tbox 更新客户端，分别以两种平台标识从 1.1.225 检查并下载，1.1.226 不再提示升级。同一份公开元数据下，1.1.218 至 1.1.225 的各版本均可选中 1.1.226。两个安装包的大小与公开元数据一致，SHA-256 与公开元数据、发布正文及[打包记录 #198](https://github.com/xsddpx/Tbox/pull/198)相符。公开的 MSIX 与本机安装时所用的文件逐字节相同，主程序、桌面与核心程序集、网络辅助程序的摘要也逐一匹配。Mac ZIP 通过路径、完整性、应用身份、版本、Apple Silicon 架构和合盖组件检查。安装说明、证书和第三方源码链接均可访问。

### 1.1.225 Windows 签名验收包

- [Windows 安装作业](https://github.com/xsddpx/Tbox/actions/runs/52758093782/job/163292782311)对 `a1188fd` 生成的 MSIX 完成签名、安装和启动验证。核心测试通过 314 项，桌面测试通过 585 项，另有 4 项仅在 Mac 运行。安装后验证截图、录屏、文字识别、像素裁剪、暂存台和快捷导航。打包时间和摘要见[开发包记录](release-history.md#windows-共用桌面开发包)。
- Windows 11 专业版 24H2 本机正常退出 1.1.224.0 后覆盖安装 1.1.225.0。安装包沿用原证书和应用身份。安装前后核对全部已存快捷方式及顺序，查看测试图片下的主窗、全部工具与图片缩放页。安装自检通过文字识别、像素裁剪、界面渲染、暂存台和快捷导航。本机未录制用户桌面。主程序、桌面与核心程序集、网络辅助程序逐一与包内文件比对，重启后两个进程正常驻留。
- 本地回归覆盖无配置、清空星标、拖动排序和取消、窄窗溢出、后台任务切换及旧名称搜索。[主窗](https://github.com/xsddpx/Tbox/blob/v1.1.226/docs/images/desktop-shelf.png)、[工具目录](https://github.com/xsddpx/Tbox/blob/v1.1.226/docs/images/desktop-shelf-tools.png)、[更多操作](https://github.com/xsddpx/Tbox/blob/v1.1.226/docs/images/desktop-shelf-actions.png)和[全部素材](https://github.com/xsddpx/Tbox/blob/v1.1.226/docs/images/desktop-shelf-grid.png)使用测试素材和示例收藏。

## 2026-12-30 常用直达与原位搜索

### 1.1.224 正式版覆盖升级

- [常用直达 #195](https://github.com/xsddpx/Tbox/pull/195) 合入后，[主线检查](https://github.com/xsddpx/Tbox/actions/runs/52725642604)通过。Windows 和 macOS 各通过 314 项核心、582 项桌面测试。Windows 另跳过 4 项 Mac 专用用例。发布脚本在 Mac 上通过 51 项，在 Windows 上通过 49 项并跳过 2 项 Swift 测试。SSH 服务通过 33 项。
- 使用共用桌面控件模拟鼠标和键盘输入，核对[暂存台](https://github.com/xsddpx/Tbox/blob/v1.1.224/docs/images/desktop-shelf.png)和[最小窗口](https://github.com/xsddpx/Tbox/blob/v1.1.224/docs/images/desktop-quick-compact.png)的顶部入口、收藏增删及任务去重。关闭[工具搜索](https://github.com/xsddpx/Tbox/blob/v1.1.224/docs/images/desktop-shelf-tools.png)后恢复输入选区，点击外部不触发下层按钮。切换工作区后保留网格选择、翻译原文、缩放参数和所选图片。验证[小批量预览](https://github.com/xsddpx/Tbox/blob/v1.1.224/docs/images/desktop-quick-resize.png)与列表切换、移除、源文件丢失后的错误展示和其他图片的成功输出。
- [正式发布作业](https://github.com/xsddpx/Tbox/actions/runs/52726750067)完成两端签名和运行验证。Windows 作业额外验证截图与录屏。Mac 作业在 Apple Silicon 托管环境运行签名应用，验证文字识别、裁剪、暂存台、工具搜索及图片预览。未在个人 Mac 上实测覆盖升级、已有授权或触控板。
- Windows 11 专业版 24H2 本机通过正常退出流程，从 1.1.223.0 覆盖安装至 1.1.224.0。签名证书和应用身份保持不变。以包身份运行自检，查看 800 × 600 的主窗、搜索和缩放页面截图，核对导航、文字识别、像素裁剪及预览。重新启动后主程序和网络辅助进程正常驻留。本机未额外录制桌面。
- 匿名访问[最新版](https://github.com/xsddpx/Tbox/releases/latest)时指向 [v1.1.224](https://github.com/xsddpx/Tbox/releases/tag/v1.1.224)，附件仅有两个安装包。使用产品更新客户端分别按两种平台从 1.1.223 检查，选中 1.1.224，当前版不再提示升级。以同一份公开元数据复验 1.1.218 至 1.1.223 的版本选择。两个匿名下载文件的大小、摘要与元数据相符，SHA-256 同时匹配发布正文和[打包记录 #196](https://github.com/xsddpx/Tbox/pull/196)。本机安装使用的 MSIX 与公开包哈希一致，另逐一核对主程序、桌面与核心程序集、网络辅助程序。Mac ZIP 通过完整性、应用身份、版本、路径和合盖组件检查。安装说明、证书和第三方源码链接均可访问。

## 2026-12-30 浮动暂存台、统一深色界面与新版图标

### 1.1.223 正式版覆盖升级

- [双卡与小屏修复 #192](https://github.com/xsddpx/Tbox/pull/192) 和 [Mac 合盖修复 #193](https://github.com/xsddpx/Tbox/pull/193) 合入后，[主线检查](https://github.com/xsddpx/Tbox/actions/runs/52657619309)通过。Mac 和 Windows 各通过 314 项核心、574 项桌面、51 项发布测试。Windows 另跳过 4 项 Mac 专用用例。SSH 服务 33 项通过。
- [正式发布](https://github.com/xsddpx/Tbox/actions/runs/52659259504)完成签名和安装验证。从 1.1.218 至 1.1.222 的更新器测试均选中 [1.1.223](https://github.com/xsddpx/Tbox/releases/tag/v1.1.223)，当前版不再提示升级。匿名下载的 ZIP 和 MSIX 与发布说明及[打包记录 #194](https://github.com/xsddpx/Tbox/pull/194)的 SHA-256 一致。核验 Windows 包身份、签名证书、708 个文件和 5,105 个数据块。
- macOS 27.2.1 上从 1.1.222 原位升级。安装文件与公开 ZIP 逐一比对一致，沿用签名、开机启动和屏幕权限。实际取帧 3024 × 1964，设置中检查更新显示已是最新版本。退出前另存临时标注，重启后通过「添加素材」恢复图片和视频，核对文件顺序及当前卡片。PNG 保留合成画面，无法恢复上次会话的编辑历史。
- Mac 顶部「截图」可启动框选。左下角松手后，标注、贴图、识别、保存、复制和取消均可见，「复制」可用。空格隐藏后显示恢复提示，再按空格恢复工具栏。安装版的隔离测试通过取帧、离线文字识别、像素裁剪、贴图缩放及工具栏上下摆放。截图与贴图已启用，未接管 `⌘⇧3`。快捷键页未报告冲突，另一个进程无法独占登记 `⌘⇧1` 和 `⌘⇧2`。向窗口定向发送 `⌘⇧1` 未唤出选区，实体键盘触发仍待验证。
- UTM Windows 11 ARM64 上从 1.1.222.0 升级到 1.1.223.0 x64，安装镜像中的 MSIX 与公开包逐字节一致。800 × 600 下让资源管理器进入 F11 全屏，按 `Ctrl+Shift+1` 在左下框选 270 × 432。空格隐藏工具栏后，拖动右下角调整到 233 × 450，工具栏自动复显并上翻，尺寸标签移到选区右侧。画红框后点浅绿「复制」，在暂存台和 `Ctrl+Shift+2` 贴图中均看到相同标注。空格预览显示整张竖图，底栏完整位于任务栏上方。未测实体 Windows 电脑。

### 1.1.222 发布与复测

- [PR #190](https://github.com/xsddpx/Tbox/pull/190) 与[合并后的主线](https://github.com/xsddpx/Tbox/actions/runs/52592883384)双平台检查均通过。两端各通过 314 项核心和 553 项桌面测试，另有 4 项 Mac 专用用例在 Windows 跳过、在 Mac 执行。SSH 服务 33 项通过。
- [发布任务](https://github.com/xsddpx/Tbox/actions/runs/52592978074)完成双平台签名和包验证。更新器从 1.1.218 至 1.1.221 均能选出 [1.1.222](https://github.com/xsddpx/Tbox/releases/tag/v1.1.222)，当前版不再提示更新。匿名下载两份安装包，与发布说明和[打包记录 #191](https://github.com/xsddpx/Tbox/pull/191)的 SHA-256 一致。Mac 从 1.1.219 原路径覆盖升级到公开 ZIP，安装目录逐文件比对一致，沿用原签名和屏幕权限，取帧 3024 × 1964。
- UTM Windows 11 测试机从 1.1.210.0 升级到 1.1.222.0 x64，安装用的 MSIX 与公开下载逐字节一致。800 × 600 下在资源管理器全屏按 `Ctrl+Shift+1`，松手显示浅绿「复制」，空格隐藏后调整右下角，工具栏自动恢复并上翻。另框选 314 × 150 并画红框，点「复制」后在暂存台和「全部工具 → 贴出剪贴板」看到相同标注。方向键切换、空格预览正常。发现上翻时选区尺寸被遮住，普通图片预览底栏可能伸到任务栏后方。

### Mac 合盖后台组件恢复

- macOS 27.2.1 上，合盖后台项显示已开启，但系统引用的旧登记无法启动，每 10 秒重试一次。合盖开关关闭时，`SleepDisabled` 仍为 1，Tbox 的恢复记录存在。只在系统设置中关闭再开启 Tbox 后台活动，确认从已安装的 1.1.222 启动组件，禁睡值回到 0，恢复记录消失。更改后台活动期间主程序退出，操作前应另存临时素材。
- 重新打开已安装的 1.1.222，在保持唤醒、屏幕常亮均开启的条件下依次开启、关闭、开启合盖唤醒。开关、设置文件、恢复记录和 `SleepDisabled` 同步变化，禁睡值为 `0 → 1 → 0 → 1`。未验证物理合盖。
- 1.1.223 模拟组件断连、超时、拒绝、授权等待、重复激活、取消和带恢复记录的异常启动，确认外部禁睡限制不会因重新激活被清除。核对 680、800、1280 宽度下的修复与取消入口。
- 在已安装的 1.1.222 上，合盖开关和恢复记录仍在时，发现系统禁睡值变为 0。未确认变更来源。保持唤醒页仍显示「合盖不睡眠」。用合盖开关关闭再开启后，禁睡值恢复为 1。
- 1.1.223 的页面测试使用模拟电源状态和实际计时器。页面保持在前台，依次切到允许睡眠、读取未知、禁止睡眠，约 3 秒内同步显示，平台只收到启动时的原始请求。切换页面、隐藏主窗后停止检查。另验手动重试、取消和单独调整屏幕常亮。
- 在隔离的原生接口上模拟等待批准、获准后断连、明确拒绝和重试成功。模拟系统允许睡眠或状态未知，单独切换屏幕常亮 150 次，合盖写入次数未变。手动重试只新增一次写入。并发提交 100 次合盖请求，原生接口未收到重叠写入。
- 实测 1.1.222 正常退出、1.1.223 启动，`pmset -g` 的 `SleepDisabled` 依次为 `1 → 0 → 1`，恢复记录随之消失并重建。系统继续运行 1.1.222 的合盖后台组件。再从 1.1.223 的「保持唤醒」页单独关闭、开启合盖，开关、偏好、恢复记录与系统值再次同步为 `1 → 0 → 1`。总开关和屏幕常亮保持开启，`pmset -g assertions` 显示两项空闲防睡眠声明均保留。未实测物理合盖或系统重启。

### 1.1.223 双卡横滑与小屏回归

- 在 800 宽的暂存台放入两张图片。修复前向右输入 10 个逻辑单位，主卡右移 10，邻卡反向移动 70。连续右滑到头再松手，原主卡会从右侧跳回左侧。修复后第一次位移均为向右 10，邻卡淡出换边，松手时原主卡留在右侧。
- 在 680、800 和 1180 三种宽度从图片控件发送滚动事件，检查双向、连续换卡、中途反向、取消、落位、预览复用与操作按钮数量。两个方向各渲染 22 帧检查换边。Mac 自动化工具发送的水平滚动事件在系统窗口收到时两个方向的增量都为零，未据此判定实体触控板手感。
- 在 5 种窗口大小下分别放入 2、3、8 张合成图，模拟 360 次横滑折返。逐次比较 64 个点，23,040 个采样点的主卡中心位移均与累计输入一致。120 次取消后回到原卡，240 次松手只翻一张。每次松手后另外派发 10 个惯性事件均未多翻。此项跳过松手过渡动画。
- 长截图首帧模拟延迟 0 至 750 毫秒，覆盖 320、480、800 和 1280 宽度的 5 种组合。首帧前「复制」可见且禁用，收到首帧后可点。点击后回读剪贴板上的 320 × 120 图片，并逐像素核对自动保存的 PNG。
- 1.1.223 的本地测试覆盖 800 × 600 画面上的左下角选区、320 宽确认框和 800 × 552 可用区域内的预览、文字识别与录屏结果。模拟 100%、125%、150%、200% 缩放及负横坐标屏幕，核对按钮位置和竖图完整性。全屏长截图滚到末尾，复制 1024 × 4096 原图并逐像素比较，页头和底栏保持不动。
- 另做 176 组布局检查，包含 32 个截图工具条宽度和 144 组贴图、录屏、长截图的宽度、缩放及上下摆放。长截图实时预览与工具栏按两个矩形的实际交集检查。模拟输入不代表实体触控板手感或混合缩放多显示器实测。

### 设计与开发阶段

- 1.1.222 在 Apple Silicon Mac 通过 314 项核心、553 项桌面和 50 项发布测试，Windows x64 应用和测试工程交叉编译无警告。使用持久证书签名的 Mac 应用实测系统取帧、离线 OCR、像素裁剪、暂存台、贴图编辑和缩放。普通截图主栏 623 × 44，浅绿复制按钮宽 66，属性在上下两侧均间隔 6 个逻辑单位。
- 暂存台横滑使用逐点位移回归。在 680、800 和 1180 三种宽度分别输入 80 次横滑增量，往返经过换层位置时，三张卡片的横向平移和累计位移一致，回位后不保留裁剪。该测试使用合成滚动事件。模型设置与翻译通过本地模拟响应检查，外部请求数均为零。
- 隔离素材覆盖卡片、网格、工具页、设置、弹窗、跳转栏和结果窗口。截图工作区宽 320、410、520、600、640 时检查按钮边界和属性换行。另在 320 宽检查贴图和录屏控制条、长截图预览避让与五位数拼接高度。复制按钮常显图标与文字，点击后核对选区像素尺寸。见[界面渲染](ui-design-system.md)。

- 在 Apple Silicon Mac 上运行 1.1.221 本地签名包对应的 314 项核心测试与 544 项桌面测试，另有 50 项发布脚本测试。Windows x64 目标及其桌面测试工程交叉编译通过。Windows 执行结果和安装验收另记。
- 用隔离的合成素材验证 15 张图片跨页选择、批量移除与撤销、原件定位、标注回台、OCR 带入文字后无自动翻译、草稿退出确认、隐藏预览、切页不抢焦点和浮动条避让。两张 960 × 540 图片经队列确认后各导出一张宽 480 的图片，原图尺寸不变。
- 本机签名包的媒体测试从 320 × 240 测试视频生成 24 帧 GIF 和 20 帧 WebP。暂存台分别检验 MP4、GIF 和 WebP 连续画面变化与主动取消。另核对单帧 PNG、宫格 JPG 和动图卡片的来源。
- Mac 在原路径从 1.1.217 升级到 1.1.219。签名要求一致，实际取帧 3024 × 1964。发现启动时在界面线程等待系统凭据确认会阻塞整个窗口。1.1.220 将启动读取移到后台，保留操作顺序，增加等待期间的界面响应、重复登录保护和取消测试。首次打包时系统渲染计时器初始化失败，未生成 ZIP。独立重试与完整打包复测均通过，原生 OCR、像素裁剪和暂存台渲染正常。
- 1.1.221 在隔离测试中验证了连续横滑、停指、反向、抬手、惯性与取消，实际触控板手感仍需用户确认。普通截图在松手和再次调整时恢复工具栏。测试从工具栏点击复制，回读 270 × 420 的选区。截图模块关闭时，主窗、工具和浮动条均引导至模块开关。Mac 1.1.221 签名包验证了系统取帧、原生 OCR、贴图属性、截图工具栏上下避让和 6 点间距。
- 1.1.219 至 1.1.221 仅作本地开发包。临时标注尚未另存时，安装脚本未强制结束当前进程。此轮未向真实模型提供商发送文字或图片，未调整设备凭据或授予额外系统权限。

## 2026-12-29 Tbox 1.1.218 稳定性与内存复查

在同一台 Windows x64 电脑对照 1.1.217 与本轮代码，使用仓库视频、合成图片和隔离目录。下表各行独立量测，不能相加或直接换算为整机常驻内存。

| 场景 | 修改前 | 本次复测 | 测量与回读 |
| --- | --- | --- | --- |
| 12 秒 GIF | 422.6 MiB，3.10 秒 | 39.1 MiB，3.09 秒 | 仓库视频重复 6 次，压力输出 960 × 540、15 FPS。三轮 FFmpeg 进程峰值提交量与耗时中位数，分段处理取两进程较高值。均为 180 帧，成品逐字节一致。 |
| 上述视频截取前 2 秒 | 422.3 MiB，1.50 秒 | 39.7 MiB，1.04 秒 | 同口径。新成品与仅输入前 2 秒的结果逐字节一致，后续画面不再参与调色。 |
| 保存 4 张已有 PNG 的 4K 贴图 | 增加 126–127 MiB | 增加 0–0.06 MiB | 准备升级快照时专用内存增量。关窗后仍能读取原图，未编码的贴图可以独立编码。 |
| 高细节 4K 截图编码 | 107.1 MiB | 27.2 MiB | 固定随机像素，编码线程累计托管分配。耗时约 1.1 秒，PNG 字节一致。另测透明像素和奇数行宽。 |
| 8 张 6000 × 4000 JPEG 缩至 50% | 增加 620.5 MiB，0.33 秒 | 增加 265.4 MiB，0.56 秒 | 三轮进程专用内存峰值增量和耗时中位数。8 张成品均为 3000 × 2000，哈希一致。小图仍可并行，处理大图的并发数降低，整批可能耗时更久。 |
| SSH 页面收到相同状态 50 次 | 约 16.3 MiB | 约 20 KiB | 模拟服务重新提供等价的账户和设备列表，记录界面线程累计托管分配。保留原控件，在线状态改变时正确更新。 |

- GIF 回读覆盖超短低帧率、裁剪 120 至 730 毫秒、两组 100 帧混合时长动图的全片和截取、末帧颜色、取消及临时文件清理。2 秒视频实际播放、立即切页、暂停、播完重播均通过。延迟首次进度更新直到解码结束，位置为 2 秒，定时刷新停止。
- 缓存样本为 200 个各 2 MiB 的自动保存文件。完整核验后，未变文件复用结果，复读列表约 16 毫秒。修改一个文件中部并复原修改时间，列表只剩 199 个。实际读取和删除独立核对内容。2 组各 208 张的缓存均保留受保护及外部文件。
- 速览加载、取消及关闭 120 次，每次均可独占打开原件。跨目录切页 120 次、隐藏重开 24 次，最近 4 张顺序正确。另验关闭万项目录和迟到选区、动图最小化暂停、恢复和释放。
- 用两块模拟 4K 屏连续截图并取消 25 次，隔离进程回收后 50 个整屏像素缓冲均无存活引用。运行时仍可能保留已提交内存。应用未加入强制回收，保留原有 10 条、256 MiB 截图历史内存上限。

### 发布和安装复核

- [PR #188](https://github.com/xsddpx/Tbox/pull/188) 和[合并后主线](https://github.com/xsddpx/Tbox/actions/runs/52534675148)均通过双平台回归。Windows 和 Mac 各通过 300 项核心测试、526 项桌面测试。Windows 另跳过 4 项仅适用于 Mac 的用例，Mac 已执行。SSH 服务 33 项通过。
- [发布任务](https://github.com/xsddpx/Tbox/actions/runs/52534764765)完成双平台签名和安装包检查。共用更新器以 1.1.216、1.1.217 分别查询，均选中 [1.1.218](https://github.com/xsddpx/Tbox/releases/tag/v1.1.218) 的相应平台安装包。核对附件字节数、SHA-256、[打包记录 #189](https://github.com/xsddpx/Tbox/pull/189)及下载链接。Windows 证书与前版一致，Mac 的应用标识、ARM64 架构及持久签名证书指纹均与预期相符。
- 本机 Windows x64 从 1.1.217.0 覆盖升级，OCR、像素裁剪及窗口渲染通过，桌面和组网进程从新包启动，恢复升级前的主窗口。桌面程序、桌面和核心程序集、组网程序、FFmpeg 共 5 份文件与正式 MSIX 一致。直接使用随包 FFmpeg 复测 4 份混合帧 GIF，与上面的全片及裁剪样本逐字节一致。
- 安装版组件导出 12 秒 GIF 时再次测得 39.1 MiB。12 帧透明动图回读的透明区域逐像素一致，仅在末帧出现的黄色正确。调色和编码两个阶段各中断 3 次，均释放文件，重试成功。另测 5 轮并发导出，每轮同时执行 3 个任务，再模拟 1 次编码失败，均无遗留临时文件。4K PNG 编码的累计托管分配复测为 27.2 MiB，另有 6 组透明样本逐像素回读一致。
- 96 张 800 × 600 JPEG 缩半，预热后 5 轮中位数分别为旧版 108 毫秒、本轮代码 107 毫秒和安装版组件 108 毫秒。安装版组件处理 8 张大图的专用内存峰值增量中位数为 265.3 MiB，耗时中位数 0.53 秒。
- 本机主窗口保持打开，每 5 秒采样一次，10 分钟内 121 次均有响应。桌面进程专用内存峰值 143.1 MiB，最后三个两分钟窗口的平均值依次为 141.9、141.6、141.6 MiB，句柄从 1003 到 967。组网进程约 58.5 MiB。按单个逻辑核心的处理时间计算，两个进程的平均 CPU 占用分别为 1.88% 和 0.008%。采样前后均确认电脑锁屏。该短时样本不代表长期占用或升级前后的常驻内存降幅。
- Windows 发布机的安装包通过实采截图、静音录屏、暂停、回放和导出测试。本机当时锁屏，单独追加的录屏自检未能识别色块，未开始录制。外部测试进程直接加载受保护安装目录中的播放库被系统拒绝。将签名包中的 422 个播放器文件与安装目录逐一核对，在隔离目录按应用默认路径运行，实测播放、切页暂停、播放到结尾及重播通过。未在实体 Mac 上安装、检查权限或测量性能。

## 2026-12-29 Tbox 1.1.217 GIF 末帧颜色

- [补修 PR #185](https://github.com/xsddpx/Tbox/pull/185) 和 [正式发布](https://github.com/xsddpx/Tbox/actions/runs/52490853652) 均通过 Windows 和 Mac 测试。核心各通过 298 项。Windows 桌面通过 504 项，跳过 4 项 macOS 专用用例。Mac 桌面通过 505 项。两平台均通过播放与导出检查。Windows 发布机实测截图和录屏。
- 以 1.1.215、1.1.216 分别作为当前版本，使用共用更新客户端匿名发现 [1.1.217](https://github.com/xsddpx/Tbox/releases/tag/v1.1.217)，两条路径选中相同的平台附件。两份下载文件的大小和 SHA-256 与 GitHub 附件元数据一致，摘要与 [发布记录 #187](https://github.com/xsddpx/Tbox/pull/187) 一致。Windows 证书与前版相同，Mac 应用标识、ARM64 架构和持久证书指纹正确。最新版本跳转、安装说明、证书和源码链接可访问。
- 本机 Windows 11 x64 从 1.1.216.0 覆盖升级到 1.1.217.0，OCR、像素裁剪和窗口渲染通过，桌面和组网进程从新包启动。核对安装后的桌面、核心、组网和媒体程序文件与 MSIX 一致。用安装版程序集和内容相同的测试目录 FFmpeg 导出 4 份混合帧样本，再以应用包身份直接调用随包 FFmpeg，4 份 GIF 逐字节一致。另已复测原图保护、动图连播与文件释放、资源管理器命令的部分失败提示。未在实体 Mac 上覆盖升级和复查权限。
- 修复前将蓝、黄两帧素材以 10 FPS 导出 GIF，独立解码得到蓝、蓝两帧。修复后同一样本以及红、蓝、绿、黄分别显示 10、90、5、95 毫秒的样本，均输出蓝、黄两帧，每帧 100 毫秒。媒体回归现同时检查帧数、时长和颜色。
- Windows 本地另用两组各 100 帧的动态 WebP 检查取帧位置。第一组每 5 帧分别为 1、5、10、83、1 毫秒，第二组为 10、10、20、45、15 毫秒。全片及截取 0.4 至 1.6 秒分别输出 20 帧和 12 帧的 10 FPS GIF。独立逐帧回读颜色与预期一致，原有 1 秒和 4 秒样本同时通过。
- 项目自带 320 × 240 视频导出为 12 FPS GIF，修复前后都是 24 帧、2 秒并循环。与相同取样时刻的未压缩画面相比，逐像素 RGB 通道平均绝对误差由 0.758 降至 0.624（通道范围 0 至 255）。该样本的文件由 242265 字节增加到 246370 字节，约增加 1.7%。同一轮导出的 WebP 与裁剪 MP4 分别与原结果逐字节一致。

## 2026-12-29 Tbox 1.1.216 原件保护、恢复与预览

- [修复 PR #184](https://github.com/xsddpx/Tbox/pull/184) 和 [双平台发布](https://github.com/xsddpx/Tbox/actions/runs/52485219830) 通过。核心各通过 298 项，Windows 桌面通过 504 项、跳过 4 项 macOS 用例，Mac 桌面通过 505 项。Windows 发布机实际验证了截图与录屏。
- 使用 1.1.215 作为当前版本，通过共用更新客户端匿名发现并下载 [1.1.216](https://github.com/xsddpx/Tbox/releases/tag/v1.1.216) 两份安装包。已核对大小、SHA-256、Windows 签名及包身份、Mac 归档及版本、ARM64 架构、应用标识与持久签名证书指纹。[发行记录 #186](https://github.com/xsddpx/Tbox/pull/186) 与下载文件一致。最新版跳转、安装说明、证书和源码链接可访问。
- 本机 Windows 11 专业版 x64（26100）从 1.1.215.0 正常退出后覆盖升级至 1.1.216.0，系统 OCR、像素裁剪和窗口渲染通过。桌面与组网进程均恢复，安装后的 4 个关键程序文件与 MSIX 一致。用已安装的两个程序集复测混放 PNG、8 种照片方向、动画 PNG 跳过、锁定文件重试和动图连播。
- Windows 本地 Release 回归使用隔离测试样本。混放 203 张外部 PNG 后只有登记的自动截图过期。替换同名、同大小且修改时间一致的文件仍能保留。另存为在写入前、写入中失败和取消时保留原件。
- 相同四色 JPEG 的 8 种方向分别转 PNG、覆盖 JPEG，检查四角像素及透明度。两帧动画 PNG 被跳过且原始字节不变，同批静态 PNG 和动态 WebP 正常处理。[WebP 尺寸预览](images/webp-size-limit-1.1.216.png)与 16383、16384 像素边界编码回读一致。
- 两组 100 帧 WebP 的帧时长为 10 和 40 毫秒，转换为 10 FPS GIF 后独立回读为 10 帧 1 秒及 40 帧 4 秒。1080p、25 FPS、2 秒的 WebP 在无窗口速览中观察 4.25 秒，记录到 107 次画面采样变化，第二次循环结束约 4.00 秒，复用 3 张显示位图。已核对透明局部帧和关闭后释放文件。
- 图片缩放页刷新时，采用 4 张 3840 × 2160 渐变截图进行比较。原版每轮改变文件时间，预热后 3 次主窗口同步刷新中位数 83.7 毫秒。新版每轮另存 4 张同内容的自动截图，预热后 5 次中位数 0.53 毫秒，未启动缩略图任务。切回截图页同步调用约 6 毫秒，约 124 毫秒后 4 张全部就绪。时间为单机无窗口测试数据。[最近截图](images/recent-captures-1.1.216.png)已核对最新 4 张的像素顺序、解锁重读和换目录。
- 已验证历史元数据占用后恢复、异常记录隔离、空设置保护、文件夹目标名称冲突、部分文件占用及 199、200、201 张贴图的读写边界。本机调用安装包注册的资源管理器命令，选中两个文件并锁定一个。核对系统提示、成功和失败数量及失败文件名。已有同名文件夹内容不变，成功项进入「新建文件夹 (2)」，占用项留在原处。未手动点击资源管理器右键菜单。实体 Mac 覆盖升级与权限保留仍待实机验收。
- Windows 无窗口测试比较了 7 组 GIF 和 7 组 WebP，各播放两轮，共 2020 帧。各帧时长与输入一致，预览像素与 1.1.215 的合成算法和逐帧独立调用 Skia 的结果一致。3 组 GIF 的背景还原区域与 Pillow、FFmpeg 的结果有差异，原有 Skia 解码在这些区域使用透明像素，其他解码器可能使用背景色。未改变此项兼容行为。
- 另用相同 1080p 动态 WebP 播放 12.25 秒，观察到 307 次画面变化。每 20 毫秒采样一次，测试进程专用内存从 21.45 MiB 到峰值 45.84 MiB。连续 120 次速览取消或关闭，均能独占重新打开原文件。页面和目录快速切换 120 次，穿插 24 次隐藏和恢复窗口，未出现旧目录缩略图覆盖新结果。

## 2026-12-29 Tbox 1.1.215 素材处理和桌面响应

- [正式发布](https://github.com/xsddpx/Tbox/actions/runs/52471590315) 通过双平台签名打包和 Windows 云端安装、实采截图与录屏检查。两端核心测试各通过 280 项。Windows 桌面测试通过 484 项，跳过 4 项 Mac 专用测试。Mac 桌面测试通过 485 项。
- 以 1.1.214 为已安装版本，使用共用更新客户端匿名发现并下载 [1.1.215](https://github.com/xsddpx/Tbox/releases/tag/v1.1.215) 两份正式包。文件大小、SHA-256、Windows 包清单、Mac 归档结构与版本均通过校验。安装说明、证书、第三方源码链接可访问。
- 本机 Windows 11 专业版 x64（26100）使用同一签名证书的正式 MSIX 从 1.1.214.0 覆盖升级至 1.1.215.0。包身份、系统 OCR、像素裁剪和窗口渲染通过，桌面与组网进程已恢复。下述动图缩放和中途取消也用安装包中的桌面程序集复测通过。
- Windows Release 构建已验证多帧 WebP 原格式覆盖、透明度、不同帧时长、循环、重复帧与局部帧合成，静态格式和截断文件不会替换原动图。另已验证 BMP 回读、单边缩小、等比尺寸上限和覆盖后再次缩放的预览。
- Tbox 实际导出的 320 × 240 WebP 缩至 160 × 120 后用独立解码器逐帧回读。20 帧共 1999 毫秒，逐帧时长、循环设置和背景色一致。另用 800 帧样例验证写入中途取消后原件逐字节不变，未遗留临时文件。
- 通过文件占用、清除重试、索引并发读取、快速翻页和重新编辑回归。已检查 [250 张图片滚动至末尾后移除一张](images/resize-queue-1.1.215.png)。
- 同机无头界面与真实媒体组件验证见 [宫格导出对照](hotkey-performance.md#2026-12-29-windows-宫格导出对照)。项目测试视频完成播放、格式转换、裁剪、六宫格和八宫格导出。
- [本机配置异常](images/ssh-local-alias-1.1.215.png) 和 [设备详情](images/ssh-local-alias-detail-1.1.215.png) 使用模拟账号和设备。已验证窄窗口下原因可见、连接和复制操作禁用、刷新恢复。未实测 Mac 覆盖升级或跨网络连接。

## 2026-12-28 Tbox 1.1.214 Windows 普通用户与 Google 登录

- Windows 实机复现首次登录时设置密钥所有者失败。修复后，受限权限样例和系统 OpenSSH 生成的两种密钥通过创建、权限及重用检查，13 项凭据测试通过。
- 从 1.1.212 经签名开发包 1.1.213 覆盖升级至 1.1.214。核对签名、SHA-256、包身份、OCR、裁剪和窗口渲染。使用正式包内组件独立验证两种密钥、模拟设备授权存取和本机接收预检。
- 本人完成 Google 身份核验及网页关联，确认桌面 Google 登录成功。服务端已核对 GitHub、Google 均指向本人原账号。Windows 组网组件运行中，两份新私钥和本机授权均归当前用户且只有当前用户可访问。未读取密钥内容。
- 本轮未在 Mac 实机登录或进行跨设备终端测试。

## 2026-12-27 Tbox 1.1.210 登录后默认接收 SSH

- Mac 使用原签名在原位置从 1.1.209 升级至 1.1.210。重开后保留登录和接收状态，界面显示已绑定的 Windows 在线。安装版截图权限和实际取帧通过。核心 275 项、桌面 470 项通过。
- GitHub [Windows 测试](https://github.com/xsddpx/Tbox/actions/runs/52103459840/job/161109688737)核心 275 项通过，桌面 469 项通过、4 项跳过。[签名安装作业](https://github.com/xsddpx/Tbox/actions/runs/52103470136/job/161110361412)通过。UTM 原账号核对签名信任、证书、SHA-256 后，从 1.1.209.0 原位升级至 1.1.210.0 并启动。安装后脚本检查了组网组件、OCR、裁剪和窗口渲染。
- 在 UTM Windows 11 原有的管理员桌面测试 x64 接收组件。使用临时密钥和本机回环。保留桌面用户身份，命令进程通过普通权限和会话检查。正确用户预检通过，错误身份、错误登录名和未经降权的子进程均被拒绝。回环测试未调整 UAC、防火墙或用户权限。
- 系统 OpenSSH 回环、命令执行、交互终端、SFTP 读写及拒绝读取仅限管理员的测试文件、断开后进程清理通过。桌面组件预检和主机密钥归属通过，连续两次使用系统 SSH 执行命令成功。
- 桌面自动化覆盖新登录默认接受本人设备、预检失败保留选择、关闭后不自动开启、只需保存一次以及使用既有密钥。
- 双向连接使用已登录同一账号的 Mac 和本机 UTM Windows 11。虚拟机升级后保留旧版关闭状态，按本人授权开启一次「允许连接本机」并保存。核对当前版本的组网程序已有 TCP、UDP 入站规则，公用和专用网络均允许。未另行开放系统 SSH 端口。
- 从 Windows 在 Tbox 点「连接」进入 Mac 的交互终端，系统 OpenSSH 通过同一别名执行 `uname -s` 返回 `Darwin`。从 Mac 通过受管别名连入 Windows，核对主机、桌面用户和普通权限，交互终端可执行命令。双向均无需再输密码。
- 关闭 Windows 主窗口后，Mac 仍可连接。从托盘退出 Tbox 后，Mac 上新连接失败，随后显示 0 台在线。重新打开应用后恢复登录和「允许连接」，未重新操作开关。Mac 再次成功执行命令，并通过 SFTP 上传、下载、逐字节比对和删除临时文件。
- 本次未重启操作系统，未使用两地实体机或 Windows 端 VS Code。Google 登录仍待配置。

## 2026-12-27 Tbox 1.1.209 SSH 互连

- UTM Windows 11（10.0.26300.9974）原账号从 1.1.156.0 覆盖升级至 1.1.209.0 x64 MSIX。沿用原签名，安装前核对系统信任、签名指纹和 SHA-256，安装后核对版本、组网程序、OCR、像素裁剪及窗口渲染。
- 实际打开左侧「保持唤醒」下方的「SSH 互连」。可见 Tbox、GitHub 和 Google 登录入口。点击账号登录后，空光标垂直居中。原账号下 Tbox 以提升权限运行，登录页提示只能发起连接。未在虚拟机输入本人凭据。
- 另用临时普通用户测试接收组件。系统 OpenSSH 9.5p2 回环、命令与交互终端、文件传输、回环转发、错误身份拒绝和进程清理通过。桌面组件、组网程序与系统 SSH 联调连续两次成功。已核对临时用户、配置和个人文件夹全部清理。没有修改原账号、系统提权设置、防火墙或证书信任。
- GitHub [Windows 测试](https://github.com/xsddpx/Tbox/actions/runs/52092849309/job/161075560526)核心 275 项通过，桌面 457 项通过、4 项跳过。[签名安装作业](https://github.com/xsddpx/Tbox/actions/runs/52092848487/job/161076339031)生成并验证上述安装包。
- Mac 签名版升级重开后显示「允许连接」，原有截图权限与实际取帧验证通过。两台异地电脑互连、整机重启后恢复和 Windows 版 VS Code 仍待验收。Google 登录待配置。

## 2026-11-10 Tbox 1.1.42 B 单排与横向下置属性

- 用户确认 B 紧凑单排及属性横向下置后，共用应用已接入截图与贴图。更多菜单按场景区分，属性优先下置、底部上移，间隔 6 个逻辑单位。
- 本机 178 项桌面、112 项核心及 44 项发布检查通过；Windows 打包策略检查通过。桌面测试覆盖 640/800/1200 宽度、属性下置/上移、参数与色点、Esc、第一笔透传、重做和模式切换确认；真实控件渲染在 `TEMP/single-row-implementation/`。
- 正在使用现有签名身份生成 1.1.42 安装包；本机覆盖安装、原生弹层及包内 OCR/采集验证尚未完成，不提前标记为通过。Mac 实机、系统 DPI/多屏边缘及上下都无法容纳组合的极端场景未验收。

## 2026-11-10 Tbox 1.1.39 文件对话框跳转栏

- [双平台检查](https://github.com/xsddpx/Tbox/actions/runs/42779523420)通过。Windows 原生夹具完成 16 次打开、保存和文件夹选择导航，其中两次从独立的跳转栏焦点返回原保存面板，按完整路径验证同名目录，保留已输入文件名。普通窗口未被更改。共享界面测试验证跳转栏复用正式图标并且最多显示三条推荐。
- [正式发布](https://github.com/xsddpx/Tbox/actions/runs/42780701370)沿用两平台持久签名，Windows 原生夹具启动问题经重跑后通过。公开最新版指向 1.1.39，匿名下载 Windows 和 Mac 安装包，文件大小及 SHA-256 与发布清单一致。
- 本机 Windows 从 1.1.38.0 覆盖安装到 1.1.39.0，发布者保持一致，安装版系统 OCR、像素裁剪和窗口渲染验证通过。本机 Windows 跳转栏鼠标操作及 Mac 真机面板交互、覆盖升级后的辅助功能权限仍待复验。

## 2026-11-10 Windows 1.1.38 原生选择器复验

- 源提交 `af69929` 的 [Windows 原生集成检查](https://github.com/xsddpx/Tbox/actions/runs/42773713541) 通过 16 次导航，包括 Tbox 自建系统选择器 4 次。自建选择器使用系统接口切换并核对完整目录，另以对话框中两个同名目标的唯一内容标记验证实际切换。取消未返回选择结果，外部打开、保存及标准文件夹选择回归均通过。
- [Windows 签名安装作业](https://github.com/xsddpx/Tbox/actions/runs/42774018765) 通过，下载包哈希匹配，复用 1.1.37 签名身份。本机从 1.1.37 覆盖安装后，包身份、正常启动、OCR、像素裁剪及窗口渲染通过。用户在安装版「截图 → 保存位置」确认快捷键成功跳转到资源管理器最近目录。未做 macOS 实机升级。

## 2026-11-10 Windows 1.1.37 截图保存位置的文件夹跳转

- 源提交 `b45abf0` 的 [Windows 原生集成检查](https://github.com/xsddpx/Tbox/actions/runs/42771910649) 通过。打开、保存、文件夹选择各 4 次，两个同名目标目录均以唯一内容标记验证，保存文件名保留，普通窗口不接收导航输入。
- [Windows 签名安装作业](https://github.com/xsddpx/Tbox/actions/runs/42772141387) 通过。下载包的 SHA-256 与打包记录一致，复用 1.1.36 签名身份。本机覆盖安装 1.1.37 后通过包身份、正常启动、OCR、像素裁剪和窗口渲染验证。Computer Use 运行时启动崩溃。用户随后手动复验，提示已显示原因，原选择器仍无法跳转。本轮没有 macOS 实机升级记录。

## 2026-11-10 Windows 1.1.36 无边距 VI 图标

- 源提交 `f8c0357` 的 [Windows 签名安装作业](https://github.com/xsddpx/Tbox/actions/runs/42767824008) 通过。下载包与打包记录的 SHA-256 一致，签名证书与 1.1.34 相同。本机从 1.1.34 覆盖安装至 1.1.36，包身份保持一致，系统文字识别、像素裁剪、共用窗口渲染及安装版正常启动通过。
- 1024×1024 原稿渲染、两种方形基础图块和全部 8 个托盘图帧的底座贴齐画板四边，圆角保持透明。Windows 原生解码覆盖 16、20、24、28、32、40、48、64 像素。用户确认 1.1.36 的本机托盘外观可接受。系统托盘无自动截图。本轮没有 macOS 安装包或实机覆盖安装记录。

## 2026-11-10 Windows 1.1.34 图标与一致性清理

源提交 `fd458a1` 的[双平台检查与 Windows 签名安装工作流](https://github.com/xsddpx/Tbox/actions/runs/42763581032) 全部通过。Windows 作业使用持久 Tbox 证书签名 MSIX，在干净机器安装并验证系统文字识别、共用窗口渲染、实际取帧、录屏和三格式导出；Windows/macOS 共用测试与媒体检查同时通过。

- 当前电脑从 1.1.33 覆盖到 1.1.34，包身份和发布者保持不变；本机验证系统文字识别、像素裁剪、共用窗口渲染、2 个显示器取帧、320×240 录屏及 GIF/WebP/MP4 导出通过。
- MSIX SHA-256 为 `03EF3E045E56C9EA4EDE82266073ECD89321FD7DC8C5E443FE12F01449910FA5`，签名主题 `CN=Tbox Development`，包内含 16～256 物理像素的 15 个无底板 Shell 图标资源。
- 开始菜单与托盘的自动截图因本机 Computer Use 运行时缺少内部模块未执行；未用其他输入模拟器替代。安装包资源、签名、覆盖安装和 Shell 资源命名均已验证。

## 历史公开交付 1.1.15

2026-11-08 03:48:46 +0800 已公开 Windows 11 x64 与 macOS 14+ Apple Silicon 安装包。[正式流程 42407512233](https://github.com/xsddpx/Tbox/actions/runs/42407512233) 全部通过；源码保持私有。公开包已匿名完整下载，大小、SHA-256 与发布清单一致，Mac 深度签名和当前安装版指定签名要求一致，44 个原生二进制满足最低 macOS 14。Windows 实际安装、OCR、取帧、录屏及三格式导出通过；文件夹导航的八次原生检查在串行干净构建后通过。详见 [首发验收记录](releases/v1.1.15-verification.md)。

1.1.15 发布时本机 Mac 为 1.1.13，电脑锁屏，应用内升级与升级后权限保留待用户解锁；Windows 旧设备升级、Mac 文件夹跳转/长截图等未验收范围继续保留。新界面候选尚未开始，按 UI-010 在上线及更新验收后提供。

## 2026-11-10 本机 Mac 合并包 1.1.32

以合入 #25 的主分支提交 `88c3ad0` 构建。复用原持久签名，在 `/Applications/Tbox.app` 从 1.1.31 覆盖升级。安装版与 ZIP 中的应用版本、可执行文件和原生库一致。原设置文件的 SHA-256 保持一致，屏幕录制与辅助功能权限继续可用。

- 截图、标注和贴图。全局截图快捷键、主窗口保留、框选、矩形标注、恢复上次区域、贴图工具条及退出行为通过。用测试文本验证剪贴板贴图和批量显隐。系统 OCR 与可见结果窗口均通过。
- 长截图和录屏。实采长截图从 847×770 拼接为 847×936 并保存 PNG。实采录屏暂停和继续，回放进度可用。导出的 MP4 独立解码为 700×480、10 FPS、17.1 秒，AAC 音轨包含 528 Hz 测试音。包内 GIF、WebP 和 MP4 导出检查通过。
- 文件夹跳转和设置。默认 `⌃G` 在真实打开、保存和文件夹选择面板中切到正确的同名访达目录，保存文件名和普通窗口文本保留。快捷键录制入口和取消通过。更新检查两次遇到 TLS 连接中断，第三次返回「已是最新版本」。
- 覆盖范围。Core 124 项、Desktop 147 项、原生文件夹 16 项及发布 41 项检查通过。当前 Mac 为单显示器，未进行混合缩放多屏、重新登录后的开机启动或在线下载安装验证。本轮未在 Windows 实机装机。

## 2026-11-10 本机 Mac 文件夹跳转验收

macOS 27.0（26A428）用原持久签名在 `/Applications/Tbox.app` 从 1.1.29 覆盖升级到 1.1.31。安装版使用默认全局 `⌃G`，把真实 AppKit 打开面板、嵌入式保存面板和文件夹选择面板从一个目录切换到访达中的另一个同名目录。目录名称包含中文和空格，夹具通过系统目录变更回调校验了完整路径。保存文件名保留，普通窗口的文本未被更改。升级后屏幕取帧及文件夹跳转仍可用。

验证了访达图标和列表视图。系统缺少目录地址，且内容中没有足够证据时，保留最近确认的目录。此次未在 Windows 实机或其他 macOS 版本安装验证。

## 历史验证记录

1.1.13 两平台 CI 与 Windows 安装验收全部通过：[运行 42402478448](https://github.com/xsddpx/Tbox/actions/runs/42402478448)，应用提交 `aec6414`。Windows 持久签名 MSIX 已实际安装，系统 OCR、像素裁剪、界面渲染、单显示器实际取帧通过；320×240/10 FPS 录屏的解码时长为 3.9 秒，74 次播放回调中红蓝各 37、暂停绿色 0，GIF/WebP 导出和 MP4 原样保存通过，未测试系统声音。下载的 108744413 字节 MSIX 与云端 SHA-256 一致，已登记发布历史；结果在 `TEMP/windows-installed/1.1.13/verification/`。Mac 实际文件夹跳转仍待用户完成更新后的前台热键复验，该轮尚未公开 Release。

Windows 共用文件夹导航已通过 [CI 42402478448](https://github.com/xsddpx/Tbox/actions/runs/42402478448)：前台 Explorer 跟踪两处含中文、空格且末级名称相同的路径，四次真实打开/保存面板均显示各自唯一目录标记，耗时 1473/165/842/155 ms；普通文本窗口保持原内容，模块停止及恢复通过。结果在 `TEMP/folder-smoke-ci/42402478448/result.json`。此前三次失败来自夹具窗口未完成加载/前台切换，修正夹具后通过，没有改动 Windows 生产导航逻辑。该验证已加入正式 Release 的签名打包前置检查；不覆盖全局热键、Explorer 多标签切换或旧用户设备升级。

1.1.13 Mac 文件面板识别调整已打包并固定路径覆盖安装：新增 7 项纯原生归属回归，验证远程面板与宿主窗口分离、不同提供者拒绝及父级循环边界；95 核心、111 桌面和 34 发布检查通过，包内 OCR、像素裁剪、媒体播放与三格式导出通过。进程 37490 的屏幕权限和 3024×1964 实际取帧通过，证据在 `TEMP/install-verification/1.1.13/permission.json`。辅助功能授权在 1.1.12 → 1.1.13 后仍被应用识别，没有重新申请；实际目录导航继续复验，不能以这些回归代替真实面板通过。Windows 第三轮 42401986309 仍未通过夹具的文件面板前台等待，尚未调用导航；继续补充宿主窗口焦点和失败窗口元数据。

2026-11-08 文件夹集成验收：新增 `tests/Tbox.FolderSmoke`，仅允许一次性 GitHub Windows runner 执行，调用共用平台工厂和正式文件夹适配层，验证两处同名目录下四次真实打开/保存跳转、唯一内容标记、普通输入窗口保护及模块停止/恢复。已通过本机 Windows 目标编译；首轮 CI 42401130718 在目录跟踪处超时。夹具补充目录加载完成后的实际离开/返回窗口动作后，第二轮 42401625717 的 Explorer 跟踪成功，但在文件面板创建尚未完成时尝试聚焦失败；继续改为等待系统模态面板可见并取得前台，再调用导航，原生复验待记录。

Mac 1.1.12 辅助功能已由用户认证，系统开关开启，重启后的 Tbox 识别授权。用户在打开图片面板执行真实 Control+G 后，Tbox 返回“请先打开系统标准文件选择或保存面板”，没有到达测试目标目录；Finder 跟踪与面板识别未通过，不能当作授权失效再反复申请。AX 状态与截图保存在 `TEMP/integration-acceptance/1.1.12/`，系统日志确认当前持久身份的辅助功能授权已允许。此次观察还不足以区分前台切换时序与面板识别代码问题。

1.1.12 软件图标更新：采用用户指定的白色透明倒品字 SVG，生成两平台共用 PNG、七种尺寸 ICO 和 Mac ICNS，Mac 菜单栏使用模板着色。Mac 唯一 ZIP 已签名、固定路径覆盖安装并独立启动；安装后 ICNS 的 1024×1024 像素与共用 PNG 完全一致。进程 17616 保留屏幕授权并实际取得 3024×1964 帧，证据在 `TEMP/install-verification/1.1.12/permission.json`；小图预览在 `TEMP/icon-delivery/1.1.12/icon-preview.png`。[两平台 CI 42399093145](https://github.com/xsddpx/Tbox/actions/runs/42399093145) 全部通过，Windows 1.1.12.0 持久签名 MSIX 已实际安装并通过 OCR、截图、原生录屏及三格式保存。下载包的四项 PNG 图块逐字节匹配；EXE 内嵌的 16/24/32/48/64/128/256 像素图标全部与新 ICO 相符，结果在 `TEMP/windows-installed/1.1.12/package/artifacts/icon-verification.json`。安装包哈希已核对并登记，正式公开发布仍待全部迁移验收完成。

1.1.11 Windows 原生录屏检查已通过：[两平台 CI 42398378401](https://github.com/xsddpx/Tbox/actions/runs/42398378401) 全部成功，签名 MSIX 在 Windows 2025 runner 实际安装，OCR、截图、界面、录屏及三格式导出通过。独立用 AVFoundation 解码实际母版：320×240、H.264、10 FPS、3.9 秒、38 帧，其中红/蓝各 19 帧、绿色 0 帧；GIF 47 帧/3910 ms，WebP 2 帧/3916 ms，两者无限循环且颜色与录制阶段一致，MP4 原样保存。LibVLC 的 74 次回调包含重复呈现，不当作源视频编码帧数。证据在 `TEMP/windows-installed/1.1.11/verification/`，安装包哈希已登记。仍未验证 Windows 系统声音、全部帧率、完整 UI 与旧用户设备升级。

1.1.11 增加 Windows 安装版实际录屏验收：320×240、10 FPS 静音录制，红/蓝画面在暂停前后各录制约 2 秒，暂停期间的绿色必须排除，解码时长不得包含暂停；随后导出实际母版的 GIF、WebP 和 MP4。9 项判定回归覆盖黑屏、静帧、缺失片段、暂停画面泄漏和错误时长。当前本机 95 核心、111 桌面、34 发布/材料检查及 Mac 打包检查通过；Mac 已固定路径覆盖安装并独立启动；进程 14018 的权限探测显示 `screenPermission=true`、`captureVerified=true`，3024×1964，未重新申请授权，证据在 `TEMP/install-verification/1.1.11/permission.json`。Windows 云端实际录制已通过，结果见上。此诊断不覆盖系统声音、完整 UI 或旧电脑升级。

1.1.10 两平台 CI 已全部通过：[运行 42396331339](https://github.com/xsddpx/Tbox/actions/runs/42396331339)。Windows 使用固定源码运行库的签名 MSIX 已在 Windows 2025 runner 实际安装、启动并取得屏幕帧；报告 `success=true`、`nativeOcr=true`、`pixelCrop=true`、`uiRendered=true`、`captureVerified=true`、`displayCount=1`。包内媒体验证实际解码 36 帧，GIF 24 帧/2000 ms、WebP 20 帧/1999 ms、MP4 复制一致。下载到本机的 110706316 字节安装包与云端登记哈希一致，已写入发布历史；证据在 `TEMP/windows-installed/1.1.10/`。仍未完成旧 Windows 用户设备升级、全部交互及公开在线更新验收。

1.1.10 依赖替换验证（2026-11-08）：Windows 动画导出改为与 Mac 相同的固定 FFmpeg 8.1.2 / libwebp 1.6.0 源码构建；[独立 Windows 运行验证](https://github.com/xsddpx/Tbox/actions/runs/42394403213) 已通过实际启动、GIF/WebP 导出及播放。新增输入源码、构建脚本、二进制哈希和载荷校验，25 项发布/依赖检查、95 项核心及 102 项桌面测试通过。Mac 1.1.10 唯一 ZIP 已记录哈希，固定路径覆盖安装并正常独立启动；进程 562 的权限探测显示 `screenPermission=true`、`captureVerified=true`，3024×1964，未重新申请权限。证据在 `TEMP/install-verification/1.1.10/permission.json`。Windows 签名安装验收结果见上；第三方材料已通过 [独立 CI](https://github.com/xsddpx/Tbox/actions/runs/42397291104)，当前发布/依赖检查增至 34 项，正式公开发布仍待完成。

1.1.10 长截图实机复验尚未获得有效结果：尝试滚动 Safari 测试页及 Chrome 公开文档时，实际屏幕截图仍是 Codex 前台，未取得目标页面序列；随后检测到窗口被操作并结束该次验收。此记录不证明拼接通过或失败。临时浏览器标签页与 Finder 窗口已清理，不把后台页面滚动等同于真实屏幕采集验证。

当前验证汇总（2026-11-08）：1.1.9 的 [Windows/macOS CI](https://github.com/xsddpx/Tbox/actions/runs/42393228787) 全部通过，含两端 95 核心、102 共用桌面、20 发布事务检查、实际媒体解码/导出和 Windows MSIX 载荷检查。Windows 1.1.9.0 在 Windows 2025 runner 以持久证书签名、实际安装并按包身份启动，系统 OCR、像素裁剪、界面渲染及实际屏幕取帧通过，`captureVerified=true`、`displayCount=1`。签名安装包已下载并核对 SHA-256，登记在发布历史；原始报告在本地 `TEMP/windows-installed/1.1.9/verification/`。Windows 1.1.8 检查没有执行取帧，并非已证实无显示器。旧 Windows 用户电脑覆盖升级与其余完整交互仍待验收。

Mac 1.1.8 真实跨应用剪贴板验收：从贴图复制，关闭来源贴图，再在 Chrome 使用系统粘贴；得到 160×100 PNG，四个采样点 RGBA 与原图完全一致，常驻进程保持运行，未产生新崩溃日志。证据为本地 `TEMP/clipboard-real-test/1.1.8/result.json` 与 `result.png`。这补齐了此前被前台操作变化中止的验收。

Mac 1.1.8 真实动态有声录屏：通过截图选区进入录屏，选 25 FPS、启用系统声音，完成开始、暂停、继续、停止、原生回放和 MP4 保存。输出 400×250、22.88 秒、572 帧；六个时间点图像各不相同，AAC 48 kHz 双声道的解码波形非静音，主频 439.45 Hz 与 440 Hz 测试音相符。暂停时界面计时保持，保存后进程仍运行。证据为本地 `TEMP/recording-real-test/1.1.8/analysis.json`、`dynamic-audio-25fps.mp4` 和 `dynamic-preview.jpg`；该检查不证明严格音画同步。实际 WebP 导出、重录、多显示器及 Windows 系统采集仍待验收。保存后发现从 Finder 重新打开无法恢复主窗口，另行修复，不能把进程存活当作完整交互通过。

Mac 重新打开修复（1.1.9）：关闭主窗口使其隐藏后，通过 Finder 的“打开”恢复同一进程的主窗口；最小化后重新打开亦恢复。6 项回归覆盖隐藏、最小化、普通激活和退出中的排队事件。覆盖安装后进程 88185 的屏幕授权、3024×1964 取帧均通过，未重新申请权限。唯一安装包哈希已登记；界面及独立进程证据在本地 `TEMP/reopen-real-test/1.1.9/`。Windows 原生取帧检查已接入安装验收，将单独记录实际结果。

Mac 重录与动画导出（1.1.9，2026-11-08）：真实录屏回放点击“重新录制”，确认放弃后回到同一选区的待录制控制条；再次录制默认为 MP4，改选 WebP，通过系统保存面板导出成功。结果 400×250、8791 ms、18 个不同画面、无限循环，未放大；母版关闭后从 Finder 重新打开恢复主窗口，进程仍为 88185，屏幕授权和取帧正常。证据在本地 `TEMP/recording-real-test/1.1.9/analysis.json`、`dynamic-rerecorded.webp`、`after-save-reopened.png`。导出取消、错误重试及 Windows 真实录制仍待验收。

历史阶段共用桌面测试为 56 项（UI 2.0 移除 6 项旧搜索用例，增加 2 项浅深配色对比度用例，Windows 升级增加 7 项设置迁移测试）；保留剪贴板回退、受限重试、超长文字画布及模块热键回滚验证。提交 `b74fa61` 的 [两平台 CI](https://github.com/xsddpx/Tbox/actions/runs/42377475447) 已通过 95 核心 + 36 桌面测试及实际媒体解码/导出。文件夹适配与热键模块开关在提交 `15572d0` 的双平台 CI 通过（95 核心 + 39 桌面）；仍待实机文件面板验收。

媒体集成证据（2026-11-07，本机 Apple Silicon）：`Tbox.MediaSmoke` 对库内合成视频实际解码 36 次输出回调；GIF 导出 24 帧、2000 ms；WebP 导出 20 个合并帧、1999 ms，循环且不放大 320×240；MP4 复制哈希相同。此检查已接入 CI；不验证实际系统采集、音频、原生视频窗口或安装授权。

2026-11-07 重复弹窗修复：系统日志明确报告旧 `cdhash` 授权与当前证书身份不匹配。1.1.1 移除截图入口的自动授权请求，实机点击截图和快捷键均只显示应用内说明；三个新增测试覆盖重复截图/激活、显式请求一次、已授权不再请求。系统设置中仅重新登记 Tbox 后，正常启动的 1.1.1 进程通过 IPC 验证 `screenPermission=true`、`captureVerified=true`，单屏 3024×1964；未保存像素或识别文本。安装脚本修正签名要求的文字参数格式，防止将相同证书误判为不兼容。

连续升级验证详见 [屏幕权限升级记录](macos-permission-upgrade-verification.md)：1.1.1 → 1.1.2 → 1.1.3 两次覆盖安装均保留授权、实际取帧成功，1.1.3 截图界面也已实际打开并取消。

连续升级第一轮：1.1.1 → 1.1.2 在固定安装位置覆盖安装，二进制 SHA-256 不同、指定签名要求相同。由系统正常打开后，两版均通过权限检查与 3024×1964 实际取帧；升级过程未再次申请/登记屏幕权限。1.1.2 开发 ZIP 已通过 95 核心 + 42 桌面测试、离线 OCR、裁剪和实际媒体导出验证。

设置迁移（1.1.4）：四页共用导航、标题区搜索、宽屏固定/窄屏浮层导航、设置行折叠、串行保存、失败通知与缓存不可写回退已实现。53 项桌面测试覆盖所有页面在 1280/900/520 宽度及来回切换下的控件边界、并发设置写入、启动状态待批准/失败恢复与关闭通知。Mac 实际中文搜索“启动”进入常规页、点击截图页与已有屏幕权限显示通过。开机启动的注册、重新登录、系统拒绝及跨升级行为尚未实机验收；当前本地包返回系统尚无启动项登记。Windows 目标构建通过，实机界面仍待验收。

UI 2.0 重构（1.1.5，2026-11-07；提交 `fc5cf01` 的 [Windows/macOS CI](https://github.com/xsddpx/Tbox/actions/runs/42382116528) 全部通过，含两端实际媒体解码/导出）：按最新要求移除应用搜索与搜索路由，四页共用现代主题令牌、线性图标、快捷操作卡片和滑动开关；OCR 工作区与任务浮层复用对应表面。49 项桌面测试、95 项核心测试和 Windows 目标构建通过。四页在浅色/深色、1280/900/520 宽度反复切换后均无可见搜索输入及操作控件横向越界，生成 24 张共用控件渲染预览；文字及图标对比度通过。预览在本地 `TEMP/ui-2.0-preview/`，属于本轮验收产物。

Mac 1.1.5 已覆盖安装至固定位置，独立启动后实际导航常规与截图页通过；选择合成中英文图片完成离线 OCR，结果两行可编辑，展开原图成功。没有改动用户主题、启动项或模块偏好。权限探测通过（应用进程 48101，`screenPermission=true`、`captureVerified=true`，3024×1964），没有再次申请权限。打包同时通过离线 OCR、像素裁剪、实际媒体解码和 GIF/WebP/MP4 导出检查。Windows 实际窗口、各任务浮层完整交互与安装验收仍未完成，不能把交叉编译视为全平台交付。

Windows 共用交付流程（1.1.6，2026-11-07）：新增共用入口 MSIX manifest、版本与载荷检查、持久证书签名和安装验证脚本；沿用原包身份与启动项。7 项设置导入用例、56 项桌面与95 项核心测试通过；包策略测试验证合法配置并拒绝版本不一致、旧程序入口、身份变更、已登记版本、已有包和缺失载荷。PowerShell 语法检查与 Windows 目标编译通过。提交 `33c14db` 的 [双平台 CI](https://github.com/xsddpx/Tbox/actions/runs/42383182814) 已通过。Windows 已实际执行自包含发布、包内媒体验证、MakeAppx 打包/解包和载荷检查；未签名验证包 SHA-256 为 `B3CEA961C39B8B219C5F0D42990518D1FC3E801B9343C3EB5AE93C6374FBA4C5`。报告明确 `signed=false`、`installed=false`，本地记录在 `TEMP/windows-ci-33c14db/`；当前没有 Windows 原签名证书或实机，正式签名与安装阶段尚未验证。

Mac 1.1.6 已生成唯一 ZIP、覆盖安装并独立启动（进程 53695）。界面显示正确版本，屏幕授权沿用且 3024×1964 实际取帧成功；没有新增授权。打包的 OCR、像素裁剪与媒体导出验证通过。

冻结基线：`0f88802717d6a2a6ad86e117c20ec35ead91f96c`（Windows 1.0.45）。原产品要求可通过 `git show 0f88802:docs/product-requirements.md` 复核。表中的原平台证据是源码定位，不代替迁移后的实机复验。

2026-11-07：共用桌面工程 32 项测试、原核心 95 项测试通过；已运行本机离线中英文 OCR、原始像素裁剪及单显示器取帧（命令行验证；不代表独立启动后的应用授权）。Windows 目标交叉编译通过；提交 `7e6c1a3` 的 [Windows/macOS CI](https://github.com/xsddpx/Tbox/actions/runs/42372131729) 均通过（95 核心 + 20 桌面测试）；新增长截图及独立进程权限探测后本机桌面测试增至 25 项；[长截图提交的双平台 CI](https://github.com/xsddpx/Tbox/actions/runs/42372899931) 通过。Mac 另有拒绝临时签名和错误标识的两项脚本测试。持久签名已完成首次钥匙串确认；旧临时签名登记迁移完成，屏幕权限连续两次升级保留已在本机验收，见 [验证记录](macos-permission-upgrade-verification.md)。混合 DPI 多显示器、Intel Mac、Windows 共用界面均尚未实机验证。截图全流程仍在授权与交互复验中。

| ID | 原状态 | 原平台源码证据（提交 `0f88802` 的 src/Tbox.App，另注除外） | 共用/目标平台入口（src/Tbox.Desktop，另注除外） | 迁移验收 |
| --- | --- | --- | --- | --- |
| FJ-001 | 已实现 | FolderJumpModule.cs / ExplorerFolderTracker.cs / FileDialogNavigator.cs | Platform/*FolderNavigation.cs / Platform/macos/TboxFolders.swift | Windows 云端真实两目录跟踪通过，多标签仍待复验；Mac 待实机复验 |
| FJ-002 | 已实现 | FolderJumpModule.cs / ExplorerFolderTracker.cs / FileDialogNavigator.cs | Platform/*FolderNavigation.cs / Platform/macos/TboxFolders.swift | Windows 四次实际打开/保存导航通过，全局热键未覆盖；Mac 标准面板复验中 |
| FJ-003 | 已实现 | FolderJumpModule.cs / ExplorerFolderTracker.cs / FileDialogNavigator.cs | Platform/*FolderNavigation.cs / Platform/macos/TboxFolders.swift | Windows 复用原重试；Mac 不稳定标题保留旧路径；待实机复验 |
| FJ-004 | 已实现 | FolderJumpModule.cs / ExplorerFolderTracker.cs / FileDialogNavigator.cs | Core/FolderTargetPolicy.cs | 两端共用目录校验和主目录回退；待实机复验 |
| FJ-005 | 已实现 | FolderJumpModule.cs / ExplorerFolderTracker.cs / FileDialogNavigator.cs | Platform/*FolderNavigation.cs / Platform/macos/TboxFolders.swift | Windows 中文同名目录与唯一内容标记验证通过；Mac 面板属性仍需实际验证 |
| FJ-006 | 待实现 | FolderJumpModule.cs / ExplorerFolderTracker.cs / FileDialogNavigator.cs | 待迁移 | 原基线待实现；不因迁移新增 |
| FJ-007 | 已实现 | FolderJumpModule.cs / ExplorerFolderTracker.cs / FileDialogNavigator.cs | Platform/macos/TboxFolders.swift | 已限定系统文件面板提供者；实际识别待验收 |
| CAP-001 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-002 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-003 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-004 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-005 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-006 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-007 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-008 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-009 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-010 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-011 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-012 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/CaptureSession.cs / Views/CaptureWindow.cs | 待逐项复验 |
| CAP-013 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/LongCaptureSession.cs / Models/LongCaptureBuffer.cs / Views/SelectionOutline.cs | 长截图及录屏已接入共用流程；实机滚动与录制仍待验收 |
| CAP-014 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/LongCaptureSession.cs / Models/LongCaptureBuffer.cs / Views/SelectionOutline.cs | 长截图及录屏已接入共用流程；实机滚动与录制仍待验收 |
| CAP-015 | 已实现 | CaptureOverlayWindow.cs / ScreenCaptureService.cs / LongCaptureWindow.cs | Views/LongCaptureSession.cs / Models/LongCaptureBuffer.cs / Views/SelectionOutline.cs | 长截图及录屏已接入共用流程；实机滚动与录制仍待验收 |
| ANN-001 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-002 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-003 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-004 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-005 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-006 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-007 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-008 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-009 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-010 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-011 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| ANN-012 | 已实现 | CaptureAnnotationController.cs / CaptureAnnotationRenderer.cs / AnnotationToolbar.cs | Models/AnnotationEditor.cs / Models/AnnotationRenderer.cs / Views/AnnotationToolbar.cs | 模型与渲染测试通过；逐项交互复验待完成 |
| OCR-001 | 已实现 | TextRecognition.cs / OcrResultWindow.cs | Views/OcrWindow.cs / Platform/MacPlatformServices.cs / Platform/windows/WindowsPlatformServices.cs | 待逐项复验 |
| OCR-002 | 已实现 | TextRecognition.cs / OcrResultWindow.cs | Views/OcrWindow.cs / Platform/MacPlatformServices.cs / Platform/windows/WindowsPlatformServices.cs | 待逐项复验 |
| OCR-003 | 已实现 | TextRecognition.cs / OcrResultWindow.cs | Views/OcrWindow.cs / Platform/MacPlatformServices.cs / Platform/windows/WindowsPlatformServices.cs | 待逐项复验 |
| OCR-004 | 已实现 | TextRecognition.cs / OcrResultWindow.cs | Views/OcrWindow.cs / Platform/MacPlatformServices.cs / Platform/windows/WindowsPlatformServices.cs | 待逐项复验 |
| OCR-005 | 已实现 | TextRecognition.cs / OcrResultWindow.cs | Views/OcrWindow.cs / Platform/MacPlatformServices.cs / Platform/windows/WindowsPlatformServices.cs | 待逐项复验 |
| OCR-006 | 已实现 | TextRecognition.cs / OcrResultWindow.cs | Views/OcrWindow.cs / Platform/MacPlatformServices.cs / Platform/windows/WindowsPlatformServices.cs | 待逐项复验 |
| OCR-007 | 已实现 | TextRecognition.cs / OcrResultWindow.cs | Views/OcrWindow.cs / Platform/MacPlatformServices.cs / Platform/windows/WindowsPlatformServices.cs | 待逐项复验 |
| REC-001 | 已实现 | ScreenRegionRecorder.cs / RecordingControlWindow.cs / RecordingReviewWindow.cs | Views/RecordingControlWindow.cs / Views/RecordingReviewWindow.cs / Models/RecordingOperation.cs / Platform/*RegionRecorder.cs | Mac 1.1.8/1.1.9 从截图选区进入独立控制、停止回放通过；Windows 1.1.11 安装版实际静音采集、停止解码通过，完整界面待验收 |
| REC-002 | 已实现 | ScreenRegionRecorder.cs / RecordingControlWindow.cs / RecordingReviewWindow.cs | Views/RecordingControlWindow.cs / Views/RecordingReviewWindow.cs / Models/RecordingOperation.cs / Platform/*RegionRecorder.cs | Mac 默认 10 FPS、切换 25 FPS、暂停冻结/继续/停止通过；Windows 1.1.11 的 10 FPS 暂停画面排除及有效时长通过；边框排除、其他帧率和完整界面待复验 |
| REC-003 | 已实现 | ScreenRegionRecorder.cs / RecordingControlWindow.cs / RecordingReviewWindow.cs | Views/RecordingControlWindow.cs / Views/RecordingReviewWindow.cs / Models/RecordingOperation.cs / Platform/*RegionRecorder.cs | Mac 25 FPS、400×250 动态 H.264 与系统 AAC 测试音通过；音频降级、指针及 Windows 待验收 |
| REC-004 | 已实现 | ScreenRegionRecorder.cs / RecordingControlWindow.cs / RecordingReviewWindow.cs | Views/RecordingControlWindow.cs / Views/RecordingReviewWindow.cs / Models/RecordingOperation.cs / Platform/*RegionRecorder.cs | Mac 动态回放、元数据、暂停与有效时长通过；Windows 1.1.11 实采母版的包内原生解码通过；完整回放界面及快捷键待验收 |
| REC-005 | 已实现 | ScreenRegionRecorder.cs / RecordingControlWindow.cs / RecordingReviewWindow.cs | Views/RecordingControlWindow.cs / Views/RecordingReviewWindow.cs / Models/RecordingOperation.cs / Platform/*RegionRecorder.cs | Mac 重录后默认 MP4、切换 GIF/WebP 通过；Windows 实际格式交互待验收 |
| REC-006 | 已实现 | ScreenRegionRecorder.cs / RecordingControlWindow.cs / RecordingReviewWindow.cs | Views/RecordingControlWindow.cs / Views/RecordingReviewWindow.cs / Models/RecordingOperation.cs / Platform/*RegionRecorder.cs | Mac 实际 GIF、WebP、MP4 保存已验证；MP4 有声，WebP 循环且不放大；Windows 1.1.11 的 320×240 实采三格式导出通过；大尺寸及完整格式交互待验收 |
| REC-007 | 已实现 | ScreenRegionRecorder.cs / RecordingControlWindow.cs / RecordingReviewWindow.cs | Views/RecordingControlWindow.cs / Views/RecordingReviewWindow.cs / Models/RecordingOperation.cs / Platform/*RegionRecorder.cs | 自动化文件保护/取消测试通过；实际转换保存通过；实际取消、失败恢复待验收 |
| REC-008 | 已实现 | ScreenRegionRecorder.cs / RecordingControlWindow.cs / RecordingReviewWindow.cs | Views/RecordingControlWindow.cs / Views/RecordingReviewWindow.cs / Models/RecordingOperation.cs / Platform/*RegionRecorder.cs | Mac 放弃确认、重录、保存后进程存活且重新打开主窗通过；实际异常路径及 Windows 待验收 |
| PIN-001 | 已实现 | PinnedImageWindow.cs / ScreenPasteModule.cs | Views/PinnedWindow.cs | 待逐项复验 |
| PIN-002 | 已实现 | PinnedImageWindow.cs / ScreenPasteModule.cs | Views/PinnedWindow.cs / Models/ClipboardReader.cs / DesktopController.cs | 格式回退、占用三轮上限、恢复及超长文字画布测试通过；实际剪贴板交互待复验 |
| PIN-003 | 已实现 | PinnedImageWindow.cs / ScreenPasteModule.cs | Views/PinnedWindow.cs | 待逐项复验 |
| PIN-004 | 已实现 | PinnedImageWindow.cs / ScreenPasteModule.cs | Views/PinnedWindow.cs | 待逐项复验 |
| PIN-005 | 已实现 | PinnedImageWindow.cs / ScreenPasteModule.cs | Views/PinnedWindow.cs | Mac 图片复制后关闭来源，跨应用粘贴尺寸及像素一致、未崩溃；标注提交与其他菜单交互待复验 |
| PIN-006 | 已实现 | PinnedImageWindow.cs / ScreenPasteModule.cs | Views/PinnedWindow.cs | 待逐项复验 |
| PIN-007 | 已实现 | PinnedImageWindow.cs / ScreenPasteModule.cs | Views/PinnedWindow.cs | 待逐项复验 |
| PIN-008 | 已实现 | PinnedImageWindow.cs / ScreenPasteModule.cs | Views/PinnedWindow.cs | 待逐项复验 |
| APP-001 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs | Mac 1.1.9 隐藏与最小化后从 Finder 重新打开恢复既有主窗口、进程不变；Windows 实际重复启动待验收 |
| APP-002 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs | 待逐项复验 |
| APP-003 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs / Platform/*StartupRegistration.cs | 设置已迁移，布局/串行写入/异常状态自动测试通过；1.1.5 已移除搜索，Mac 页面导航与图片 OCR 通过；启动注册及其他交互待实机验收 |
| APP-004 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs | 待逐项复验 |
| APP-005 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs / Platform/*StartupRegistration.cs | 设置已迁移，布局/串行写入/异常状态自动测试通过；1.1.5 已移除搜索，Mac 页面导航与图片 OCR 通过；启动注册及其他交互待实机验收 |
| APP-006 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs | 待逐项复验 |
| APP-007 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs | 待逐项复验 |
| APP-008 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs / Platform/*StartupRegistration.cs | 设置已迁移，布局/串行写入/异常状态自动测试通过；1.1.5 已移除搜索，Mac 页面导航与图片 OCR 通过；启动注册及其他交互待实机验收 |
| APP-009 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs | 待逐项复验 |
| APP-010 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs / Platform/*StartupRegistration.cs | 设置已迁移，布局/串行写入/异常状态自动测试通过；1.1.5 已移除搜索，Mac 页面导航与图片 OCR 通过；启动注册及其他交互待实机验收 |
| APP-011 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs / Platform/*StartupRegistration.cs | 设置已迁移，布局/串行写入/异常状态自动测试通过；1.1.5 已移除搜索，Mac 页面导航与图片 OCR 通过；启动注册及其他交互待实机验收 |
| APP-012 | 已实现 | MainWindow.xaml.cs / App.xaml.cs / StartupManager.cs | App.cs / DesktopController.cs / Views/MainWindow.cs / Platform/*StartupRegistration.cs | 设置已迁移，布局/串行写入/异常状态自动测试通过；1.1.5 已移除搜索，Mac 页面导航与图片 OCR 通过；启动注册及其他交互待实机验收 |
| UI-001 | 已实现 | TboxUi.cs / MainWindow.xaml（旧外观已被本轮需求覆盖） | Views/DesignTokens.cs / Views/Ui.cs / Views/MainWindow.cs | 1.1.5 共用令牌、浅深布局及对比度测试通过；Mac 导航通过；Windows 实机待验收 |
| UI-002 | 已实现 | TboxUi.cs / MainWindow.xaml（旧外观已被本轮需求覆盖） | Views/DesignTokens.cs / Views/Ui.cs / Views/MainWindow.cs | 1.1.5 共用令牌、浅深布局及对比度测试通过；Mac 导航通过；Windows 实机待验收 |
| UI-003 | 已实现 | TboxUi.cs / MainWindow.xaml（旧外观已被本轮需求覆盖） | Views/DesignTokens.cs / Views/Ui.cs / Views/MainWindow.cs | 1.1.5 共用令牌、浅深布局及对比度测试通过；Mac 导航通过；Windows 实机待验收 |
| UI-004 | 已实现 | TboxUi.cs / MainWindow.xaml（旧外观已被本轮需求覆盖） | Views/DesignTokens.cs / Views/Ui.cs / Views/MainWindow.cs | 1.1.5 共用令牌、浅深布局及对比度测试通过；Mac 导航通过；Windows 实机待验收 |
| UI-005 | 已实现 | TboxUi.cs / MainWindow.xaml | Views/Ui.cs | 待逐项复验 |
| UI-006 | 已实现 | TboxUi.cs / MainWindow.xaml | Views/Ui.cs | 待逐项复验 |
| UI-007 | 已实现 | TboxUi.cs / MainWindow.xaml | Views/Ui.cs | 待逐项复验 |
| UI-008 | 已实现 | TboxUi.cs / MainWindow.xaml | Views/Ui.cs | 待逐项复验 |
| UI-009 | 新增 | 用户指定 v5 倒品字 SVG | assets/branding/tbox.svg / scripts/generate-app-icons.py / App.cs | 1.1.12 两平台新图标安装验证通过；Mac ICNS 像素一致、正常启动及权限保留，Windows 安装图块与 EXE 七尺寸图标完全一致 |
| REL-001 | 已实现 | 提交 `0f88802` 的 scripts/package-msix.ps1 / docs/release-history.md | scripts/package-desktop-windows.ps1 / scripts/package-macos.sh | 待逐项复验 |
| REL-002 | 已实现 | 提交 `0f88802` 的 scripts/package-msix.ps1 / docs/release-history.md | scripts/package-desktop-windows.ps1 / scripts/package-macos.sh | 待逐项复验 |
| REL-003 | 已实现 | 提交 `0f88802` 的 scripts/package-msix.ps1 / docs/release-history.md | scripts/package-desktop-windows.ps1 / scripts/package-macos.sh | 待逐项复验 |
| REL-004 | 已实现 | 提交 `0f88802` 的 scripts/package-msix.ps1 / docs/release-history.md | scripts/package-desktop-windows.ps1 / scripts/package-macos.sh | 待逐项复验 |
| REL-005 | 已实现 | 提交 `0f88802` 的 scripts/package-msix.ps1 / docs/release-history.md | scripts/package-desktop-windows.ps1 / scripts/package-macos.sh | 待逐项复验 |
| REL-006 | 已实现 | 提交 `0f88802` 的 scripts/package-msix.ps1 / docs/release-history.md | scripts/package-desktop-windows.ps1 / scripts/package-macos.sh | 待逐项复验 |

录屏实现进展（2026-11-07）：Windows 链接原 `ScreenRegionRecorder`，Mac 使用 ScreenCaptureKit + AVAssetWriter；共用操作负责声音失败降级、暂停时钟、等待原生释放再清理。回放使用 LibVLCSharp 的 Avalonia 组件，GIF/WebP 使用外部 FFmpeg 进程。32 项桌面测试、95 项核心测试和两目标编译已通过；Mac 媒体组件打包与真实回放仍在验证，不能视为完成发布。

Mac 实际静音录制首轮（1.1.6，2026-11-07）：正常启动的安装版从截图选区进入录屏控制，默认 10 FPS、系统声音关闭；开始、暂停状态、继续、停止进入回放均通过。原生回放时间从 00:00 推进到 00:07。选择 GIF 并通过原生保存面板导出到本地 `TEMP/recording-real-test/1.1.6/recording-silent.gif`；结果尺寸 300×200、94 帧、7830 ms、无限循环。该小区域画面静止，因此只验证静态画面时长保持，不能证明动态内容或音画同步。导出后回放关闭，录屏会话目录为空。实际 WebP/MP4 导出、系统声音、重录、不同帧率、动态内容与多屏仍待后续实机验收；现有合成媒体 CI 不替代这些检查。
