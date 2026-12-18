"""Compile the SVG mark into PNG and native-size Windows ICO assets.

Requires Pillow. Geometry, gradients, clip paths, and blur glows come directly
from the checked-in SVG, with each ICO size rasterized separately at
supersampled resolution so 16/20/24/32 px retain crisp edges and contrast.
"""
from __future__ import annotations

import math
import re
import xml.etree.ElementTree as ET
from pathlib import Path

from PIL import Image, ImageChops, ImageColor, ImageDraw, ImageFilter

_TOKEN_RE = re.compile(r"[A-Za-z]|[-+]?(?:\d*\.\d+|\d+)(?:[eE][-+]?\d+)?")
_URL_RE = re.compile(r"^url\(#([^)]+)\)$")


def _local_tag(element: ET.Element) -> str:
    return element.tag.rsplit("}", 1)[-1]


def _parse_color(value: str, opacity: float = 1.0) -> tuple[int, int, int, int]:
    rgb = ImageColor.getrgb(value)
    r, g, b = rgb[0], rgb[1], rgb[2]
    a = rgb[3] if len(rgb) > 3 else 255
    return (r, g, b, max(0, min(255, round(a * opacity))))


def _parse_stops(gradient: ET.Element) -> list[tuple[float, tuple[int, int, int, int]]]:
    stops: list[tuple[float, tuple[int, int, int, int]]] = []
    for child in gradient:
        if _local_tag(child) != "stop":
            continue
        raw_offset = child.attrib.get("offset", "0").strip()
        offset = float(raw_offset[:-1]) / 100.0 if raw_offset.endswith("%") else float(raw_offset)
        color = child.attrib.get("stop-color", "#000000")
        stop_opacity = float(child.attrib.get("stop-opacity", "1"))
        stops.append((max(0.0, min(1.0, offset)), _parse_color(color, stop_opacity)))
    stops.sort(key=lambda item: item[0])
    return stops or [(0.0, (0, 0, 0, 255)), (1.0, (255, 255, 255, 255))]


def _sample_stops(stops: list[tuple[float, tuple[int, int, int, int]]], t: float) -> tuple[int, int, int, int]:
    if t <= stops[0][0]:
        return stops[0][1]
    if t >= stops[-1][0]:
        return stops[-1][1]
    for (t0, c0), (t1, c1) in zip(stops, stops[1:]):
        if t <= t1:
            span = t1 - t0
            ratio = 0.0 if span <= 1e-9 else (t - t0) / span
            return (
                round(c0[0] + (c1[0] - c0[0]) * ratio),
                round(c0[1] + (c1[1] - c0[1]) * ratio),
                round(c0[2] + (c1[2] - c0[2]) * ratio),
                round(c0[3] + (c1[3] - c0[3]) * ratio),
            )
    return stops[-1][1]


def _build_gradient_texture(
    element: ET.Element, view_size: float, canvas_size: int
) -> Image.Image:
    """Rasterize linearGradient or radialGradient quickly and scale to canvas."""
    tex_size = 256
    scale = tex_size / view_size
    stops = _parse_stops(element)
    tag = _local_tag(element)
    tex = Image.new("RGBA", (tex_size, tex_size))
    pixels = tex.load()

    if tag == "linearGradient":
        x1 = float(element.attrib.get("x1", "0")) * scale
        y1 = float(element.attrib.get("y1", "0")) * scale
        x2 = float(element.attrib.get("x2", str(view_size))) * scale
        y2 = float(element.attrib.get("y2", "0")) * scale
        dx, dy = x2 - x1, y2 - y1
        denom = dx * dx + dy * dy or 1.0
        for py in range(tex_size):
            y = py + 0.5
            base = (y - y1) * dy
            for px in range(tex_size):
                t = ((px + 0.5 - x1) * dx + base) / denom
                pixels[px, py] = _sample_stops(stops, t)
    elif tag == "radialGradient":
        cx = float(element.attrib.get("cx", str(view_size / 2))) * scale
        cy = float(element.attrib.get("cy", str(view_size / 2))) * scale
        r = float(element.attrib.get("r", str(view_size / 2))) * scale or 1.0
        for py in range(tex_size):
            dy = py + 0.5 - cy
            for px in range(tex_size):
                dx = px + 0.5 - cx
                pixels[px, py] = _sample_stops(stops, math.hypot(dx, dy) / r)
    else:
        raise ValueError(f"Unsupported gradient tag: {tag}")

    return tex if canvas_size == tex_size else tex.resize((canvas_size, canvas_size), Image.Resampling.BILINEAR)


