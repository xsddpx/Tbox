#!/usr/bin/env python3
"""Generate platform icon sizes from the approved SVG and its raster export."""
from pathlib import Path
import xml.etree.ElementTree as ET

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "assets/branding/tbox.svg"
DESTINATION = ROOT / "src/Tbox.Desktop/Assets"
MENU_ICON = ROOT / "src/Tbox.Desktop/Platform/macos/menu-bar-icon.png"
WINDOWS_TARGET_SIZES = (16, 20, 24, 30, 32, 36, 40, 44, 48, 60, 64, 72, 80, 96, 256)
WINDOWS_TRAY_SIZES = (16, 20, 24, 28, 32, 40, 48, 64)


def main():
    svg = ET.parse(SOURCE).getroot()
    if (svg.get("width"), svg.get("height")) != ("1024", "1024"):
        raise ValueError("图标原稿输出尺寸须为 1024×1024。")
    # The menu-bar template has wider gaps and a simplified T for small sizes.
    with Image.open(MENU_ICON) as template:
        if template.size != (64, 64) or template.mode != "RGBA" or template.getchannel("A").getextrema() != (0, 255):
            raise ValueError("请先将 menu-bar.svg 渲染为 64×64 的透明模板。")
    # The full-size export preserves the SVG gradients and edges exactly
    # as reviewed. Pillow only resizes those pixels for the platform assets.
    with Image.open(DESTINATION / "AppIcon.png") as source:
        if source.size != (1024, 1024) or source.mode != "RGBA":
            raise ValueError("AppIcon.png 须为 1024×1024 的 RGBA 渲染图。")
        alpha = source.getchannel("A")
        # The solid tile must touch all four sides. Ignore any faint shadow.
        if alpha.point(lambda value: 255 if value >= 128 else 0).getbbox() != (0, 0, *source.size):
            raise ValueError("AppIcon.png 的底座须贴齐画板四边，不留透明边距。")
        if alpha.getextrema() != (0, 255):
            raise ValueError("AppIcon.png 须保留圆角外的透明区域。")

        def render(size):
            return source.resize((size, size), Image.Resampling.LANCZOS)

        def save_ico(name, sizes):
            frames = [render(size) for size in sizes]
            frames[-1].save(DESTINATION / name, sizes=[frame.size for frame in frames],
                            append_images=frames[:-1])

        for name, size in {"StoreLogo.png": 50, "Square44x44Logo.png": 44, "Square150x150Logo.png": 150}.items():
            render(size).save(DESTINATION / name, optimize=True)
        wide = Image.new("RGBA", (310, 150))
        wide.alpha_composite(render(150), (80, 0))
        wide.save(DESTINATION / "Wide310x150Logo.png", optimize=True)

        # Start and task switching use shell assets. The notification area
        # instead uses the icon supplied by the running application.
        for size in WINDOWS_TARGET_SIZES:
            render(size).save(
                DESTINATION / f"Square44x44Logo.targetsize-{size}_altform-unplated.png",
                optimize=True,
            )

        save_ico("Tbox.ico", (16, 24, 32, 48, 64, 128, 256))
        save_ico("WindowsTrayIcon.ico", WINDOWS_TRAY_SIZES)
    print("Generated Windows PNG/ICO and verified the macOS menu bar template.")


if __name__ == "__main__":
    main()
