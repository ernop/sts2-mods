#!/usr/bin/env python3
"""Generate crisp, cohesive Verdigris Teal & Riveted Brass PNG artwork for The Bellbound."""

from __future__ import annotations

import hashlib
import math
import os
import random
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

ASSETS_DIR = Path(__file__).resolve().parent.parent / "Assets"

# Core Palette: Verdigris Teal, Abyssal Navy, Oxidized Brass, Bioluminescent Cyan, Brine Lime-Teal
ABYSS_DARK = (7, 21, 29)
ABYSS_MID = (13, 43, 55)
TEAL_DEEP = (16, 86, 86)
VERDIGRIS = (30, 168, 150)
VERDIGRIS_BRIGHT = (76, 224, 202)
CYAN_GLOW = (128, 248, 255)
BRASS_DARK = (92, 65, 30)
BRASS_MID = (168, 125, 58)
BRASS_LIGHT = (230, 189, 112)
COPPER = (186, 98, 56)
BRINE_DARK = (24, 74, 48)
BRINE_GLOW = (118, 232, 134)
CRIMSON_ACCENT = (212, 76, 68)
SALVAGE_AMBER = (240, 168, 64)
PEARL_WHITE = (232, 246, 244)
SLATE_IRON = (68, 86, 96)
SLATE_LIGHT = (140, 168, 180)


def lerp_color(c1, c2, t: float):
    t = max(0.0, min(1.0, t))
    return tuple(int(c1[i] + (c2[i] - c1[i]) * t) for i in range(3))


def radial_bg(w: int, h: int, c_center, c_edge, cy_ratio=0.45, cx_ratio=0.5) -> Image.Image:
    img = Image.new("RGBA", (w, h), (*c_edge, 255))
    px = img.load()
    cx, cy = w * cx_ratio, h * cy_ratio
    max_d = math.hypot(max(cx, w - cx), max(cy, h - cy))
    for y in range(h):
        for x in range(w):
            d = math.hypot(x - cx, y - cy) / max_d
            c = lerp_color(c_center, c_edge, min(1.0, d ** 0.85))
            px[x, y] = (*c, 255)
    return img


def draw_glow_circle(base: Image.Image, cx: float, cy: float, r: float, color, alpha=160):
    overlay = Image.new("RGBA", base.size, (0, 0, 0, 0))
    d = ImageDraw.Draw(overlay)
    for step in range(5, 0, -1):
        rr = r * (step / 2.2)
        a = int(alpha * (1.0 - step / 6.2) * 0.65)
        d.ellipse((cx - rr, cy - rr, cx + rr, cy + rr), fill=(*color[:3], a))
    overlay = overlay.filter(ImageFilter.GaussianBlur(radius=max(1.5, r * 0.25)))
    base.alpha_composite(overlay)


def draw_bubbles(d: ImageDraw.ImageDraw, rng: random.Random, w: int, h: int, count: int, color=CYAN_GLOW):
    for _ in range(count):
        x = rng.uniform(w * 0.08, w * 0.92)
        y = rng.uniform(h * 0.1, h * 0.9)
        r = rng.uniform(2.0, max(3.5, min(w, h) * 0.045))
        d.ellipse((x - r, y - r, x + r, y + r), outline=(*color[:3], 150), width=1)
        d.ellipse((x - r * 0.45, y - r * 0.45, x, y), fill=(*PEARL_WHITE, 140))


def draw_chain(d: ImageDraw.ImageDraw, x0: float, y0: float, x1: float, y1: float, links: int, col=BRASS_MID):
    for i in range(links):
        t = (i + 0.5) / links
        lx = x0 + (x1 - x0) * t
        ly = y0 + (y1 - y0) * t
        rw = 5 if i % 2 == 0 else 3
        rh = 8 if i % 2 == 0 else 6
        d.ellipse((lx - rw, ly - rh, lx + rw, ly + rh), outline=(*col, 230), width=2)


def draw_diving_helmet(d: ImageDraw.ImageDraw, cx: float, cy: float, r: float, glow=CYAN_GLOW, brass=BRASS_MID):
    # Neck collar
    d.rounded_rectangle((cx - r * 0.85, cy + r * 0.55, cx + r * 0.85, cy + r * 0.98), radius=6, fill=(*COPPER, 255), outline=(*BRASS_DARK, 255), width=2)
    # Main brass dome
    d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=(*brass, 255), outline=(*BRASS_DARK, 255), width=3)
    # Specular dome highlight
    d.arc((cx - r * 0.82, cy - r * 0.82, cx + r * 0.82, cy + r * 0.82), 200, 310, fill=(*BRASS_LIGHT, 200), width=3)
    # Top valve cap
    d.rectangle((cx - r * 0.22, cy - r * 1.15, cx + r * 0.22, cy - r * 0.88), fill=(*BRASS_LIGHT, 255), outline=(*BRASS_DARK, 255), width=2)
    # Side ear ports
    d.ellipse((cx - r * 1.12, cy - r * 0.22, cx - r * 0.72, cy + r * 0.22), fill=(*BRASS_DARK, 255), outline=(*BRASS_LIGHT, 255), width=2)
    d.ellipse((cx + r * 0.72, cy - r * 0.22, cx + r * 1.12, cy + r * 0.22), fill=(*BRASS_DARK, 255), outline=(*BRASS_LIGHT, 255), width=2)
    # Front porthole bezel
    pr = r * 0.54
    d.ellipse((cx - pr - 4, cy - pr - 4, cx + pr + 4, cy + pr + 4), fill=(*BRASS_DARK, 255), outline=(*BRASS_LIGHT, 255), width=2)
    d.ellipse((cx - pr, cy - pr, cx + pr, cy + pr), fill=(*ABYSS_DARK, 255))
    d.ellipse((cx - pr * 0.82, cy - pr * 0.82, cx + pr * 0.82, cy + pr * 0.82), fill=(*glow, 220))
    # Crossbars over viewport
    d.line((cx - pr, cy, cx + pr, cy), fill=(*BRASS_DARK, 255), width=3)
    d.line((cx, cy - pr, cx, cy + pr), fill=(*BRASS_DARK, 255), width=3)
    # Glint
    d.ellipse((cx - pr * 0.48, cy - pr * 0.48, cx - pr * 0.14, cy - pr * 0.14), fill=(*PEARL_WHITE, 230))
    # Collar bolts
    for bx in (-0.58, -0.2, 0.2, 0.58):
        px = cx + r * bx
        py = cy + r * 0.78
        d.ellipse((px - 2.5, py - 2.5, px + 2.5, py + 2.5), fill=(*BRASS_LIGHT, 255))