def _tessellate_path(d: str, scale: float) -> list[list[tuple[float, float]]]:
    """Convert SVG path commands (M/L/H/V/Q/C/Z) into subpaths of 2D points."""
    tokens = _TOKEN_RE.findall(d)
    index = 0
    subpaths: list[list[tuple[float, float]]] = []
    current: list[tuple[float, float]] = []
    cx = cy = sx = sy = 0.0
    cmd = ""

    def next_float() -> float:
        nonlocal index
        val = float(tokens[index])
        index += 1
        return val

    def has_number() -> bool:
        return index < len(tokens) and not tokens[index].isalpha()

    steps = 32
    while index < len(tokens):
        if tokens[index].isalpha():
            cmd = tokens[index]
            index += 1
        if cmd in ("M", "m"):
            rel = cmd == "m"
            first = True
            while has_number():
                nx, ny = next_float(), next_float()
                if rel:
                    nx += cx
                    ny += cy
                cx, cy = nx, ny
                if first:
                    if current:
                        subpaths.append(current)
                    current = [(cx * scale, cy * scale)]
                    sx, sy = cx, cy
                    first = False
                    cmd = "l" if rel else "L"
                else:
                    current.append((cx * scale, cy * scale))
        elif cmd in ("L", "l"):
            rel = cmd == "l"
            while has_number():
                nx, ny = next_float(), next_float()
                if rel:
                    nx += cx
                    ny += cy
                cx, cy = nx, ny
                current.append((cx * scale, cy * scale))
        elif cmd in ("H", "h"):
            rel = cmd == "h"
            while has_number():
                nx = next_float() + (cx if rel else 0.0)
                cx = nx
                current.append((cx * scale, cy * scale))
        elif cmd in ("V", "v"):
            rel = cmd == "v"
            while has_number():
                ny = next_float() + (cy if rel else 0.0)
                cy = ny
                current.append((cx * scale, cy * scale))
        elif cmd in ("Q", "q"):
            rel = cmd == "q"
            while has_number():
                qx, qy, nx, ny = next_float(), next_float(), next_float(), next_float()
                if rel:
                    qx += cx
                    qy += cy
                    nx += cx
                    ny += cy
                x0, y0 = cx, cy
                for step in range(1, steps + 1):
                    t = step / steps
                    mt = 1.0 - t
                    px = mt * mt * x0 + 2 * mt * t * qx + t * t * nx
                    py = mt * mt * y0 + 2 * mt * t * qy + t * t * ny
                    current.append((px * scale, py * scale))
                cx, cy = nx, ny
        elif cmd in ("C", "c"):
            rel = cmd == "c"
            while has_number():
                x1, y1, x2, y2, nx, ny = (next_float() for _ in range(6))
                if rel:
                    x1 += cx
                    y1 += cy
                    x2 += cx
                    y2 += cy
                    nx += cx
                    ny += cy
                x0, y0 = cx, cy
                for step in range(1, steps + 1):
                    t = step / steps
                    mt = 1.0 - t
                    px = mt**3 * x0 + 3 * mt**2 * t * x1 + 3 * mt * t**2 * x2 + t**3 * nx
                    py = mt**3 * y0 + 3 * mt**2 * t * y1 + 3 * mt * t**2 * y2 + t**3 * ny
                    current.append((px * scale, py * scale))
                cx, cy = nx, ny
        elif cmd in ("Z", "z"):
            cx, cy = sx, sy
            if current:
                subpaths.append(current)
                current = []
        else:
            raise ValueError(f"Unsupported SVG path command: {cmd}")
    if current:
        subpaths.append(current)
    return subpaths


