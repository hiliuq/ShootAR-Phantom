#!/usr/bin/env python3
"""Generate ShootAR: Phantom Edition artwork (app icons, logo, weapon icons).

Logo source: the user-supplied Phantom ghost mark
(/storage/emulated/0/Download/PhantomLogo/phantom-ghost-logo-2048-white.png).
Everything else is drawn procedurally by this script.
"""
import os
import math
from PIL import Image, ImageDraw, ImageFont, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LOGO_SRC = "/storage/emulated/0/Download/PhantomLogo/phantom-ghost-logo-2048-white.png"
LOGO_DARK_SRC = "/storage/emulated/0/Download/PhantomLogo/phantom-ghost-logo-2048-dark.png"
FONT_DISPLAY = os.path.join(ROOT, "Assets/Resources/Fonts/Tektur.ttf")
FONT_MONO = os.path.join(ROOT, "Assets/Resources/Fonts/JetBrainsMono-Bold.ttf")

BG = (7, 7, 8)
SURFACE = (18, 18, 21)
SURFACE2 = (26, 26, 31)
TEXT = (231, 231, 234)
DIM = (139, 139, 146)
ACCENT = (224, 26, 20)
CYAN = (56, 224, 248)


def ensure(path):
    os.makedirs(path, exist_ok=True)
    return path


def font(path, size):
    try:
        return ImageFont.truetype(path, size)
    except Exception:
        return ImageFont.load_default()