def draw_bell(d: ImageDraw.ImageDraw, cx: float, cy: float, size: float, body_col=BRASS_MID, glow=CYAN_GLOW):
    s = size
    # Suspension ring
    d.ellipse((cx - s * 0.18, cy - s * 0.95, cx + s * 0.18, cy - s * 0.58), outline=(*BRASS_LIGHT, 255), width=3)
    # Bell silhouette polygon
    pts = [
        (cx - s * 0.48, cy - s * 0.55),
        (cx + s * 0.48, cy - s * 0.55),
        (cx + s * 0.65, cy + s * 0.25),
        (cx + s * 0.82, cy + s * 0.65),
        (cx - s * 0.82, cy + s * 0.65),
        (cx - s * 0.65, cy + s * 0.25),
    ]
    d.polygon(pts, fill=(*body_col, 255), outline=(*BRASS_DARK, 255))
    # Dome top
    d.chord((cx - s * 0.48, cy - s * 0.8, cx + s * 0.48, cy - s * 0.3), 180, 360, fill=(*BRASS_LIGHT, 255), outline=(*BRASS_DARK, 255), width=2)
    # Rim & clapper
    d.rounded_rectangle((cx - s * 0.88, cy + s * 0.58, cx + s * 0.88, cy + s * 0.74), radius=4, fill=(*BRASS_LIGHT, 255), outline=(*BRASS_DARK, 255), width=2)
    d.ellipse((cx - s * 0.16, cy + s * 0.68, cx + s * 0.16, cy + s * 0.98), fill=(*glow, 240), outline=(*BRASS_DARK, 255), width=2)
    # Glowing porthole inside bell
    d.ellipse((cx - s * 0.25, cy - s * 0.25, cx + s * 0.25, cy + s * 0.25), fill=(*glow, 235), outline=(*BRASS_DARK, 255), width=3)


def draw_harpoon(d: ImageDraw.ImageDraw, x0: float, y0: float, x1: float, y1: float, shaft=BRASS_LIGHT, tip=CYAN_GLOW):
    d.line((x0, y0, x1, y1), fill=(*shaft, 255), width=5)
    ang = math.atan2(y1 - y0, x1 - x0)
    ca, sa = math.cos(ang), math.sin(ang)
    px, py = -sa, ca
    head_len = 22
    pts = [
        (x1 + ca * 8, y1 + sa * 8),
        (x1 - ca * head_len + px * 11, y1 - sa * head_len + py * 11),
        (x1 - ca * (head_len * 0.55), y1 - sa * (head_len * 0.55)),
        (x1 - ca * head_len - px * 11, y1 - sa * head_len - py * 11),
    ]
    d.polygon(pts, fill=(*tip, 255), outline=(*BRASS_DARK, 255))


def draw_anchor(d: ImageDraw.ImageDraw, cx: float, cy: float, s: float, col=SLATE_LIGHT):
    # Ring
    d.ellipse((cx - s * 0.16, cy - s * 0.88, cx + s * 0.16, cy - s * 0.56), outline=(*BRASS_LIGHT, 255), width=3)
    # Vertical shaft + crossbar
    d.line((cx, cy - s * 0.58, cx, cy + s * 0.65), fill=(*col, 255), width=6)
    d.line((cx - s * 0.36, cy - s * 0.36, cx + s * 0.36, cy - s * 0.36), fill=(*BRASS_MID, 255), width=5)
    # Fluke arc
    d.arc((cx - s * 0.72, cy - s * 0.1, cx + s * 0.72, cy + s * 0.76), 15, 165, fill=(*col, 255), width=6)
    # Arrow tips on flukes
    d.polygon([(cx - s * 0.78, cy + s * 0.25), (cx - s * 0.58, cy + s * 0.18), (cx - s * 0.65, cy + s * 0.42)], fill=(*BRASS_LIGHT, 255))
    d.polygon([(cx + s * 0.78, cy + s * 0.25), (cx + s * 0.58, cy + s * 0.18), (cx + s * 0.65, cy + s * 0.42)], fill=(*BRASS_LIGHT, 255))