def _draw_shape_geometry(
    draw: ImageDraw.ImageDraw,
    element: ET.Element,
    scale: float,
    fill: int | tuple[int, int, int, int] | None,
    stroke: int | tuple[int, int, int, int] | None,
    stroke_width: int,
) -> None:
    tag = _local_tag(element)
    if tag == "rect":
        x = float(element.attrib.get("x", "0")) * scale
        y = float(element.attrib.get("y", "0")) * scale
        w = float(element.attrib["width"]) * scale
        h = float(element.attrib["height"]) * scale
        r = float(element.attrib.get("rx", element.attrib.get("ry", "0"))) * scale
        if r > 0:
            draw.rounded_rectangle((x, y, x + w, y + h), radius=r, fill=fill, outline=stroke, width=stroke_width)
        else:
            draw.rectangle((x, y, x + w, y + h), fill=fill, outline=stroke, width=stroke_width)
    elif tag == "polygon":
        points = [
            tuple(float(v) * scale for v in pair.split(","))
            for pair in element.attrib["points"].split()
        ]
        if fill is not None:
            draw.polygon(points, fill=fill)
        if stroke is not None and stroke_width > 0:
            draw.line(points + [points[0]], fill=stroke, width=stroke_width, joint="curve")
    elif tag == "path":
        for pts in _tessellate_path(element.attrib["d"], scale):
            if len(pts) < 2:
                continue
            if fill is not None and len(pts) >= 3:
                draw.polygon(pts, fill=fill)
            if stroke is not None and stroke_width > 0:
                draw.line(pts + [pts[0]], fill=stroke, width=stroke_width, joint="curve")
    elif tag == "line":
        x1 = float(element.attrib["x1"]) * scale
        y1 = float(element.attrib["y1"]) * scale
        x2 = float(element.attrib["x2"]) * scale
        y2 = float(element.attrib["y2"]) * scale
        if stroke is not None and stroke_width > 0:
            draw.line((x1, y1, x2, y2), fill=stroke, width=stroke_width)
            if element.attrib.get("stroke-linecap") == "round":
                radius = stroke_width / 2.0
                for px, py in ((x1, y1), (x2, y2)):
                    draw.ellipse((px - radius, py - radius, px + radius, py + radius), fill=stroke)
    elif tag in ("circle", "ellipse"):
        cx = float(element.attrib.get("cx", "0")) * scale
        cy = float(element.attrib.get("cy", "0")) * scale
        rx = float(element.attrib.get("rx", element.attrib.get("r", "0"))) * scale
        ry = float(element.attrib.get("ry", element.attrib.get("r", "0"))) * scale
        draw.ellipse((cx - rx, cy - ry, cx + rx, cy + ry), fill=fill, outline=stroke, width=stroke_width)
    else:
        raise ValueError(f"Unsupported SVG geometry: {tag}")


def _paint_paint_server(
    canvas_size: int,
    paint: str,
    paint_opacity: float,
    mask_fn,
    gradients: dict[str, Image.Image],
) -> Image.Image:
    match = _URL_RE.match(paint.strip())
    if match:
        grad = gradients[match.group(1)]
        mask = Image.new("L", (canvas_size, canvas_size), 0)
        mask_fn(ImageDraw.Draw(mask), 255)
        if paint_opacity < 1.0:
            mask = mask.point(lambda v: round(v * paint_opacity))
        layer = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
        alpha = ImageChops.multiply(grad.getchannel("A"), mask)
        layer.paste(grad, (0, 0))
        layer.putalpha(alpha)
        return layer

    layer = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    rgba = _parse_color(paint, paint_opacity)
    mask_fn(ImageDraw.Draw(layer), rgba)
    return layer


