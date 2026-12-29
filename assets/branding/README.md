# Tbox 软件图标

[tbox.svg](tbox.svg) 为 1024 × 1024 原稿。错开的紫色、青色和黄绿色卡片呼应暂存台，最前方的深色 T 在小尺寸下仍有完整横画。彩色底座贴齐画板，圆角外透明。[menu-bar.svg](menu-bar.svg) 为 64 × 64 的独立单色模板，卡片间隙加宽、T 镂空，由 macOS 菜单栏着色。

在仓库根目录使用装有 sharp 的 Node.js 和装有 Pillow 的 Python 生成资源。

```sh
node -e "require('sharp')('assets/branding/tbox.svg').png().toFile('src/Tbox.Desktop/Assets/AppIcon.png')"
node -e "require('sharp')('assets/branding/menu-bar.svg').png().toFile('src/Tbox.Desktop/Platform/macos/menu-bar-icon.png')"
python3 scripts/generate-app-icons.py
```

生成脚本检查两张 RGBA 渲染图的尺寸、透明度和彩色底座边界，然后生成 Windows 图块、15 个无底板 Shell 尺寸、7 帧程序图标、8 帧托盘图标。Mac 构建脚本由彩色 PNG 生成 Dock 和访达使用的 ICNS。替换图标后还要核对菜单栏模板、16 像素托盘、44 像素程序图标和安装包内实际资源。