def draw_shield_bulkhead(d: ImageDraw.ImageDraw, cx: float, cy: float, s: float, fill=TEAL_DEEP, trim=BRASS_LIGHT):
    pts = [
        (cx - s * 0.72, cy - s * 0.68),
        (cx + s * 0.72, cy - s * 0.68),
        (cx + s * 0.72, cy + s * 0.05),
        (cx, cy + s * 0.82),
        (cx - s * 0.72, cy + s * 0.05),
    ]
    d.polygon(pts, fill=(*fill, 255), outline=(*trim, 255))
    # Rivet cross
    d.line((cx, cy - s * 0.65, cx, cy + s * 0.76), fill=(*BRASS_MID, 220), width=3)
    d.line((cx - s * 0.68, cy - s * 0.15, cx + s * 0.68, cy - s * 0.15), fill=(*BRASS_MID, 220), width=3)
    d.ellipse((cx - s * 0.22, cy - s * 0.35, cx + s * 0.22, cy + s * 0.08), fill=(*CYAN_GLOW, 210), outline=(*trim, 255), width=2)


def draw_gauge(d: ImageDraw.ImageDraw, cx: float, cy: float, r: float, needle_deg=-40, glow=CYAN_GLOW):
    d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=(*BRASS_MID, 255), outline=(*BRASS_DARK, 255), width=3)
    d.ellipse((cx - r * 0.78, cy - r * 0.78, cx + r * 0.78, cy + r * 0.78), fill=(*ABYSS_DARK, 255), outline=(*BRASS_LIGHT, 200), width=2)
    for deg in range(-140, 145, 35):
        rad = math.radians(deg - 90)
        x0, y0 = cx + math.cos(rad) * r * 0.56, cy + math.sin(rad) * r * 0.56
        x1, y1 = cx + math.cos(rad) * r * 0.72, cy + math.sin(rad) * r * 0.72
        d.line((x0, y0, x1, y1), fill=(*glow, 220), width=2)
    nrad = math.radians(needle_deg - 90)
    d.line((cx, cy, cx + math.cos(nrad) * r * 0.62, cy + math.sin(nrad) * r * 0.62), fill=(*CRIMSON_ACCENT, 255), width=3)
    d.ellipse((cx - 4, cy - 4, cx + 4, cy + 4), fill=(*BRASS_LIGHT, 255))


def draw_droplets(d: ImageDraw.ImageDraw, rng: random.Random, cx: float, cy: float, count: int, col=BRINE_GLOW):
    for i in range(count):
        ang = rng.uniform(0, math.tau)
        dist = rng.uniform(6, 46)
        dx = cx + math.cos(ang) * dist
        dy = cy + math.sin(ang) * dist
        s = rng.uniform(7, 14)
        pts = [(dx, dy - s), (dx + s * 0.65, dy + s * 0.3), (dx, dy + s * 0.8), (dx - s * 0.65, dy + s * 0.3)]
        d.polygon(pts, fill=(*col, 235), outline=(*ABYSS_DARK, 220))


def draw_flask(d: ImageDraw.ImageDraw, cx: float, cy: float, s: float, liquid=BRINE_GLOW):
    # Neck
    d.rectangle((cx - s * 0.18, cy - s * 0.85, cx + s * 0.18, cy - s * 0.35), fill=(*SLATE_LIGHT, 180), outline=(*PEARL_WHITE, 230), width=2)
    d.rounded_rectangle((cx - s * 0.25, cy - s * 0.92, cx + s * 0.25, cy - s * 0.76), radius=3, fill=(*BRASS_MID, 255), outline=(*BRASS_DARK, 255), width=2)
    # Bulb
    d.ellipse((cx - s * 0.62, cy - s * 0.35, cx + s * 0.62, cy + s * 0.85), fill=(*ABYSS_MID, 210), outline=(*PEARL_WHITE, 230), width=3)
    # Liquid chord
    d.chord((cx - s * 0.54, cy - s * 0.27, cx + s * 0.54, cy + s * 0.77), 5, 175, fill=(*liquid, 235))
    d.ellipse((cx - s * 0.34, cy - s * 0.05, cx - s * 0.12, cy + s * 0.18), fill=(*PEARL_WHITE, 190))


def draw_tentacles(d: ImageDraw.ImageDraw, cx: float, cy: float, s: float, col=VERDIGRIS):
    for side in (-1, 1):
        pts = []
        for t in range(10):
            u = t / 9.0
            px = cx + side * (s * 0.15 + math.sin(u * math.pi * 1.4) * s * 0.65)
            py = cy + s * 0.75 - u * s * 1.45
            pts.append((px, py))
        d.line(pts, fill=(*col, 240), width=int(max(4, s * 0.18)))
        d.line(pts, fill=(*CYAN_GLOW, 170), width=2)


def draw_gear_winch(d: ImageDraw.ImageDraw, cx: float, cy: float, r: float, teeth=8, col=BRASS_MID):
    for i in range(teeth):
        ang = i * (math.tau / teeth)
        x0, y0 = cx + math.cos(ang) * (r * 0.78), cy + math.sin(ang) * (r * 0.78)
        x1, y1 = cx + math.cos(ang) * (r * 1.12), cy + math.sin(ang) * (r * 1.12)
        d.line((x0, y0, x1, y1), fill=(*BRASS_LIGHT, 255), width=6)
    d.ellipse((cx - r * 0.85, cy - r * 0.85, cx + r * 0.85, cy + r * 0.85), fill=(*col, 255), outline=(*BRASS_DARK, 255), width=3)
    d.ellipse((cx - r * 0.32, cy - r * 0.32, cx + r * 0.32, cy + r * 0.32), fill=(*ABYSS_DARK, 255), outline=(*CYAN_GLOW, 200), width=2)