def glyph(size, color="white"):
    """Return the ghost logo as RGBA at the requested square size."""
    src = Image.open(LOGO_SRC if color == "white" else LOGO_DARK_SRC).convert("RGBA")
    bbox = src.getbbox()
    src = src.crop(bbox)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    ratio = min((size * 0.92) / src.width, (size * 0.92) / src.height)
    w, h = int(src.width * ratio), int(src.height * ratio)
    glyph_img = src.resize((w, h), Image.LANCZOS)
    canvas.alpha_composite(glyph_img, ((size - w) // 2, (size - h) // 2))
    return canvas


def make_icon(size, with_bg=True):
    base = Image.new("RGBA", (size * 2, size * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(base)
    if with_bg:
        s = size * 2
        d.rectangle([0, 0, s, s], fill=BG + (255,))
        # faint corner cuts + scanlines for a subtle tech feel
        for y in range(0, s, 8):
            d.line([(0, y), (s, y)], fill=(255, 255, 255, 6), width=1)
        cut = int(s * 0.11)
        d.line([(cut, 0), (0, cut)], fill=ACCENT + (255,), width=max(2, s // 110))
        d.line([(s - cut, s), (s, s - cut)], fill=ACCENT + (255,), width=max(2, s // 110))
    g = glyph(int(size * 2 * 0.78))
    base.alpha_composite(g, ((size * 2 - g.width) // 2, (size * 2 - g.height) // 2))
    return base.resize((size, size), Image.LANCZOS)


def make_logo_assets():
    ui = ensure(os.path.join(ROOT, "Assets/Resources/UI"))
    textures = ensure(os.path.join(ROOT, "Assets/Textures/Icons"))
    docs = ensure(os.path.join(ROOT, "docs"))

    g = glyph(1024)
    g.resize((512, 512), Image.LANCZOS).save(os.path.join(ui, "logo.png"))
    glyph(1024, "dark").resize((512, 512), Image.LANCZOS).save(os.path.join(ui, "logo_dark.png"))
    # red-accent ghost for highlight states
    ghost = glyph(1024)
    arr = ghost.split()
    r, gg, b, a = arr
    tinted = Image.merge("RGBA", (r.point(lambda v: 255), gg.point(lambda v: 122), b.point(lambda v: 112), a))
    tinted.resize((512, 512), Image.LANCZOS).save(os.path.join(ui, "logo_accent.png"))

    # Launcher icons
    for sz in (48, 72, 96, 144, 192):
        make_icon(sz).save(os.path.join(textures, "icon_%d.png" % sz))
    make_icon(512).save(os.path.join(docs, "app_icon_512.png"))

    # Splash / backdrop
    W, H = 1920, 1080
    sp = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(sp)
    for y in range(0, H, 4):
        d.line([(0, y), (W, y)], fill=(11, 11, 13), width=1)
    # scan glow
    glow = Image.new("RGB", (W, H), BG)
    gd = ImageDraw.Draw(glow)
    gd.ellipse([W // 2 - 480, H // 2 - 420, W // 2 + 480, H // 2 + 420], fill=(58, 10, 10))
    glow = glow.filter(ImageFilter.GaussianBlur(160))
    sp = Image.blend(sp, glow, 0.55)
    d = ImageDraw.Draw(sp)
    gh = glyph(440)
    sp.paste(gh, (W // 2 - gh.width // 2, 150), gh)
    f_big = font(FONT_DISPLAY, 132)
    f_small = font(FONT_MONO, 28)
    t = "SHOOTAR"
    tw = d.textlength(t, font=f_big)
    d.text(((W - tw) / 2, 640), t, font=f_big, fill=TEXT)
    sub = "PHANTOM EDITION  /  AR LAN COMBAT"
    sw = d.textlength(sub, font=f_small)
    d.text(((W - sw) / 2, 810), sub, font=f_small, fill=DIM)
    d.line([(W // 2 - 240, 780), (W // 2 + 240, 780)], fill=ACCENT, width=4)
    d.line([(W // 2 - 100, 780), (W // 2 + 100, 780)], fill=CYAN, width=4)
    sp.resize((960, 540), Image.LANCZOS).save(os.path.join(ui, "splash_bg.png"))
    sp.save(os.path.join(docs, "splash_preview.png"))
    # App icon preview composite
    ic = make_icon(512)
    ic.save(os.path.join(docs, "app_icon_preview.png"))


# ---------------------------------------------------------------------------
# Weapon icons
# ---------------------------------------------------------------------------

def kick(points, ox=0, oy=0):
    return [(x + ox, y + oy) for x, y in points]


def draw_gun(d, kind, accent=ACCENT):
    """Draw on a 512x512 canvas; weapon points right, centred around y~250."""
    L = (231, 231, 234)       # light body
    M = (150, 150, 158)       # mid
    D = (74, 74, 82)          # dark
    A = accent

    def R(x0, y0, x1, y1, fill=L, outline=None, r=0):
        if x0 > x1:
            x0, x1 = x1, x0
        if y0 > y1:
            y0, y1 = y1, y0
        if r:
            d.rounded_rectangle([x0, y0, x1, y1], radius=r, fill=fill, outline=outline)
        else:
            d.rectangle([x0, y0, x1, y1], fill=fill, outline=outline)

    def P(pts, fill=L, outline=None):
        d.polygon(pts, fill=fill, outline=outline)

    def grip(x, y, w=38, h=95, slant=14, fill=M):
        P([(x, y), (x + w, y), (x + w - slant, y + h), (x - slant, y + h)], fill=fill)

    def trigger_guard(x, y):
        d.arc([x, y, x + 48, y + 38], 0, 180, fill=M, width=6)
        R(x + 26, y + 2, x + 32, y + 24, fill=M)

    if kind in ("pistol", "suppressed"):
        R(150, 170, 330, 228, L, r=4)                 # slide
        R(330, 186, 362, 212, M)                      # muzzle
        R(175, 228, 320, 246, M)                      # frame
        grip(188, 242, 46, 108, 16, D)                # grip
        R(212, 246, 240, 276, D)                      # trigger guard
        R(152, 176, 180, 194, A)                      # slide accent
        if kind == "suppressed":
            R(356, 174, 478, 224, D, r=8)             # suppressor
            for x in range(374, 470, 22):
                R(x, 180, x + 8, 218, M)
        else:
            R(352, 190, 372, 204, D)
        R(214, 160, 232, 170, M)                      # rear sight
        R(316, 160, 334, 170, M)

    elif kind == "revolver":
        R(160, 172, 300, 224, L, r=4)                 # frame
        R(300, 184, 410, 208, M, r=4)                 # barrel
        R(180, 214, 326, 240, M)
        d.ellipse([238, 186, 300, 248], fill=D)       # cylinder
        for a in range(0, 360, 60):
            cx = 269 + 22 * math.cos(math.radians(a))
            cy = 217 + 22 * math.sin(math.radians(a))
            d.ellipse([cx - 6, cy - 6, cx + 6, cy + 6], fill=M)
        P([(186, 238), (236, 238), (208, 356), (158, 356)], D)
        d.arc([206, 246, 252, 284], 0, 180, fill=M, width=6)
        R(392, 184, 400, 170, M)                      # front sight
        R(170, 178, 206, 194, A)

    elif kind in ("smg", "smg_compact", "smg_rapid"):
        scale = {"smg": 1.0, "smg_compact": 0.82, "smg_rapid": 0.92}[kind]
        R(110, 186, 330, 238, L, r=4)
        R(330, 198, 356 + int(40 * scale), 220, M)
        R(118, 170, 316, 180, M)                      # top rail
        grip(196, 250, 36, 88, 12, D)
        R(258, 238, 290, 336, D, r=2)                 # magazine
        R(100, 190, 122, 214, A)
        if kind == "smg_rapid":
            R(350, 200, 408, 214, D)
            R(250, 238, 286, 372, D)
        if kind == "smg_compact":
            R(170, 238, 196, 300, D)
        # folding stock / brace
        d.line([(112, 200), (62, 190), (62, 246), (112, 236)], fill=M, width=8)

    elif kind in ("rifle", "rifle_burst", "carbine", "bullpup", "battle"):
        if kind == "bullpup":
            R(250, 190, 420, 246, L, r=4)             # rear body
            R(420, 202, 470, 222, M)                  # short barrel
            R(232, 196, 286, 320, D, r=2)             # rear magazine
            R(160, 202, 250, 238, M)                  # front handguard
            R(380, 196, 400, 252, D)                  # grip
            R(100, 198, 150, 230, D)                  # butt
        else:
            R(96, 196, 140, 240, D)                   # stock
            R(140, 192, 360, 240, L, r=4)             # receiver
            R(360, 204, 458 if kind != "carbine" else 436, 222, M)   # barrel
            R(458 if kind != "carbine" else 436, 202, 474 if kind != "carbine" else 448, 226, D)
            R(196, 244, 230, 326, D, r=2)             # magazine
            grip(282, 246, 34, 86, 12, D)
            R(300, 180, 372, 190, M)                  # rail
            R(152, 198, 192, 212, A)
            if kind == "carbine":
                R(252, 244, 280, 312, D)
                R(148, 182, 246, 190, M)
            if kind == "battle":
                R(300, 244, 336, 348, D)
                R(350, 214, 430, 226, D)
            if kind == "rifle_burst":
                R(330, 180, 410, 190, M)
                R(396, 172, 430, 182, M)
        if kind in ("rifle", "battle"):
            # optic
            R(240, 160, 320, 184, D, r=4)
            R(248, 168, 312, 176, M)
        if kind == "bullpup":
            R(280, 172, 360, 190, D, r=4)

    elif kind in ("dmr", "sniper_bolt", "sniper_semi"):
        if kind == "sniper_bolt":
            R(80, 198, 132, 244, D)                   # stock
            R(132, 196, 326, 238, L, r=4)
            R(326, 208, 486, 222, M)                  # long barrel
            R(486, 204, 500, 226, D)                  # muzzle brake
            R(196, 180, 350, 212, D, r=10)            # scope
            d.ellipse([334, 176, 362, 216], fill=M)
            d.ellipse([186, 180, 206, 212], fill=D)
            R(196, 196, 208, 202, D)
            R(236, 196, 246, 202, D)
            R(156, 202, 184, 214, A)
            R(296, 238, 324, 300, D, r=2)             # bolt / mag
            grip(260, 240, 32, 84, 10, D)
        else:
            R(96, 196, 140, 240, D)
            R(140, 190, 350, 240, L, r=4)
            R(350, 204, 474, 222, M)
            R(474, 200, 496, 226, D)
            grip(278, 244, 34, 86, 12, D)
            R(196, 244, 236, 326, D, r=2)             # mag
            R(150, 198, 184, 212, A)
            if kind == "dmr":
                R(214, 156, 330, 186, D, r=10)        # scope
                d.ellipse([318, 152, 344, 190], fill=M)
                d.ellipse([204, 156, 222, 186], fill=D)
                R(246, 184, 296, 192, D)
                R(160, 182, 250, 190, M)
            else:
                R(210, 172, 310, 190, D, r=4)
                R(250, 160, 300, 176, D, r=4)
                R(152, 182, 240, 190, M)

    elif kind in ("shotgun_pump", "shotgun_auto", "shotgun_double"):
        if kind == "shotgun_double":
            R(150, 196, 360, 240, L, r=4)
            R(360, 200, 492, 214, M)
            R(360, 218, 492, 232, M)
            P([(180, 240), (232, 240), (192, 352), (140, 352)], D)
            R(232, 240, 270, 276, D)
            R(240, 188, 300, 198, M)
            R(160, 202, 208, 214, A)
        elif kind == "shotgun_pump":
            R(78, 198, 140, 242, D)
            R(140, 194, 340, 240, L, r=4)
            R(340, 206, 490, 226, M)
            R(236, 232, 318, 256, D, r=4)             # pump
            R(320, 206, 470, 218, D)                  # tube
            grip(280, 244, 34, 84, 12, D)
            R(150, 200, 190, 214, A)
            R(346, 222, 422, 240, D)                  # heat shield
        else:
            R(86, 196, 136, 240, D)
            R(136, 192, 350, 240, L, r=4)
            R(350, 204, 462, 224, M)
            R(258, 240, 310, 338, D, r=2)             # drum mag
            d.ellipse([254, 300, 336, 372], fill=D)
            d.ellipse([274, 320, 316, 362], fill=M)
            grip(280, 246, 34, 82, 10, D)
            R(150, 198, 190, 212, A)
            R(380, 226, 430, 240, D)

    elif kind in ("lmg", "energy"):
        if kind == "lmg":
            R(72, 194, 128, 246, D)                   # stock
            R(128, 190, 372, 244, L, r=4)
            R(372, 206, 492, 224, M)
            R(492, 200, 504, 230, D)
            R(372, 206, 484, 218, D)                  # under-barrel
            R(238, 240, 304, 322, D, r=4)             # box mag
            d.ellipse([244, 280, 330, 366], fill=D)
            d.ellipse([264, 300, 310, 346], fill=M)
            grip(310, 246, 34, 84, 12, D)
            # bipod
            d.line([(432, 226), (404, 330)], fill=M, width=7)
            d.line([(432, 226), (460, 330)], fill=M, width=7)
            R(140, 196, 196, 212, A)
            R(346, 198, 380, 206, M)
        else:
            R(110, 190, 360, 246, L, r=14)            # chunky body
            R(360, 204, 400, 232, M, r=6)
            R(400, 212, 474, 224, CYAN, r=6)          # glowing emitter
            R(420, 198, 432, 238, A)
            R(448, 198, 460, 238, A)
            grip(206, 252, 42, 96, 14, D)
            R(286, 246, 320, 292, D, r=4)
            R(128, 200, 192, 214, A)
            for i in range(3):
                d.ellipse([150 + i * 46, 218, 168 + i * 46, 236], fill=D)
            R(250, 170, 300, 188, D, r=6)             # coil
            R(258, 176, 292, 182, CYAN)

    else:  # fallback generic rifle
        R(120, 190, 380, 240, L, r=4)
        R(380, 204, 470, 222, M)
        grip(260, 244, 34, 86, 12, D)
        R(150, 198, 190, 212, A)


WEAPONS = [
    # id, archetype, accent variant, label
    ("standard_pistol", "pistol", ACCENT),
    ("heavy_pistol", "pistol", (234, 200, 54)),
    ("suppressed_pistol", "suppressed", CYAN),
    ("burst_pistol", "pistol", (178, 108, 255)),
    ("revolver", "revolver", (234, 200, 54)),
    ("compact_smg", "smg_compact", CYAN),
    ("rapid_smg", "smg_rapid", ACCENT),
    ("tactical_smg", "smg", (234, 200, 54)),
    ("assault_rifle", "rifle", ACCENT),
    ("burst_assault_rifle", "rifle_burst", (178, 108, 255)),
    ("carbine_rifle", "carbine", CYAN),
    ("bullpup_rifle", "bullpup", (234, 200, 54)),
    ("battle_rifle", "battle", ACCENT),
    ("dmr", "dmr", CYAN),
    ("bolt_sniper", "sniper_bolt", (234, 200, 54)),
    ("semi_sniper", "sniper_semi", ACCENT),
    ("pump_shotgun", "shotgun_pump", ACCENT),
    ("auto_shotgun", "shotgun_auto", (234, 200, 54)),
    ("double_barrel", "shotgun_double", (234, 200, 54)),
    ("light_machine_gun", "lmg", ACCENT),
    ("energy_blaster", "energy", CYAN),
]


def make_weapon_icons():
    folder = ensure(os.path.join(ROOT, "Assets/Resources/UI/WeaponIcons"))
    f_num = font(FONT_MONO, 30)
    f_tag = font(FONT_MONO, 20)
    for i, (wid, kind, accent) in enumerate(WEAPONS, 1):
        S = 512
        img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
        d = ImageDraw.Draw(img)
        # cut-corner dark card
        c = 36
        poly = [(c, 8), (S - 8, 8), (S - 8, S - c), (S - c, S - 8), (8, S - 8), (8, c)]
        d.polygon(poly, fill=SURFACE + (255,))
        d.line(poly + [poly[0]], fill=(52, 52, 60, 255), width=3)
        d.line([(8, 96), (S - 8, 96)], fill=(38, 38, 44, 255), width=2)
        # accent corner tick
        d.line([(c, 8), (8, c)], fill=accent + (255,), width=6)
        d.line([(8, S - 100), (44, S - 100)], fill=accent + (255,), width=4)
        # number + tag
        d.text((34, 26), "%02d" % i, font=f_num, fill=TEXT + (220,))
        d.text((S - 38 - d.textlength("SHOOTAR / ARMORY", font=f_tag), 36), "SHOOTAR / ARMORY", font=f_tag, fill=DIM + (255,))
        # weapon drawn on temp layer then pasted centred
        layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
        ld = ImageDraw.Draw(layer)
        draw_gun(ld, kind, accent)
        bbox = layer.getbbox()
        if bbox:
            layer = layer.crop(bbox)
            max_w = int(S * 0.86)
            max_h = int(S * 0.50)
            ratio = min(max_w / layer.width, max_h / layer.height)
            nw, nh = int(layer.width * ratio), int(layer.height * ratio)
            layer = layer.resize((nw, nh), Image.LANCZOS)
            img.alpha_composite(layer, ((S - nw) // 2, 100 + (S - 116 - nh) // 2))
        # bottom accent bar
        d = ImageDraw.Draw(img)
        d.line([(34, S - 42), (S - 34, S - 42)], fill=(38, 38, 44, 255), width=2)
        for k in range(3):
            d.rectangle([34 + k * 26, S - 34, 52 + k * 26, S - 26], fill=accent + (255,))
        img.resize((256, 256), Image.LANCZOS).save(os.path.join(folder, wid + ".png"))
    # contact sheet for docs
    cols, rows = 5, 5
    sheet = Image.new("RGB", (cols * 260 + 20, rows * 260 + 20), BG)
    for idx, (wid, _, _) in enumerate(WEAPONS):
        ic = Image.open(os.path.join(folder, wid + ".png")).convert("RGBA")
        x = 10 + (idx % cols) * 260
        y = 10 + (idx // cols) * 260
        sheet.paste(ic, (x, y), ic)
    sheet.save(os.path.join(ROOT, "docs/weapon_icons_sheet.png"))


if __name__ == "__main__":
    make_logo_assets()
    make_weapon_icons()
    print("Artwork generated")
