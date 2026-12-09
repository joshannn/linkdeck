"""Generate LinkDeck application icons from the supplied logo artwork.

Run from the repository root with Pillow installed:
    python tools/branding/generate_brand_assets.py
"""

from pathlib import Path

from PIL import Image, ImageChops, ImageDraw


ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / "assets/branding/linkdeck-logo-source.jpg"
BRANDING = ROOT / "assets/branding"
ANDROID_RES = ROOT / "apps/android/LinkDeck.Android/app/src/main/res"
WINDOWS_RES = ROOT / "apps/windows/LinkDeck.PC/LinkDeck.App/Resources"
BACKGROUND = (12, 18, 32, 255)


def contain(image: Image.Image, size: tuple[int, int]) -> Image.Image:
    result = image.copy()
    result.thumbnail(size, Image.Resampling.LANCZOS)
    return result


def centered(canvas_size: int, mark: Image.Image, max_size: int) -> Image.Image:
    mark = contain(mark, (max_size, max_size))
    canvas = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    canvas.alpha_composite(
        mark,
        ((canvas_size - mark.width) // 2, (canvas_size - mark.height) // 2),
    )
    return canvas


def make_mark(source: Image.Image) -> Image.Image:
    # The supplied artwork is a square poster. This box isolates the colored
    # LinkDeck symbol and excludes its wordmark, which cannot remain legible at
    # launcher/tray sizes.
    crop = source.crop((624, 558, 1425, 1239)).convert("RGB")
    background = Image.new("RGB", crop.size, BACKGROUND[:3])
    difference = ImageChops.difference(crop, background).convert("L")
    alpha = difference.point(lambda value: 0 if value <= 10 else min(255, (value - 10) * 4))
    crop.putalpha(alpha)
    bounds = crop.getbbox()
    if bounds is None:
        raise RuntimeError("Logo mark extraction produced an empty image.")
    return crop.crop(bounds)


def make_square_icon(mark: Image.Image, size: int, status: tuple[int, int, int] | None = None) -> Image.Image:
    canvas = Image.new("RGBA", (size, size), BACKGROUND)
    logo = contain(mark, (int(size * 0.80), int(size * 0.80)))
    canvas.alpha_composite(logo, ((size - logo.width) // 2, (size - logo.height) // 2 - int(size * 0.035)))
    if status is not None:
        draw = ImageDraw.Draw(canvas)
        radius = max(2, int(size * 0.045))
        center = (size // 2, int(size * 0.90))
        draw.ellipse(
            (center[0] - radius, center[1] - radius, center[0] + radius, center[1] + radius),
            fill=(*status, 255),
            outline=(245, 247, 252, 255),
            width=max(1, int(size * 0.012)),
        )
    return canvas


def main() -> None:
    source = Image.open(SOURCE).convert("RGB")
    mark = make_mark(source)

    # Keep a compact, dark-background wordmark crop for documentation and
    # branding uses, alongside the transparent symbol used by app icons.
    BRANDING.mkdir(parents=True, exist_ok=True)
    source.crop((480, 500, 1570, 1530)).save(BRANDING / "linkdeck-logo.png", optimize=True)
    centered(1024, mark, 820).save(BRANDING / "linkdeck-mark.png", optimize=True)

    # Android adaptive icon foreground respects the system's 66% safe area.
    drawable = ANDROID_RES / "drawable-nodpi"
    drawable.mkdir(parents=True, exist_ok=True)
    centered(432, mark, 278).save(drawable / "linkdeck_launcher_foreground.png", optimize=True)
    centered(512, mark, 410).save(drawable / "linkdeck_mark.png", optimize=True)

    background_icons = ANDROID_RES / "mipmap-anydpi-v26"
    background_icons.mkdir(parents=True, exist_ok=True)
    adaptive_xml = '''<?xml version="1.0" encoding="utf-8"?>
<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android">
    <background android:drawable="@color/linkdeck_icon_background" />
    <foreground android:drawable="@drawable/linkdeck_launcher_foreground" />
</adaptive-icon>
'''
    (background_icons / "ic_launcher.xml").write_text(adaptive_xml, encoding="utf-8")
    (background_icons / "ic_launcher_round.xml").write_text(adaptive_xml, encoding="utf-8")

    for density, pixels in {
        "mdpi": 48,
        "hdpi": 72,
        "xhdpi": 96,
        "xxhdpi": 144,
        "xxxhdpi": 192,
    }.items():
        folder = ANDROID_RES / f"mipmap-{density}"
        folder.mkdir(parents=True, exist_ok=True)
        for name in ("ic_launcher.png", "ic_launcher_round.png"):
            make_square_icon(mark, pixels).save(folder / name, optimize=True)

    # Windows executable, tray and installer icons use the same mark. A small
    # bottom status dot preserves the tray's connected/disconnected/pairing cue.
    WINDOWS_RES.mkdir(parents=True, exist_ok=True)
    base_sizes = [(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)]
    make_square_icon(mark, 256).save(WINDOWS_RES / "linkdeck.ico", format="ICO", sizes=base_sizes)
    states = {
        "tray_connected.ico": (46, 207, 120),
        "tray_disconnected.ico": (236, 89, 100),
        "tray_pairing.ico": (255, 193, 71),
    }
    for filename, status in states.items():
        icon = make_square_icon(mark, 256, status)
        icon.save(WINDOWS_RES / filename, format="ICO", sizes=base_sizes)


if __name__ == "__main__":
    main()