def draw_hero():
    w, h = 384, 448
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    # Subtle feet/bell shadow
    shadow = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sd.ellipse((84, 392, 300, 434), fill=(4, 15, 22, 165))
    shadow = shadow.filter(ImageFilter.GaussianBlur(8))
    img.alpha_composite(shadow)

    draw_glow_circle(img, 192, 128, 72, CYAN_GLOW, alpha=140)
    draw_glow_circle(img, 200, 240, 95, VERDIGRIS, alpha=90)

    d = ImageDraw.Draw(img)

    # Umbilical hose & trailing brass tether
    d.arc((24, 90, 160, 390), 80, 260, fill=(*TEAL_DEEP, 255), width=12)
    d.arc((24, 90, 160, 390), 80, 260, fill=(*VERDIGRIS, 220), width=4)
    draw_chain(d, 286, 60, 294, 340, 12, BRASS_MID)

    # Heavy weighted boots
    d.rounded_rectangle((116, 366, 178, 412), radius=10, fill=(*BRASS_DARK, 255), outline=(*BRASS_LIGHT, 255), width=3)
    d.rounded_rectangle((206, 366, 268, 412), radius=10, fill=(*BRASS_DARK, 255), outline=(*BRASS_LIGHT, 255), width=3)
    d.rectangle((114, 398, 180, 414), fill=(*SLATE_IRON, 255))
    d.rectangle((204, 398, 270, 414), fill=(*SLATE_IRON, 255))

    # Torso & Diving Canvas Suit (Verdigris Canvas + Brass Chestplate)
    d.rounded_rectangle((112, 176, 272, 336), radius=34, fill=(*TEAL_DEEP, 255), outline=(*VERDIGRIS_BRIGHT, 255), width=3)
    # Legs
    d.rounded_rectangle((128, 300, 172, 382), radius=12, fill=(*TEAL_DEEP, 255), outline=(*VERDIGRIS, 255), width=3)
    d.rounded_rectangle((212, 300, 256, 382), radius=12, fill=(*TEAL_DEEP, 255), outline=(*VERDIGRIS, 255), width=3)

    # Lead Ballast Belt
    d.rounded_rectangle((108, 278, 276, 308), radius=6, fill=(*SLATE_IRON, 255), outline=(*BRASS_LIGHT, 255), width=3)
    for bx in (128, 164, 220, 256):
        d.rectangle((bx - 12, 281, bx + 12, 305), fill=(*BRASS_MID, 255), outline=(*BRASS_DARK, 255), width=2)
    d.rectangle((180, 276, 204, 310), fill=(*BRASS_LIGHT, 255), outline=(*BRASS_DARK, 255), width=2)

    # Shoulder pauldrons & copper breastplate
    d.ellipse((86, 172, 146, 232), fill=(*BRASS_MID, 255), outline=(*BRASS_DARK, 255), width=3)
    d.ellipse((238, 172, 298, 232), fill=(*BRASS_MID, 255), outline=(*BRASS_DARK, 255), width=3)
    d.rounded_rectangle((132, 182, 252, 274), radius=18, fill=(*COPPER, 255), outline=(*BRASS_LIGHT, 255), width=3)

    # Left & Right Armored Sleeves
    d.rounded_rectangle((84, 208, 126, 298), radius=14, fill=(*TEAL_DEEP, 255), outline=(*VERDIGRIS, 255), width=3)
    d.rounded_rectangle((258, 208, 300, 298), radius=14, fill=(*TEAL_DEEP, 255), outline=(*VERDIGRIS, 255), width=3)
    d.ellipse((82, 282, 128, 322), fill=(*BRASS_MID, 255), outline=(*BRASS_DARK, 255), width=3)
    d.ellipse((256, 282, 302, 322), fill=(*BRASS_MID, 255), outline=(*BRASS_DARK, 255), width=3)

    # Chest Bathymetric Pressure Gauge
    draw_gauge(d, 192, 226, 30, needle_deg=-32, glow=CYAN_GLOW)

    # Harpoon Spear held in right hand
    draw_harpoon(d, 272, 356, 336, 72, shaft=BRASS_LIGHT, tip=CYAN_GLOW)

    # Left Hand Sounding Bell Lantern
    draw_bell(d, 76, 344, 34, body_col=BRASS_MID, glow=CYAN_GLOW)

    # Diving Helmet
    draw_diving_helmet(d, 192, 128, 60, glow=CYAN_GLOW, brass=BRASS_MID)

    draw_bubbles(d, random.Random(42), w, h, 10, CYAN_GLOW)
    img.save(ASSETS_DIR / "hero_bellbound.png")


