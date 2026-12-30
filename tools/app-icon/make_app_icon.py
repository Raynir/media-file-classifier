"""Draws the app icon and its tray variants (E05-S07, MFC-609): run it from the repository root after a change.

Needs Python with Pillow. The icon is provisional until the icon set is designed (MFC-694).
"""

from pathlib import Path

from PIL import Image, ImageDraw

SCALE = 16
BLUE = (37, 99, 200, 255)
WHITE = (255, 255, 255, 255)
GREEN = (15, 118, 56, 255)
SLATE = (55, 65, 81, 255)
RED = (190, 30, 30, 255)
OUTPUT = Path("src/MediaFileClassifier.Desktop/Assets")


def draw(size: int, badge: str | None) -> Image.Image:
    """Draws one size, 16 times too large, and scales it down."""
    image = Image.new("RGBA", (size * SCALE, size * SCALE))
    pen = ImageDraw.Draw(image)
    unit = size * SCALE / 32

    def box(*values: float) -> list[float]:
        return [value * unit for value in values]

    # A picture: the sun and two hills on a rounded square. The thin light edge shows it on a dark taskbar.
    pen.rounded_rectangle(box(0.5, 0.5, 31.5, 31.5), radius=7 * unit, fill=(255, 255, 255, 190))
    pen.rounded_rectangle(box(1.5, 1.5, 30.5, 30.5), radius=6 * unit, fill=BLUE)
    pen.ellipse(box(7, 6, 13, 12), fill=WHITE)
    pen.polygon(box(5, 25, 12, 15, 16, 20, 21, 11, 27, 20, 27, 25), fill=WHITE)

    if badge == "working":
        pen.ellipse(box(15, 15, 32, 32), fill=WHITE)
        pen.ellipse(box(17, 17, 30, 30), fill=GREEN)
    elif badge == "paused":
        pen.rounded_rectangle(box(14, 14, 32, 32), radius=2 * unit, fill=WHITE)
        pen.rectangle(box(16.5, 16.5, 21.5, 30), fill=SLATE)
        pen.rectangle(box(24.5, 16.5, 29.5, 30), fill=SLATE)
    elif badge == "attention":
        pen.polygon(box(22, 10, 32, 32, 12, 32), fill=WHITE)
        pen.polygon(box(22, 13.5, 30, 31, 14, 31), fill=RED)
        pen.rectangle(box(21, 19, 23, 25.5), fill=WHITE)
        pen.rectangle(box(21, 27, 23, 29), fill=WHITE)

    return image.resize((size, size), Image.Resampling.LANCZOS)


def save(name: str, sizes: list[int], badge: str | None = None) -> None:
    """Saves one .ico file with every size drawn on its own."""
    images = [draw(size, badge) for size in sizes]
    images[-1].save(OUTPUT / name, sizes=[(size, size) for size in sizes], append_images=images[:-1])


OUTPUT.mkdir(parents=True, exist_ok=True)
save("app.ico", [16, 20, 24, 32, 40, 48, 64, 128, 256])
TRAY = [16, 20, 24, 32, 40, 48]
save("tray.ico", TRAY)
for state in ("working", "paused", "attention"):
    save(f"tray-{state}.ico", TRAY, state)
