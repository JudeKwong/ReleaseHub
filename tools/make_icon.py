"""Generate the ReleaseDeck app icon from simple, licensed-by-this-project geometry."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "src" / "ReleaseDeck.App" / "Assets" / "ReleaseDeck.ico"
SCALE = 4
S = 256 * SCALE


def px(v: float) -> int:
    return int(round(v * SCALE))


img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

# Soft outer shadow.
shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
sd = ImageDraw.Draw(shadow)
sd.rounded_rectangle((px(20), px(24), px(236), px(240)), radius=px(54), fill=(0, 0, 0, 120))
shadow = shadow.filter(ImageFilter.GaussianBlur(px(12)))
img.alpha_composite(shadow)

# Opaque dark tile, kept sober rather than gradient-heavy.
tile = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(tile)
d.rounded_rectangle((px(20), px(18), px(236), px(234)), radius=px(52), fill=(19, 22, 28, 255))
d.rounded_rectangle(
    (px(22), px(20), px(234), px(232)),
    radius=px(50),
    outline=(255, 255, 255, 44),
    width=px(2),
)
img.alpha_composite(tile)

# Three "release cards" stacked with a slight offset.
for index, (y, color, alpha) in enumerate(
    [
        (78, (121, 160, 226), 255),
        (116, (151, 191, 241), 255),
        (154, (206, 226, 249), 255),
    ]
):
    x0 = 64 + index * 8
    x1 = 192 - index * 8
    layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ld = ImageDraw.Draw(layer)
    ld.rounded_rectangle(
        (px(x0), px(y), px(x1), px(y + 26)),
        radius=px(13),
        fill=(*color, alpha),
    )
    img.alpha_composite(layer)

# Small release "signal" dot, the only bright accent.
d = ImageDraw.Draw(img)
d.ellipse((px(170), px(166), px(204), px(200)), fill=(122, 222, 199, 255))
d.ellipse((px(178), px(174), px(196), px(192)), fill=(18, 26, 30, 255))
d.ellipse((px(182), px(178), px(188), px(184)), fill=(183, 247, 231, 255))

# Downsample with Lanczos for clean small sizes.
img = img.resize((256, 256), Image.Resampling.LANCZOS)
OUT.parent.mkdir(parents=True, exist_ok=True)
img.save(OUT, format="ICO", sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])
print(OUT)