def draw_ui_icons():
    # 1. Char select icon 180x180
    img = radial_bg(180, 180, TEAL_DEEP, ABYSS_DARK)
    draw_glow_circle(img, 90, 90, 56, CYAN_GLOW, alpha=140)
    d = ImageDraw.Draw(img)
    d.ellipse((8, 8, 172, 172), outline=(*BRASS_LIGHT, 255), width=5)
    d.ellipse((14, 14, 166, 166), outline=(*VERDIGRIS_BRIGHT, 180), width=2)
    draw_diving_helmet(d, 90, 90, 52, glow=CYAN_GLOW, brass=BRASS_MID)
    draw_bubbles(d, random.Random(7), 180, 180, 7, CYAN_GLOW)
    img.save(ASSETS_DIR / "char_select_icon.png")

    # 2. Top bar icon 64x64
    tb = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    draw_glow_circle(tb, 32, 32, 22, CYAN_GLOW, alpha=130)
    dt = ImageDraw.Draw(tb)
    draw_diving_helmet(dt, 32, 32, 22, glow=CYAN_GLOW, brass=BRASS_MID)
    tb.save(ASSETS_DIR / "top_bar_icon.png")

    # 3. Map marker 64x64
    mm = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    dm = ImageDraw.Draw(mm)
    draw_bell(dm, 32, 34, 24, body_col=BRASS_MID, glow=CYAN_GLOW)
    mm.save(ASSETS_DIR / "map_marker.png")

    # 4. Char select background 1920x1080
    bg = radial_bg(1920, 1080, (16, 78, 86), (5, 16, 24), cy_ratio=0.35, cx_ratio=0.58)
    overlay = Image.new("RGBA", (1920, 1080), (0, 0, 0, 0))
    od = ImageDraw.Draw(overlay)
    # Volumetric sunbeams from surface
    for bx, bw in [(640, 220), (1050, 310), (1440, 190)]:
        od.polygon([(bx, 0), (bx + bw, 0), (bx + bw + 340, 1080), (bx - 160, 1080)], fill=(90, 235, 240, 26))
    overlay = overlay.filter(ImageFilter.GaussianBlur(24))
    bg.alpha_composite(overlay)

    db = ImageDraw.Draw(bg)
    # Abyssal chains and sunken bell silhouette in background
    draw_chain(db, 1420, 0, 1440, 760, 18, BRASS_DARK)
    draw_chain(db, 1640, 0, 1610, 620, 15, BRASS_DARK)
    draw_bell(db, 1440, 720, 160, body_col=(18, 52, 60), glow=VERDIGRIS)
    draw_bubbles(db, random.Random(101), 1920, 1080, 48, CYAN_GLOW)
    # Seabed floor silhouette
    db.polygon([(0, 940), (420, 880), (960, 955), (1480, 870), (1920, 930), (1920, 1080), (0, 1080)], fill=(*ABYSS_DARK, 255))
    bg.convert("RGB").save(ASSETS_DIR / "char_select_bg.png", quality=92)


CARD_THEMES = {
    # entry: (category_theme, motif)
    "ballast": ("ballast", "weight"),
    "strike_bellbound": ("strike", "harpoon"),
    "defend_bellbound": ("defense", "shield"),
    "plunge": ("depth", "helmet_dive"),
    "vent_valve": ("surface", "valve_burst"),
    "harpoon": ("brine", "harpoon"),
    "lead_swing": ("ballast", "weight"),
    "sounding_shot": ("depth", "gauge"),
    "chain_hook": ("salvage", "chain_hook"),
    "twin_fluke": ("brine", "twin_harpoon"),
    "breaching_blow": ("surface", "breach"),
    "silt_sweep": ("depth", "wave"),
    "crushing_weight": ("depth", "weight"),
    "keelhaul": ("surface", "anchor"),
    "barnacle_bash": ("defense", "shield"),
    "flotsam_toss": ("salvage", "hook"),
    "bulkhead": ("defense", "shield"),
    "blow_the_tanks": ("surface", "valve_burst"),
    "salt_spray": ("brine", "droplets"),
    "winch": ("salvage", "winch"),
    "take_on_ballast": ("ballast", "weight"),
    "periscope": ("surface", "periscope"),
    "copper_seal": ("defense", "bell"),
    "brine_flask": ("brine", "flask"),
    "updraft": ("surface", "breach"),
    "benthic_hammer": ("depth", "anchor"),
    "trident_volley": ("strike", "twin_harpoon"),
    "depth_charge": ("brine", "bell"),
    "sunken_anchor": ("depth", "anchor"),
    "decompression": ("surface", "valve_burst"),
    "trawl_drag": ("salvage", "chain_hook"),
    "saltburn_strike": ("brine", "harpoon"),
    "jet_propulsion": ("surface", "breach"),
    "pressure_spike": ("depth", "gauge"),
    "chain_whip": ("salvage", "chain_hook"),
    "abyssal_bite": ("depth", "tentacles"),
    "submerged_ambush": ("depth", "harpoon"),
    "ballast_tank": ("ballast", "bell"),
    "jettison": ("surface", "weight"),
    "deep_haul": ("salvage", "winch"),
    "corrosive_bilge": ("brine", "droplets"),
    "airlock": ("defense", "bell"),
    "siphon_depth": ("depth", "gauge"),
    "thermocline": ("surface", "wave"),
    "reinforce_seam": ("defense", "shield"),
    "sunken_cache": ("salvage", "bell"),
    "hydrostatic_lock": ("depth", "shield"),
    "salt_crust": ("brine", "shield"),
    "tether_line": ("salvage", "chain_hook"),
    "sounding_lead": ("depth", "weight"),
    "equalize": ("defense", "gauge"),
    "dive_buddy": ("coop", "helmet_dive"),
    "share_oxygen": ("coop", "flask"),
    "signal_flare": ("coop", "breach"),
    "riveted_plating": ("power", "shield"),
    "tidal_engine": ("power", "winch"),
    "rust_aura": ("brine", "droplets"),
    "endless_winch": ("salvage", "winch"),
    "sinking_feeling": ("depth", "anchor"),
    "heavy_bilge": ("ballast", "weight"),
    "pressurized_suit": ("defense", "helmet_dive"),
    "seafloor_scavenger": ("salvage", "hook"),
    "brine_condenser": ("brine", "flask"),
    "krakens_grasp": ("brine", "tentacles"),
    "leviathan_breach": ("surface", "tentacles"),
    "abyssal_crush": ("depth", "bell"),
    "maelstrom": ("depth", "wave"),
    "harpoon_barrage": ("brine", "twin_harpoon"),
    "deadweight_drop": ("ballast", "anchor"),
    "the_bends": ("brine", "gauge"),
    "hullbreaker": ("strike", "anchor"),
    "bathysphere": ("defense", "bell"),
    "saturate": ("brine", "flask"),
    "diving_protocol": ("depth", "helmet_dive"),
    "emergency_ascent": ("surface", "breach"),
    "sunken_vault": ("salvage", "bell"),
    "full_flood": ("depth", "wave"),
    "ballast_avalanche": ("ballast", "weight"),
    "echo_sounder": ("salvage", "gauge"),
    "tow_cable": ("coop", "chain_hook"),
    "abyssal_form": ("ancient", "helmet_dive"),
    "benthic_pressure": ("power", "gauge"),
    "tidal_dynamo": ("power", "winch"),
    "barnacle_carapace": ("defense", "shield"),
    "hydrothermal_vent": ("brine", "valve_burst"),
    "seafloor_reliquary": ("salvage", "bell"),
    "abyssal_lantern": ("brine", "bell"),
    "titanium_bell": ("defense", "bell"),
    "undertow": ("depth", "wave"),
    "diving_bell_formation": ("coop", "bell"),
    "mariana_plunge": ("ancient", "helmet_dive"),
    "hadal_pact": ("ancient", "tentacles"),
}

