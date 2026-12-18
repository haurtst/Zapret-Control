"""Рисует иконку Zapret Control без внешних ассетов."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "ZapretControl.App" / "Assets"
OUT.mkdir(parents=True, exist_ok=True)
S = 1024


def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))


def gradient(size, stops):
    img = Image.new("RGB", (size, size))
    px = img.load()
    for y in range(size):
        for x in range(size):
            t = (x + y) / (2 * (size - 1))
            if t < stops[0][0]:
                c = stops[0][1]
            elif t > stops[-1][0]:
                c = stops[-1][1]
            else:
                for i in range(len(stops) - 1):
                    t0, c0 = stops[i]
                    t1, c1 = stops[i + 1]
                    if t0 <= t <= t1:
                        c = lerp(c0, c1, (t - t0) / (t1 - t0))
                        break
            px[x, y] = c
    return img


canvas = Image.new("RGBA", (S, S), (0, 0, 0, 0))
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle((110, 86, 914, 938), radius=228, fill=255)
grad = gradient(S, [(0.0, (88, 235, 181)), (0.45, (72, 215, 205)), (1.0, (105, 125, 255))])
canvas.paste(grad, (0, 0), mask)

# Мягкий блик сверху.
gloss = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(gloss).ellipse((150, 45, 840, 520), fill=(255, 255, 255, 52))
gloss = gloss.filter(ImageFilter.GaussianBlur(50))
canvas.alpha_composite(Image.composite(gloss, Image.new("RGBA", (S, S), (0, 0, 0, 0)), mask))

# Молния: тёмный контур и светлая заливка.
bolt = [(602, 208), (322, 560), (500, 560), (416, 824), (716, 444), (540, 444), (654, 208)]
shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(shadow).polygon([(x + 10, y + 24) for x, y in bolt], fill=(6, 18, 38, 110))
shadow = shadow.filter(ImageFilter.GaussianBlur(22))
canvas.alpha_composite(shadow)
ImageDraw.Draw(canvas).polygon(bolt, fill=(9, 20, 41, 255))
ImageDraw.Draw(canvas).line(bolt + [bolt[0]], fill=(9, 20, 41, 255), width=26, joint="curve")

small = canvas.resize((256, 256), Image.Resampling.LANCZOS)
small.save(OUT / "app-256.png")
canvas.save(OUT / "app.ico", format="ICO", sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)])
print("Icon saved:", OUT / "app.ico")
