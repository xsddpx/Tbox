# Tbox

## 产品目标

在同一个桌面窗口里完成截图、素材处理和日常操作。常用功能可以从左侧面板直接打开，也能在处理素材时就地使用。

## 当前功能

**[下载最新正式版](https://github.com/xsddpx/Tbox/releases/latest)** · Windows 11 x64（MSIX） · 新版 Mac 要求 macOS 26+ Apple Silicon（ZIP） · [系统要求、安装与权限说明](docs/releases/INSTALL.md)

单击 Windows 托盘或 Mac 菜单栏的 Tbox 图标，打开「截图」。左侧按名称直接切换面板，点击左下角在当前窗口打开[设置](docs/images/desktop-settings.png)，可切换[浅色](docs/images/desktop-settings-light.png)或深色。按 Esc 返回原页。重新呼出已打开的窗口会保留所在页。

![Tbox 截图与九个面板](docs/images/desktop-capture.png)

点左上角的 Tbox 标志回到[暂存台](docs/images/desktop-shelf.png)，拖入、粘贴或添加素材。右键点「开始截图」可直接长截图、录屏、贴出剪贴板或识别图片中的文字。

- **暂存台**　双指横滑或按左右键切换，空格预览或暂停。点左下角「全部素材」打开[多选网格](docs/images/desktop-shelf-grid.png)。可拖出文件、批量移除或撤销，原件仍保留。暂存台本次运行最多保留 200 项。退出前请将需要的临时结果和文字另存。
- **浮动条与隐私**　点暂存台右下角收起，或在卡片页按 Esc。底栏的眼睛可以同时隐藏最近截图和暂存台预览。自动播放、贴图后收起和浮动条自动收起可在暂存台右上角的[暂存台设置](docs/images/desktop-shelf-preferences.png)中调整。

- **文件夹跳转**　系统打开、保存和选择文件夹的对话框旁会显示跳转栏。它最多推荐三个最近使用且仍打开的目录。可按名称或路径搜索、收藏常用目录，也可打开最近跳转过的位置。在「文件夹跳转 → 文件对话框」打开「启用文件夹跳转快捷键」后，可按快捷键直达首个推荐目录。跳转后保留保存对话框中已输入的文件名。Mac 需要辅助功能权限。
- **截图与标注**　在任一显示器框选区域，或选择检测到的窗口。支持箭头、画笔、文字、序号和马赛克等标注，松手后在[工具栏](docs/images/desktop-toolbar.png)上点「复制」或按 Enter，也可保存或贴到屏幕上。空格隐藏或恢复工具栏。
- **贴图**　把截图或剪贴板中的图片、图片文件和文字固定在屏幕上，可拖动、缩放和裁剪。选中贴图后按空格打开标注工具栏。
- **长截图**　手动纵向滚动时实时拼接和预览，可保存、复制或贴出整张长图。
- **区域录屏**　录制选区时可暂停、继续并选择是否录制系统声音。完成后可预览并导出 MP4、GIF 或 WebP，其中 MP4 支持保留声音。
- **文字识别**　默认在本机提取文字，结果可编辑和复制。也可在结果窗点击「AI 识别」，选择支持图片输入的模型并确认发送。
- **截图历史**　截图时按 `,` / `.` 查看近期截图，重启后仍可找回选区并继续标注。可在「截图 → 存储与预览」中更改保存位置或清除历史。
- **模型服务**　从「翻译 → 模型服务」或「截图 → 文字识别 → 模型服务」管理同一组 OpenAI 兼容连接和可用模型，可拖动模型调整顺序。
- **翻译**　输入或粘贴文字，[选择语言和模型](docs/images/desktop-translation.png)后点击翻译。源语言可自动检测或手动指定，指定后可与目标语言交换。
- **图片缩放**　[小批量预览](docs/images/desktop-quick-resize.png)可点缩略图切换，4 张起显示列表。支持按比例或指定尺寸批量处理图片和文件夹，保留图像方向，覆盖原件前会确认。
- **视频转换**　可[先选导出格式](docs/images/desktop-video.png)，拖入视频或动图后定位单帧、裁剪片段、导出宫格图或转换成 MP4、GIF 和 WebP。可将结果加入暂存台。
- **保持唤醒**　可开启防止休眠，并按需要选择屏幕常亮和合盖时保持唤醒。
- **SSH 互连**　在本人绑定的电脑之间建立 SSH 连接，可从终端或 VS Code 打开。
- **Windows 集成**　[速览](docs/images/desktop-quick-look.png)、窗口置顶和资源管理器右键菜单。Mac 沿用访达与系统快速查看。
- **应用内更新**　在「设置 → 关于」的版本卡检查、下载并安装正式版更新。详见 [在线更新说明](docs/online-updates.md)。

在对应面板单击键帽，再按下新组合。按 Esc 取消。只有「打开主界面」在「设置 → 通用」修改。

| 动作 | Windows | macOS | 修改位置 |
| --- | --- | --- | --- |
| 打开主界面 | `Ctrl+Shift+~` | `Cmd+Shift+~` | 设置 → 通用 |
| 截图 | `Ctrl+Shift+1` | `Cmd+Shift+1` | 截图 → 快捷键 |
| 贴出剪贴板 | `Ctrl+Shift+2` | `Cmd+Shift+2` | 截图 → 快捷键 |
| 显示或隐藏全部贴图 | `Ctrl+Shift+3` | `Cmd+Shift+3` | 截图 → 快捷键 |
| 文件夹跳转（默认关闭） | `Ctrl+G` | `Control+G` | 文件夹跳转 → 文件对话框 |
| 速览 | 空格或自定义组合 | — | 速览 → 快捷键 |
| 窗口置顶（默认关闭） | `Win+Ctrl+T` | — | 窗口置顶 → 快捷键 |

升级时，已自定义的快捷键会保留。首次升级到带独立开关的版本时，文件夹跳转快捷键默认关闭。跳转栏可照常点击。macOS 默认由系统处理 `Cmd+Shift+3`。要用它显隐贴图，可在 Tbox 的「截图 → 快捷键」开启「接管 macOS 全屏截图快捷键」并授予辅助功能权限。关闭开关或退出 Tbox 后，快捷键交回系统。也可在 Tbox 中为显隐贴图选择其他组合。

[各版本更新说明](https://github.com/xsddpx/Tbox/releases)

[产品需求](docs/product-requirements.md) · [产品设计参考](docs/product-references.md) · [界面设计规范](docs/ui-design-system.md) · [跨平台验收](docs/cross-platform-acceptance.md) · [开发与打包](docs/cross-platform-architecture.md#本地开发与打包) · [发布历史](docs/release-history.md) · [第三方源码](docs/third-party-sources.md)