THEME_COLORS = {
    "strike": ((26, 84, 88), (8, 22, 30), CYAN_GLOW),
    "defense": ((24, 96, 98), (9, 30, 38), VERDIGRIS_BRIGHT),
    "depth": ((12, 54, 78), (4, 12, 22), CYAN_GLOW),
    "surface": ((44, 152, 146), (10, 42, 52), PEARL_WHITE),
    "salvage": ((88, 68, 32), (16, 22, 24), SALVAGE_AMBER),
    "brine": ((22, 92, 62), (7, 24, 20), BRINE_GLOW),
    "ballast": ((58, 72, 82), (14, 20, 26), BRASS_LIGHT),
    "power": ((30, 108, 108), (8, 26, 36), BRASS_LIGHT),
    "coop": ((46, 134, 136), (12, 34, 46), PEARL_WHITE),
    "ancient": ((18, 122, 118), (6, 12, 22), CYAN_GLOW),
}


def draw_motif(d: ImageDraw.ImageDraw, img: Image.Image, rng: random.Random, motif: str, accent):
    cx, cy = 125, 95
    draw_glow_circle(img, cx, cy, 42, accent, alpha=110)

    if motif == "harpoon":
        draw_harpoon(d, 48, 154, 202, 38, shaft=BRASS_LIGHT, tip=accent)
    elif motif == "twin_harpoon":
        draw_harpoon(d, 40, 145, 190, 34, shaft=BRASS_MID, tip=accent)
        draw_harpoon(d, 66, 165, 214, 54, shaft=BRASS_LIGHT, tip=accent)
    elif motif == "shield":
        draw_shield_bulkhead(d, cx, cy, 56, fill=TEAL_DEEP, trim=BRASS_LIGHT)
    elif motif == "helmet_dive":
        draw_diving_helmet(d, cx, cy, 48, glow=accent, brass=BRASS_MID)
    elif motif == "valve_burst":
        # Pressure wheel valve + radial cyan jets
        for ang in range(0, 360, 45):
            r1 = math.radians(ang)
            d.line((cx, cy, cx + math.cos(r1) * 74, cy + math.sin(r1) * 74), fill=(*accent, 210), width=4)
        d.ellipse((cx - 42, cy - 42, cx + 42, cy + 42), outline=(*CRIMSON_ACCENT, 255), width=7)
        d.ellipse((cx - 14, cy - 14, cx + 14, cy + 14), fill=(*BRASS_LIGHT, 255), outline=(*BRASS_DARK, 255), width=2)
    elif motif == "weight":
        # Trapezoid lead ballast block with ring
        d.ellipse((cx - 14, cy - 66, cx + 14, cy - 38), outline=(*BRASS_LIGHT, 255), width=4)
        d.polygon([(cx - 38, cy - 36), (cx + 38, cy - 36), (cx + 54, cy + 52), (cx - 54, cy + 52)], fill=(*SLATE_IRON, 255), outline=(*BRASS_LIGHT, 255))
        d.line((cx - 32, cy + 8, cx + 32, cy + 8), fill=(*accent, 210), width=4)
    elif motif == "gauge":
        draw_gauge(d, cx, cy, 56, needle_deg=rng.randint(-80, 95), glow=accent)
    elif motif == "chain_hook":
        draw_chain(d, 56, 30, 118, 92, 5, BRASS_LIGHT)
        d.arc((cx - 30, cy - 12, cx + 42, cy + 62), 340, 210, fill=(*SLATE_LIGHT, 255), width=7)
        d.polygon([(cx + 38, cy + 14), (cx + 54, cy + 4), (cx + 42, cy + 32)], fill=(*accent, 255))
    elif motif == "hook":
        d.line((cx, 24, cx, 78), fill=(*BRASS_LIGHT, 255), width=4)
        d.arc((cx - 28, 68, cx + 36, 136), 340, 215, fill=(*accent, 255), width=7)
    elif motif == "breach":
        # Upward breaching bell / jet wake
        for dx in (-26, 0, 26):
            d.line((cx + dx, 168, cx + dx * 0.4, 52), fill=(*accent, 200), width=4)
        draw_bell(d, cx, cy - 8, 46, body_col=BRASS_LIGHT, glow=accent)
    elif motif == "wave":
        for dy, wcol in [(-24, TEAL_DEEP), (4, VERDIGRIS), (32, accent)]:
            pts = []
            for ix in range(18, 234, 12):
                wy = cy + dy + math.sin((ix + dy) * 0.06) * 16
                pts.append((ix, wy))
            d.line(pts, fill=(*wcol, 240), width=7)
    elif motif == "anchor":
        draw_anchor(d, cx, cy + 4, 64, col=SLATE_LIGHT)
    elif motif == "winch":
        draw_gear_winch(d, cx - 18, cy - 6, 42, teeth=8, col=BRASS_MID)
        draw_gear_winch(d, cx + 34, cy + 28, 24, teeth=6, col=COPPER)
    elif motif == "periscope":
        d.line((cx - 18, 165, cx - 18, 56, cx + 34, 56), fill=(*BRASS_MID, 255), width=12)
        d.ellipse((cx + 22, 42, cx + 52, 72), fill=(*accent, 240), outline=(*BRASS_LIGHT, 255), width=3)
    elif motif == "bell":
        draw_bell(d, cx, cy, 56, body_col=BRASS_MID, glow=accent)
    elif motif == "droplets":
        draw_droplets(d, rng, cx, cy, 11, col=accent)
    elif motif == "flask":
        draw_flask(d, cx, cy + 4, 56, liquid=accent)
    elif motif == "tentacles":
        draw_tentacles(d, cx, cy + 4, 62, col=VERDIGRIS)


