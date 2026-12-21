#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""Writes AgOpenWeb where AgOpenGPS was on the side pictures of the vehicles (fork only).

    python3 Tools/agopenweb-decals.py [out_dir]

The vehicles drawn in the setup pages and the steer wizard came from AgOpenGPS with "AgOpenGPS" in white on a black
decal on the bonnet (Renato, 21 Dec 2026: "o trator tem o texto AgOpenGPS"). For each picture below, its decal (the
largest black piece in the box given, in the picture's own pixels) is drawn again as a black band at its slant, over the
old letters too, and AgOpenWeb is written on it in white, 70 % of the band's height. The model's name under it (T502,
H502) is left. Run once on the pictures from AgOpenGPS: run again it writes AgOpenWeb over AgOpenWeb.
out_dir defaults to the web client's icons folder; the pictures are read from there.
"""
import math
import os
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage

FONT = "/usr/share/fonts/truetype/freefont/FreeSansBold.ttf"
WORD = "AgOpenWeb"

# picture: the box round its decal's word (x0, y0, x1, y1), found by eye and by the white-on-black search
DECALS = {
    "AntennaTractorTop.png": (210, 106, 290, 132),
    "AntennaHarvesterTop.png": (88, 80, 172, 99),
    "ToolHitch3ptFront.png": (328, 148, 440, 186),
    "ToolHitch3ptRear.png": (546, 153, 658, 190),
    "VehicleHitch3ptFront.png": (328, 148, 440, 186),
    "VehicleHitch3ptRear.png": (546, 153, 658, 190),
}


def redo(img, box, k=8):
    """The decal in the box drawn again as a black band, AgOpenWeb in white on it."""
    a = np.array(img).astype(float)
    x0, y0, x1, y1 = box
    region = a[y0:y1, x0:x1]
    lum = region[..., :3].mean(axis=2)
    opaque = region[..., 3] > 200
    black = (lum < 70) & opaque
    lab, n = ndimage.label(black)
    if n == 0:
        raise SystemExit(f"no decal in {box}")
    sizes = ndimage.sum(black, lab, range(1, n + 1))
    decal = lab == (1 + int(np.argmax(sizes)))          # the largest black piece: the decal
    near = ndimage.binary_dilation(decal, iterations=4)
    letters = (lum > 200) & opaque & near                  # the old white letters, those over its edge too
    letters = ndimage.binary_dilation(letters, iterations=1) & near
    # the decal's slant: the main axis of its black
    ys, xs = np.nonzero(decal)
    cx, cy = xs.mean(), ys.mean()
    vals, vecs = np.linalg.eigh(np.cov(np.vstack([xs - cx, ys - cy])))
    vx, vy = vecs[:, np.argmax(vals)]
    if vx < 0:
        vx, vy = -vx, -vy
    ang = math.atan2(vy, vx)
    ca, sa = math.cos(ang), math.sin(ang)
    ys2, xs2 = np.nonzero(decal | letters)
    u = (xs2 - cx) * ca + (ys2 - cy) * sa
    v = -(xs2 - cx) * sa + (ys2 - cy) * ca
    u0, u1, v0, v1 = u.min() - 0.7, u.max() + 0.7, v.min() - 0.9, v.max() + 0.9
    corners = [(cx + uu * ca - vv * sa, cy + uu * sa + vv * ca) for uu, vv in ((u0, v0), (u1, v0), (u1, v1), (u0, v1))]
    decal_colour = tuple(int(c) for c in np.median(region[decal][:, :3], axis=0))
    ink_colour = tuple(int(c) for c in region[letters & (lum > 235)][:, :3].max(axis=0)) if (letters & (lum > 235)).any() else (255, 255, 255)
    h, w = lum.shape
    band = Image.new("L", (w * k, h * k), 0)
    ImageDraw.Draw(band).polygon([(x * k, y * k) for x, y in corners], fill=255)
    band = np.array(band.resize((w, h), Image.LANCZOS)).astype(float) / 255
    # the word, kept in the band: as tall as 70 % of it, no wider than 92 %, its own shape
    font = ImageFont.truetype(FONT, 200)
    probe = Image.new("L", (2200, 400), 0)
    ImageDraw.Draw(probe).text((20, 20), WORD, font=font, fill=255)
    ink = probe.crop(probe.getbbox())
    bw, bh = (u1 - u0), (v1 - v0)
    scale = min(bh * 0.70 / ink.height, bw * 0.92 / ink.width)
    word = Image.new("L", (w * k, h * k), 0)
    wi = ink.resize((max(1, round(ink.width * scale * k)), max(1, round(ink.height * scale * k))), Image.LANCZOS)
    wi = wi.rotate(-math.degrees(ang), resample=Image.BICUBIC, expand=True)
    mu, mv = (u0 + u1) / 2, (v0 + v1) / 2
    ccx, ccy = cx + mu * ca - mv * sa, cy + mu * sa + mv * ca
    word.paste(wi, (round(ccx * k - wi.width / 2), round(ccy * k - wi.height / 2)))
    word = np.array(word.resize((w, h), Image.LANCZOS)).astype(float) / 255
    for c in range(3):
        region[..., c] = region[..., c] * (1 - band) + decal_colour[c] * band
        region[..., c] = region[..., c] * (1 - word) + ink_colour[c] * word
    a[y0:y1, x0:x1] = region
    return Image.fromarray(np.clip(a, 0, 255).astype(np.uint8), "RGBA"), math.degrees(ang), (bw, bh)


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    icons = os.path.join(here, "..", "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "icons")
    out = sys.argv[1] if len(sys.argv) > 1 else icons
    os.makedirs(out, exist_ok=True)
    for name, box in DECALS.items():
        img = Image.open(os.path.join(icons, name)).convert("RGBA")
        new, ang, size = redo(img, box)
        new.save(os.path.join(out, name), optimize=True)
        print(f"{name}: slant {ang:.1f} deg, word {size[0]:.0f} x {size[1]:.0f} px")


if __name__ == "__main__":
    main()
