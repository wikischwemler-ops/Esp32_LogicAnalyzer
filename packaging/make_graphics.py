"""Erzeugt Programmsymbol und Installer-Grafiken fÃ¼r Esp32 LogicAnalyzer.

Aufruf (im Repo-Ordner):  uv run --with pillow python packaging/make_graphics.py
Ergebnis: pc/src/Esp32LogicAnalyzer/Assets/app.ico + .png, packaging/wizard-*.bmp
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "pc" / "src" / "Esp32LogicAnalyzer" / "Assets"
PACKAGING = ROOT / "packaging"

BG_TOP = (30, 34, 42)
BG_BOTTOM = (14, 16, 20)
GREEN = (94, 211, 138)
BLUE = (90, 180, 240)
ORANGE = (240, 154, 74)
BOX = (62, 124, 177)
TEXT = (230, 237, 243)
MUTED = (139, 152, 165)


def gradient(size, top, bottom):
    w, h = size
    img = Image.new("RGB", size, top)
    d = ImageDraw.Draw(img)
    for y in range(h):
        t = y / max(1, h - 1)
        d.line([(0, y), (w, y)], fill=tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)))
    return img


def square_wave(x0, x1, y_hi, y_lo, edges, start_high=False):
    """Punkte einer Rechteckkurve mit Flanken an den angegebenen x-Positionen."""
    lev = start_high
    pts = [(x0, y_hi if lev else y_lo)]
    for x in edges:
        pts.append((x, y_hi if lev else y_lo))
        lev = not lev
        pts.append((x, y_hi if lev else y_lo))
    pts.append((x1, y_hi if lev else y_lo))
    return pts


def icon(size):
    """Symbol in hoher AuflÃ¶sung zeichnen und herunterrechnen."""
    s = 1024
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    bg = gradient((s, s), BG_TOP, BG_BOTTOM).convert("RGBA")
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([24, 24, s - 24, s - 24], radius=210, fill=255)
    img.paste(bg, (0, 0), mask)
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([24, 24, s - 24, s - 24], radius=210, outline=(54, 60, 72), width=14)

    waves = [
        (GREEN, 180, 300, [250, 370, 450, 610, 690, 800], False),
        (BLUE, 400, 520, [220, 300, 380, 460, 540, 620, 700, 780], True),
        (ORANGE, 620, 740, [330, 520, 600, 760], False),
    ]
    glow = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    g = ImageDraw.Draw(glow)
    for col, hi, lo, edges, start in waves:
        g.line(square_wave(130, 894, hi, lo, edges, start), fill=col + (255,), width=60, joint="curve")
    glow = glow.filter(ImageFilter.GaussianBlur(26))
    img.alpha_composite(glow)
    d = ImageDraw.Draw(img)
    for col, hi, lo, edges, start in waves:
        d.line(square_wave(130, 894, hi, lo, edges, start), fill=col, width=34, joint="curve")

    # Dekoderzeile: zwei KÃ¤stchen
    for x0, x1 in ((150, 480), (530, 874)):
        d.rounded_rectangle([x0, 810, x1, 880], radius=30, fill=BOX)
    return img.resize((size, size), Image.LANCZOS)


def font(size, bold=True):
    for name in ("segoeuib.ttf" if bold else "segoeui.ttf", "arialbd.ttf" if bold else "arial.ttf"):
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            continue
    return ImageFont.load_default()


def wizard_large(scale):
    w, h = 164 * scale, 314 * scale
    img = gradient((w, h), BG_TOP, BG_BOTTOM)
    d = ImageDraw.Draw(img)
    # feine Signalspuren im Hintergrund
    for k, col in enumerate(((34, 70, 52), (34, 58, 76), (76, 56, 36))):
        y = int(h * (0.85 + k * 0.05))
        edges = [int(w * f) for f in (0.12, 0.25, 0.33, 0.52, 0.6, 0.78, 0.86)[k % 2::1 + k % 2]]
        d.line(square_wave(0, w, y - 5 * scale, y + 5 * scale, edges), fill=col, width=max(1, scale))
    ic = icon(110 * scale)
    img.paste(ic, ((w - ic.width) // 2, 40 * scale), ic)
    f = font(18 * scale)
    for i, line in enumerate(("Esp32", "LogicAnalyzer")):
        tw = d.textlength(line, font=f)
        d.text(((w - tw) / 2, (162 + i * 22) * scale), line, font=f, fill=TEXT)
    f2 = font(11 * scale, bold=False)
    for i, line in enumerate(("Signale aufnehmen", "und dekodieren")):
        tw = d.textlength(line, font=f2)
        d.text(((w - tw) / 2, (216 + i * 16) * scale), line, font=f2, fill=MUTED)
    return img


def wizard_small(scale):
    size = 55 * scale
    img = Image.new("RGB", (size, size), (255, 255, 255))
    ic = icon(size - 4 * scale)
    img.paste(ic, (2 * scale, 2 * scale), ic)
    return img


def main():
    ASSETS.mkdir(parents=True, exist_ok=True)
    PACKAGING.mkdir(parents=True, exist_ok=True)
    big = icon(256)
    big.save(ASSETS / "app.png")
    big.save(ASSETS / "app.ico", sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])
    for scale, tag in ((1, "100"), (2, "200")):
        wizard_large(scale).save(PACKAGING / f"wizard-large-{tag}.bmp")
        wizard_small(scale).save(PACKAGING / f"wizard-small-{tag}.bmp")
    print("Grafiken erzeugt.")


if __name__ == "__main__":
    main()