def draw_card_portraits():
    out = ASSETS_DIR / "cards"
    out.mkdir(parents=True, exist_ok=True)
    w, h = 250, 190
    for entry, (theme, motif) in CARD_THEMES.items():
        seed = int.from_bytes(hashlib.sha256(entry.encode()).digest()[:4], "little")
        rng = random.Random(seed)
        c1, c2, accent = THEME_COLORS[theme]
        img = radial_bg(w, h, c1, c2, cy_ratio=rng.uniform(0.38, 0.56), cx_ratio=rng.uniform(0.42, 0.58))
        # Subtle sea shafts / depth grid lines composited cleanly
        grid_ov = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        gd = ImageDraw.Draw(grid_ov)
        for i in range(4):
            y = 26 + i * 44
            gd.line((0, y, w, y), fill=(*VERDIGRIS_BRIGHT, 32), width=1)
        img.alpha_composite(grid_ov)
        d = ImageDraw.Draw(img)
        draw_motif(d, img, rng, motif, accent)
        bub_ov = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        draw_bubbles(ImageDraw.Draw(bub_ov), rng, w, h, rng.randint(5, 11), accent)
        img.alpha_composite(bub_ov)
        # Thin vignette border
        d.rectangle((0, 0, w - 1, h - 1), outline=(*BRASS_DARK, 220), width=2)
        img.save(out / f"{entry}.png")


def draw_relics_and_potions():
    rdir = ASSETS_DIR / "relics"
    rdir.mkdir(parents=True, exist_ok=True)
    pdir = ASSETS_DIR / "potions"
    pdir.mkdir(parents=True, exist_ok=True)

    relic_specs = [
        ("brass_bell", "bell", BRASS_MID, CYAN_GLOW),
        ("abyssal_bell", "bell", VERDIGRIS_BRIGHT, CYAN_GLOW),
        ("rusty_compass", "gauge", COPPER, BRINE_GLOW),
        ("copper_gaskets", "shield", COPPER, BRASS_LIGHT),
        ("salvagers_gaff", "chain_hook", BRASS_LIGHT, SALVAGE_AMBER),
        ("bathymetric_gauge", "gauge", BRASS_MID, CYAN_GLOW),
        ("bioluminescent_lure", "droplets", TEAL_DEEP, BRINE_GLOW),
        ("lead_ballast_belt", "weight", SLATE_IRON, BRASS_LIGHT),
        ("cracked_pressure_valve", "valve_burst", COPPER, CRIMSON_ACCENT),
    ]
    for entry, motif, main_col, accent in relic_specs:
        img = Image.new("RGBA", (128, 128), (0, 0, 0, 0))
        draw_glow_circle(img, 64, 64, 34, accent, alpha=105)
        d = ImageDraw.Draw(img)
        if motif == "bell":
            draw_bell(d, 64, 66, 46, body_col=main_col, glow=accent)
        elif motif == "gauge":
            draw_gauge(d, 64, 64, 46, needle_deg=-35, glow=accent)
        elif motif == "shield":
            d.ellipse((18, 18, 110, 110), outline=(*main_col, 255), width=14)
            d.ellipse((34, 34, 94, 94), outline=(*accent, 255), width=6)
        elif motif == "chain_hook":
            draw_chain(d, 26, 22, 58, 56, 4, main_col)
            d.arc((36, 40, 96, 106), 340, 215, fill=(*SLATE_LIGHT, 255), width=8)
            d.polygon([(92, 66), (108, 52), (96, 86)], fill=(*accent, 255))
        elif motif == "droplets":
            draw_tentacles(d, 64, 66, 42, col=VERDIGRIS)
            d.ellipse((44, 30, 84, 70), fill=(*accent, 245), outline=(*ABYSS_DARK, 255), width=3)
        elif motif == "weight":
            d.rounded_rectangle((16, 42, 112, 88), radius=10, fill=(*main_col, 255), outline=(*accent, 255), width=3)
            for bx in (34, 64, 94):
                d.rectangle((bx - 10, 46, bx + 10, 84), fill=(*BRASS_MID, 255), outline=(*BRASS_DARK, 255), width=2)
        elif motif == "valve_burst":
            d.ellipse((20, 20, 108, 108), outline=(*main_col, 255), width=10)
            d.line((26, 64, 102, 64), fill=(*BRASS_LIGHT, 255), width=5)
            d.line((64, 26, 64, 102), fill=(*BRASS_LIGHT, 255), width=5)
            d.line((44, 24, 84, 104), fill=(*accent, 255), width=4)

        img.save(rdir / f"{entry}.png")

        # Outline texture: dark opaque alpha mask dilated slightly
        alpha = img.split()[3]
        outline = Image.new("RGBA", (128, 128), (12, 18, 22, 255))
        dilated = alpha.filter(ImageFilter.MaxFilter(5))
        outline.putalpha(dilated)
        outline.save(rdir / f"{entry}_outline.png")

    potion_specs = [
        ("brine_vial", BRINE_GLOW),
        ("ballast_draught", BRASS_LIGHT),
        ("bottled_abyss", CYAN_GLOW),
    ]
    for entry, liquid in potion_specs:
        img = Image.new("RGBA", (128, 128), (0, 0, 0, 0))
        draw_glow_circle(img, 64, 72, 36, liquid, alpha=120)
        d = ImageDraw.Draw(img)
        draw_flask(d, 64, 68, 48, liquid=liquid)
        img.save(pdir / f"{entry}.png")
        alpha = img.split()[3]
        outline = Image.new("RGBA", (128, 128), (12, 18, 22, 255))
        outline.putalpha(alpha.filter(ImageFilter.MaxFilter(5)))
        outline.save(pdir / f"{entry}_outline.png")