def render_svg(svg_path: Path, size: int) -> Image.Image:
    """Rasterize the SVG icon at supersampled resolution and downsample cleanly."""
    svg = ET.parse(svg_path).getroot()
    view_size = float(svg.attrib["width"])
    canvas_size = max(size * 8, 512)
    scale = canvas_size / view_size

    gradients: dict[str, Image.Image] = {}
    clips: dict[str, Image.Image] = {}
    filters: dict[str, float] = {}

    defs = next((child for child in svg if _local_tag(child) == "defs"), None)
    if defs is not None:
        for item in defs:
            tag = _local_tag(item)
            item_id = item.attrib.get("id")
            if not item_id:
                continue
            if tag in ("linearGradient", "radialGradient"):
                gradients[item_id] = _build_gradient_texture(item, view_size, canvas_size)
            elif tag == "clipPath":
                clip_mask = Image.new("L", (canvas_size, canvas_size), 0)
                clip_draw = ImageDraw.Draw(clip_mask)
                for shape in item:
                    _draw_shape_geometry(clip_draw, shape, scale, 255, None, 0)
                clips[item_id] = clip_mask
            elif tag == "filter":
                blur = next((child for child in item if _local_tag(child) == "feGaussianBlur"), None)
                if blur is not None:
                    filters[item_id] = float(blur.attrib.get("stdDeviation", "0"))

    def render_node(node: ET.Element) -> Image.Image:
        tag = _local_tag(node)
        layer = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
        if tag == "g":
            for child in node:
                layer.alpha_composite(render_node(child))
        else:
            fill = node.attrib.get("fill", "none")
            stroke = node.attrib.get("stroke", "none")
            fill_opacity = float(node.attrib.get("fill-opacity", "1"))
            stroke_opacity = float(node.attrib.get("stroke-opacity", "1"))
            stroke_width = max(1, round(float(node.attrib.get("stroke-width", "1")) * scale)) if stroke != "none" else 0
            if fill != "none":
                filled = _paint_paint_server(
                    canvas_size,
                    fill,
                    fill_opacity,
                    lambda d, c: _draw_shape_geometry(d, node, scale, c, None, 0),
                    gradients,
                )
                layer.alpha_composite(filled)
            if stroke != "none" and stroke_width > 0:
                stroked = _paint_paint_server(
                    canvas_size,
                    stroke,
                    stroke_opacity,
                    lambda d, c: _draw_shape_geometry(d, node, scale, None, c, stroke_width),
                    gradients,
                )
                layer.alpha_composite(stroked)

        opacity = float(node.attrib.get("opacity", "1"))
        if opacity < 1.0:
            layer.putalpha(layer.getchannel("A").point(lambda v: round(v * opacity)))

        filter_ref = node.attrib.get("filter")
        if filter_ref:
            match = _URL_RE.match(filter_ref.strip())
            if match and match.group(1) in filters:
                layer = layer.filter(ImageFilter.GaussianBlur(radius=filters[match.group(1)] * scale))

        clip_ref = node.attrib.get("clip-path")
        if clip_ref:
            match = _URL_RE.match(clip_ref.strip())
            if match and match.group(1) in clips:
                alpha = ImageChops.multiply(layer.getchannel("A"), clips[match.group(1)])
                layer.putalpha(alpha)

        return layer

    canvas = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    for element in svg:
        if _local_tag(element) == "defs":
            continue
        canvas.alpha_composite(render_node(element))
    return canvas.resize((size, size), Image.Resampling.LANCZOS)


def main() -> None:
    assets = Path(__file__).resolve().parents[1] / "src/Dlss5Demo.App/Assets"
    svg_path = assets / "dlss5-video-enc.svg"
    sizes = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
    images = [render_svg(svg_path, size) for size in sizes]
    images[-1].save(assets / "dlss5-video-enc.png")
    images[-1].save(assets / "dlss5-video-enc.ico", sizes=[(s, s) for s in sizes], append_images=images[:-1])
    print("Updated PNG and ICO:", ", ".join(str(s) for s in sizes))


if __name__ == "__main__":
    main()
