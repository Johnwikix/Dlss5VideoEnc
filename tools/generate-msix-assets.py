"""Generate the six MSIX tile assets from the checked-in SVG mark.

Delegates SVG rasterization to tools/generate-icon.py so packaging icons stay
identical to the application icon. Requires Pillow.
"""
from __future__ import annotations

import importlib.util
from pathlib import Path

from PIL import Image

repo = Path(__file__).resolve().parents[1]
svg_path = repo / "src/Dlss5Demo.App/Assets/dlss5-video-enc.svg"
output = repo / "packaging/Dlss5VideoEnc.Msix/Assets"
background = "#0E141B"

_icon_spec = importlib.util.spec_from_file_location(
    "generate_icon", Path(__file__).resolve().with_name("generate-icon.py")
)
assert _icon_spec and _icon_spec.loader
_icon_module = importlib.util.module_from_spec(_icon_spec)
_icon_spec.loader.exec_module(_icon_module)
render_svg = _icon_module.render_svg


def wide(width: int = 310, height: int = 150) -> Image.Image:
    """Wide tile: dark obsidian brand background with the square mark centered."""
    tile = Image.new("RGBA", (width, height), background)
    mark = render_svg(svg_path, 128)
    tile.alpha_composite(mark, ((width - mark.width) // 2, (height - mark.height) // 2))
    return tile


def main() -> None:
    output.mkdir(parents=True, exist_ok=True)
    assets = {
        "StoreLogo.png": render_svg(svg_path, 50),
        "Square44x44Logo.png": render_svg(svg_path, 44),
        "Square71x71Logo.png": render_svg(svg_path, 71),
        "Square150x150Logo.png": render_svg(svg_path, 150),
        "Square310x310Logo.png": render_svg(svg_path, 310),
        "Wide310x150Logo.png": wide(),
    }
    for name, image in assets.items():
        image.save(output / name)
        print(f"{name}: {image.width}x{image.height}")


if __name__ == "__main__":
    main()