def draw_powers():
    pwdir = ASSETS_DIR / "powers"
    pwdir.mkdir(parents=True, exist_ok=True)
    specs = {
        "brine_power": (BRINE_GLOW, "droplets"),
        "salt_crust_thorns_power": (BRINE_GLOW, "shield"),
        "riveted_plating_power": (BRASS_LIGHT, "shield"),
        "tidal_engine_power": (PEARL_WHITE, "winch"),
        "rust_aura_power": (BRINE_GLOW, "droplets"),
        "endless_winch_power": (SALVAGE_AMBER, "winch"),
        "sinking_feeling_power": (CYAN_GLOW, "anchor"),
        "heavy_bilge_power": (BRASS_LIGHT, "weight"),
        "pressurized_suit_power": (VERDIGRIS_BRIGHT, "helmet_dive"),
        "seafloor_scavenger_power": (SALVAGE_AMBER, "hook"),
        "brine_condenser_power": (BRINE_GLOW, "flask"),
        "abyssal_form_power": (CYAN_GLOW, "helmet_dive"),
        "benthic_pressure_power": (CRIMSON_ACCENT, "gauge"),
        "tidal_dynamo_power": (CYAN_GLOW, "winch"),
        "barnacle_carapace_power": (VERDIGRIS_BRIGHT, "shield"),
        "hydrothermal_vent_power": (BRINE_GLOW, "valve_burst"),
        "seafloor_reliquary_power": (SALVAGE_AMBER, "bell"),
        "abyssal_lantern_power": (BRINE_GLOW, "bell"),
        "titanium_bell_power": (PEARL_WHITE, "bell"),
        "undertow_power": (CYAN_GLOW, "wave"),
        "diving_bell_formation_power": (PEARL_WHITE, "bell"),
        "hadal_pact_power": (CRIMSON_ACCENT, "tentacles"),
        "bathysphere_power": (CYAN_GLOW, "shield"),
    }
    for entry, (col, kind) in specs.items():
        img = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
        draw_glow_circle(img, 32, 32, 22, col, alpha=110)
        d = ImageDraw.Draw(img)
        d.rounded_rectangle((6, 6, 58, 58), radius=12, fill=(*ABYSS_MID, 235), outline=(*col, 255), width=2)
        if kind == "bell":
            draw_bell(d, 32, 33, 18, body_col=BRASS_MID, glow=col)
        elif kind == "shield":
            draw_shield_bulkhead(d, 32, 32, 20, fill=TEAL_DEEP, trim=col)
        elif kind == "gauge":
            draw_gauge(d, 32, 32, 18, needle_deg=-30, glow=col)
        elif kind == "droplets":
            draw_droplets(d, random.Random(entry), 32, 32, 5, col=col)
        elif kind == "winch":
            draw_gear_winch(d, 32, 32, 16, teeth=6, col=BRASS_MID)
        elif kind == "anchor":
            draw_anchor(d, 32, 32, 20, col=col)
        elif kind == "weight":
            d.polygon([(20, 22), (44, 22), (48, 46), (16, 46)], fill=(*SLATE_IRON, 255), outline=(*col, 255))
        elif kind == "helmet_dive":
            draw_diving_helmet(d, 32, 32, 17, glow=col, brass=BRASS_MID)
        elif kind == "hook":
            d.arc((20, 20, 44, 44), 340, 220, fill=(*col, 255), width=4)
        elif kind == "flask":
            draw_flask(d, 32, 33, 18, liquid=col)
        elif kind == "valve_burst":
            d.ellipse((18, 18, 46, 46), outline=(*col, 255), width=4)
        elif kind == "wave":
            d.line((14, 36, 26, 24, 38, 38, 50, 26), fill=(*col, 255), width=4)
        elif kind == "tentacles":
            draw_tentacles(d, 32, 32, 20, col=col)
        img.save(pwdir / f"{entry}.png")


def main():
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    draw_hero()
    draw_ui_icons()
    draw_card_portraits()
    draw_relics_and_potions()
    draw_powers()
    png_count = sum(1 for _ in ASSETS_DIR.rglob("*.png"))
    print(f"Generated {png_count} PNG assets in {ASSETS_DIR}")


if __name__ == "__main__":
    main()
