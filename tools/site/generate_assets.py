"""Build the raster/social assets used by the ReleaseDeck website.

Usage: python tools/site/generate_assets.py <snapshot-dir> <website-assets-dir>
Requires Pillow only. Screenshot PNGs are rendered by ReleaseDeck's --snapshot mode.
"""
from __future__ import annotations

import math
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

W, H = 1200, 630
BG = (8, 11, 16)
INK = (245, 248, 252)
MUTED = (166, 179, 195)
FAINT = (112, 126, 145)
ACCENT = (168, 201, 255)
MINT = (122, 220, 195)

FONT_DIR = Path(r"C:\Windows\Fonts")


def font(name: str, size: int) -> ImageFont.FreeTypeFont:
    for candidate in (name, "segoeui.ttf", "msyh.ttc"):
        p = FONT_DIR / candidate
        if p.exists():
            try:
                return ImageFont.truetype(str(p), size)
            except OSError:
                continue
    return ImageFont.load_default()


def cn_bold(size: int) -> ImageFont.FreeTypeFont:
    return font("msyhbd.ttc", size)


def cn(size: int) -> ImageFont.FreeTypeFont:
    return font("msyh.ttc", size)


def latin(size: int, bold: bool = False) -> ImageFont.FreeTypeFont:
    return font("segoeuib.ttf" if bold else "segoeui.ttf", size)


def mono(size: int, bold: bool = False) -> ImageFont.FreeTypeFont:
    return font("consolab.ttf" if bold else "consola.ttf", size)


def rounded(draw: ImageDraw.ImageDraw, box, radius, fill=None, outline=None, width=1):
    draw.rounded_rectangle(box, radius=radius, fill=fill, outline=outline, width=width)


def draw_mark(size: int = 64, with_tile: bool = True) -> Image.Image:
    """Rounded ice-blue tile with three dark, slightly offset deck bars."""
    scale = 4
    s = size * scale
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    if with_tile:
        rounded(d, (0, 0, s - 1, s - 1), int(s * 0.25), fill=(211, 228, 251, 255))
    u = s / 64.0
    bar = (17 * u, 48 * u, 6 * u)
    # Deliberately staggered: a small "deck" of three bars.
    rounded(d, (17 * u, 19 * u, 48 * u, 25 * u), int(3 * u), fill=(15, 23, 35, 255))
    rounded(d, (17 * u, 29 * u, 42 * u, 35 * u), int(3 * u), fill=(20, 31, 47, 255))
    rounded(d, (24 * u, 39 * u, 48 * u, 45 * u), int(3 * u), fill=(27, 42, 64, 255))
    return img.resize((size, size), Image.Resampling.LANCZOS)


def make_icon_assets(out_dir: Path) -> None:
    assets = out_dir / "assets"
    assets.mkdir(parents=True, exist_ok=True)
    for size, name in ((32, "favicon-32.png"), (180, "apple-touch-icon.png"), (512, "logo-mark-512.png")):
        draw_mark(size).save(assets / name, optimize=True)

    # Full lock-up SVG for README / docs / press use.
    svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 210 56" role="img" aria-label="ReleaseDeck">
  <rect width="56" height="56" rx="14" fill="#d3e4fb"/>
  <g fill="#0f1723">
    <rect x="14.8" y="16.5" width="28" height="5.3" rx="2.65"/>
    <rect x="14.8" y="25.3" width="23" height="5.3" rx="2.65" fill="#14202f"/>
    <rect x="20" y="34" width="22" height="5.3" rx="2.65" fill="#1b2a40"/>
  </g>
  <text x="70" y="36" font-family="Segoe UI, sans-serif" font-weight="600" font-size="27" fill="#f5f8fc">ReleaseDeck</text>
</svg>
"""
    (assets / "logo.svg").write_text(svg, encoding="utf-8")
    favicon = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
  <rect width="64" height="64" rx="16" fill="#d3e4fb"/>
  <g fill="#0f1723">
    <rect x="17" y="19" width="31" height="6" rx="3"/>
    <rect x="17" y="29" width="25" height="6" rx="3" fill="#14202f"/>
    <rect x="24" y="39" width="24" height="6" rx="3" fill="#1b2a40"/>
  </g>
</svg>
"""
    (assets / "favicon.svg").write_text(favicon, encoding="utf-8")


