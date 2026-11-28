#!/usr/bin/env python3
"""Palette-quantizes rendered mockups (256 colours, no dither): flat UI loses nothing visible
and the PNGs shrink about 4x. Called by render.mjs; needs Pillow."""
import sys

from PIL import Image

for path in sys.argv[1:]:
    Image.open(path).convert("RGB").quantize(colors=256, method=Image.Quantize.MEDIANCUT,
                                             dither=Image.Dither.NONE).save(path, optimize=True)
