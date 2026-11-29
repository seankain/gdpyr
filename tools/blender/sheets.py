"""Puts the generators' preview renders together for docs/baselines (docs/VIEWMODELS.md §8).

    python3 tools/blender/rifle.py --renders build/renders
    python3 tools/blender/pump.py --renders build/renders
    python3 tools/blender/sheets.py build/renders        # needs Pillow; writes docs/baselines/*-model-*.png
"""

import glob
import os
import sys

from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.normpath(os.path.join(HERE, "..", "..", "docs", "baselines"))


def save(image, out, width=None):
    """Smaller files: at most `width` across, and in 128 colours (the renders are flat-shaded)."""
    if width and image.width > width:
        image = image.resize((width, round(image.height * width / image.width)), Image.LANCZOS)
    image.quantize(colors=128, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).save(out, optimize=True)
    print("wrote", os.path.relpath(out))


def sheet(files, columns, out, labels=None, scale=1.0):
    images = [Image.open(f).convert("RGB") for f in files]
    if scale != 1.0:
        images = [im.resize((int(im.width * scale), int(im.height * scale)), Image.LANCZOS) for im in images]
    w, h = images[0].size
    rows = (len(images) + columns - 1) // columns
    out_img = Image.new("RGB", (w * columns, h * rows), (24, 26, 28))
    draw = ImageDraw.Draw(out_img)
    for i, im in enumerate(images):
        x, y = (i % columns) * w, (i // columns) * h
        out_img.paste(im, (x, y))
        if labels:
            draw.rectangle([x, y, x + 8 + 7 * len(labels[i]), y + 18], fill=(24, 26, 28))
            draw.text((x + 4, y + 3), labels[i], fill=(230, 230, 230))
    save(out_img, out)


def main():
    src = sys.argv[1]
    for name in ("rifle-parts", "rifle-builds", "pump-parts", "pump-builds"):
        path = os.path.join(src, name + ".png")
        if os.path.exists(path):
            kind, what = name.split("-")
            save(Image.open(path).convert("RGB"), os.path.join(OUT, f"{kind}-model-{what}.png"), width=1100)
    for kind in ("rifle", "pump"):
        files = sorted(glob.glob(os.path.join(src, f"{kind}-eye-*.png")))
        if files:
            labels = [os.path.basename(f)[len(kind) + 5:-4].replace("_loop", "") for f in files]
            sheet(files, 2, os.path.join(OUT, f"{kind}-model-eye.png"), labels)


if __name__ == "__main__":
    main()