def make_og(out_dir: Path, snapshot_dir: Path) -> None:
    canvas = Image.new("RGB", (W, H), BG)

    # Restrained cool glow behind the product window; one warm edge at the top.
    glow = Image.new("RGB", (W, H), BG)
    gd = ImageDraw.Draw(glow)
    gd.ellipse((650, -170, 1350, 430), fill=(20, 37, 60))
    gd.ellipse((-200, 340, 500, 850), fill=(15, 29, 30))
    gd.ellipse((730, 260, 1300, 760), fill=(24, 44, 74))
    glow = glow.filter(ImageFilter.GaussianBlur(130))
    base = Image.new("RGB", (W, H), BG)
    canvas = Image.blend(base, glow, 0.86)

    d = ImageDraw.Draw(canvas, "RGBA")
    # Faint dot grid, kept away from the headline.
    for x in range(42, W, 44):
        for y in range(40, H, 44):
            alpha = 15 if x < 590 else 11
            d.ellipse((x, y, x + 1.3, y + 1.3), fill=(255, 255, 255, alpha))
    d.line((0, 0, W, 0), fill=(162, 201, 255, 70), width=2)

    # Header: mark + wordmark.
    canvas.paste(draw_mark(56), (66, 56), draw_mark(56))
    d.text((140, 62), "ReleaseDeck", font=latin(30, True), fill=INK)
    pill_font = cn(16)
    pw = d.textlength("发布台", font=pill_font)
    rounded(d, (140 + 212, 67, 140 + 212 + pw + 24, 103), 11, fill=(255, 255, 255, 18), outline=(255, 255, 255, 26))
    d.text((140 + 212 + 12, 72), "发布台", font=pill_font, fill=MUTED)

    # Eyebrow + headline.
    d.text((72, 172), "LOCAL-FIRST RELEASE CONTROL", font=mono(15, True), fill=ACCENT)
    d.text((64, 205), "把发布，", font=cn_bold(82), fill=INK)
    d.text((64, 305), "理清楚。", font=cn_bold(82), fill=INK)

    sub_font = cn(24)
    for i, line in enumerate(("版本、预检与 GitHub Release，", "收进一个本地优先的 Windows 工作台。")):
        d.text((72, 440 + i * 39), line, font=sub_font, fill=MUTED)

    d.text((72, 560), "ReleaseHub.JudeKwong.com", font=latin(21, True), fill=ACCENT)
    d.text((72, 592), "0.1.0   ·   Windows x64   ·   MIT", font=mono(15), fill=FAINT)

    # Product window on the right, with a restrained glow and ring.
    shot_path = snapshot_dir / "01-overview.png"
    if shot_path.exists():
        shot = Image.open(shot_path).convert("RGB")
        sw = 510
        sh = round(shot.height * sw / shot.width)
        shot = shot.resize((sw, sh), Image.Resampling.LANCZOS)
        mask = Image.new("L", (sw, sh), 0)
        ImageDraw.Draw(mask).rounded_rectangle((0, 0, sw - 1, sh - 1), radius=16, fill=255)
        x, y = 632, 147

        shadow = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        ImageDraw.Draw(shadow).rounded_rectangle((x - 14, y + 22, x + sw + 14, y + sh + 28), radius=34, fill=(0, 0, 0, 220))
        shadow = shadow.filter(ImageFilter.GaussianBlur(34))
        canvas = Image.alpha_composite(canvas.convert("RGBA"), shadow)

        # Accent rim behind the app window.
        rim = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        ImageDraw.Draw(rim).rounded_rectangle((x - 10, y - 10, x + sw + 10, y + sh + 10), radius=26, fill=(147, 187, 250, 35))
        rim = rim.filter(ImageFilter.GaussianBlur(12))
        canvas = Image.alpha_composite(canvas, rim)
        canvas.paste(shot, (x, y), mask)
        d = ImageDraw.Draw(canvas, "RGBA")
        rounded(d, (x, y, x + sw, y + sh), 16, outline=(200, 220, 255, 90), width=2)

    canvas.convert("RGB").save(out_dir / "assets" / "og-image.png", optimize=True)


def convert_screenshots(snapshot_dir: Path, out_dir: Path) -> None:
    assets = out_dir / "assets"
    assets.mkdir(parents=True, exist_ok=True)
    mapping = {
        "01-overview.png": "app-overview.webp",
        "02-preflight.png": "app-preflight.webp",
        "03-publish.png": "app-publish.webp",
        "09b-dialog-policy-picker.png": "app-file-picker.webp",
    }
    for source, target in mapping.items():
        src = snapshot_dir / source
        if not src.exists():
            raise FileNotFoundError(src)
        with Image.open(src) as image:
            rgb = image.convert("RGB")
            rgb.save(assets / target, "WEBP", quality=88, method=6)


def main() -> None:
    if len(sys.argv) != 3:
        raise SystemExit("usage: generate_assets.py <snapshot-dir> <website-dir>")
    snapshot_dir = Path(sys.argv[1])
    out_dir = Path(sys.argv[2])
    out_dir.mkdir(parents=True, exist_ok=True)
    make_icon_assets(out_dir)
    convert_screenshots(snapshot_dir, out_dir)
    make_og(out_dir, snapshot_dir)
    print("site assets generated:", out_dir / "assets")


if __name__ == "__main__":
    main()
