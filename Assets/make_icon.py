"""
Generate the MPV Dialogue Improvement application icon.

Original, hand-drawn (vector-style, via PIL) bird mascot inspired by a round,
red, angry songbird. Because MPV Dialogue Improvement is an audio/dialogue tool, the bird is
"singing" a music note. Rendered at 4x supersampling for smooth edges, composited
on a warm glowing rounded-square tile, then exported as PNGs + a multi-res .ico.
"""
import math
import os
import sys
from PIL import Image, ImageDraw, ImageFilter

OUT_DIR = sys.argv[1] if len(sys.argv) > 1 else "."
S = 1024          # master canvas size
SS = 4            # supersample factor used while drawing, then downscaled
W = S * SS

def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(len(a)))

def radial_gradient(size, inner, outer, cx=0.5, cy=0.42):
    """Warm glow radial gradient."""
    img = Image.new("RGB", (size, size))
    px = img.load()
    maxd = math.hypot(max(cx, 1 - cx), max(cy, 1 - cy)) * size
    for y in range(size):
        for x in range(size):
            d = math.hypot(x - cx * size, y - cy * size) / maxd
            d = min(1.0, d)
            px[x, y] = lerp(inner, outer, d ** 1.15)
    return img

def rounded_mask(size, radius):
    m = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(m)
    d.rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return m

def ellipse(draw, cx, cy, rx, ry, **kw):
    draw.ellipse([cx - rx, cy - ry, cx + rx, cy + ry], **kw)

def draw_bird(draw):
    cx, cy = W * 0.52, W * 0.55
    body_r = W * 0.30

    # --- soft drop shadow under body ---
    sh = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    sd = ImageDraw.Draw(sh)
    ellipse(sd, cx, cy + body_r * 0.78, body_r * 0.95, body_r * 0.28,
            fill=(60, 20, 0, 150))
    return sh, (cx, cy, body_r)

def main():
    os.makedirs(OUT_DIR, exist_ok=True)

    # Background tile: warm amber -> deep orange glow, like firelit gold.
    bg = radial_gradient(S, inner=(255, 224, 140), outer=(176, 54, 6))
    bg = bg.resize((W, W), Image.LANCZOS)

    layer = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    draw = ImageDraw.Draw(layer)

    cx, cy = W * 0.52, W * 0.56
    body_r = W * 0.285

    # Drop shadow
    sh = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    sd = ImageDraw.Draw(sh)
    ellipse(sd, cx, cy + body_r * 0.9, body_r * 1.0, body_r * 0.26,
            fill=(50, 12, 0, 160))
    sh = sh.filter(ImageFilter.GaussianBlur(W * 0.02))
    layer = Image.alpha_composite(layer, sh)
    draw = ImageDraw.Draw(layer)

    # Tail feathers (behind body, left side)
    tail = (150, 20, 20, 255)
    for ang, length in [(-18, 1.0), (0, 1.12), (18, 1.0)]:
        a = math.radians(180 + ang)
        bx = cx - body_r * 0.72
        by = cy - body_r * 0.1
        tx = bx + math.cos(a) * body_r * 0.55 * length
        ty = by + math.sin(a) * body_r * 0.55 * length
        draw.line([(bx, by), (tx, ty)], fill=tail, width=int(W * 0.055))
        ellipse(draw, tx, ty, W * 0.028, W * 0.028, fill=tail)

    # Body: red circle with a subtle highlight
    body = (221, 40, 30, 255)
    body_dark = (170, 22, 18, 255)
    # shaded base
    ellipse(draw, cx, cy, body_r * 1.02, body_r * 1.02, fill=body_dark)
    ellipse(draw, cx, cy - body_r * 0.03, body_r, body_r, fill=body)
    # belly lighter patch
    ellipse(draw, cx, cy + body_r * 0.28, body_r * 0.6, body_r * 0.5,
            fill=(238, 86, 70, 255))
    # top glossy highlight
    hl = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    hd = ImageDraw.Draw(hl)
    ellipse(hd, cx - body_r * 0.3, cy - body_r * 0.5, body_r * 0.42,
            body_r * 0.3, fill=(255, 150, 130, 120))
    hl = hl.filter(ImageFilter.GaussianBlur(W * 0.02))
    layer = Image.alpha_composite(layer, hl)
    draw = ImageDraw.Draw(layer)

    # Head tuft feathers (3 spikes on top)
    for dx, h in [(-0.10, 1.0), (0.02, 1.25), (0.14, 1.0)]:
        base_x = cx + body_r * dx
        base_y = cy - body_r * 0.92
        tip_y = base_y - body_r * 0.4 * h
        draw.polygon([
            (base_x - W * 0.028, base_y),
            (base_x + W * 0.028, base_y),
            (base_x + W * 0.006, tip_y),
        ], fill=(150, 20, 20, 255))

    # Eye region: two white ovals close together
    eye_y = cy - body_r * 0.18
    eye_dx = body_r * 0.235
    eye_rx, eye_ry = body_r * 0.26, body_r * 0.32
    for sign in (-1, 1):
        ex = cx + sign * eye_dx
        ellipse(draw, ex, eye_y, eye_rx, eye_ry, fill=(255, 255, 255, 255))
    # Pupils (looking slightly forward/right)
    for sign in (-1, 1):
        ex = cx + sign * eye_dx + body_r * 0.05
        ellipse(draw, ex, eye_y + body_r * 0.03, body_r * 0.10, body_r * 0.12,
                fill=(30, 30, 40, 255))
        ellipse(draw, ex + body_r * 0.03, eye_y - body_r * 0.02,
                body_r * 0.03, body_r * 0.035, fill=(255, 255, 255, 255))

    # Angry eyebrows (thick black angled bars)
    brow = (40, 26, 22, 255)
    bw = int(W * 0.05)
    # left brow slopes down-inward, right brow mirror
    draw.line([(cx - eye_dx - eye_rx * 0.9, eye_y - eye_ry * 1.05),
               (cx - body_r * 0.02, eye_y - eye_ry * 0.55)],
              fill=brow, width=bw)
    draw.line([(cx + eye_dx + eye_rx * 0.9, eye_y - eye_ry * 1.05),
               (cx + body_r * 0.02, eye_y - eye_ry * 0.55)],
              fill=brow, width=bw)

    # Beak: open, singing (upper + lower mandible, mouth open)
    beak_x = cx - body_r * 0.05
    beak_y = cy + body_r * 0.14
    beak_w = body_r * 0.5
    top_beak = (255, 190, 48, 255)
    bot_beak = (232, 146, 18, 255)
    mouth = (120, 24, 18, 255)
    # open mouth interior
    draw.polygon([
        (beak_x, beak_y - beak_w * 0.02),
        (beak_x + beak_w * 0.95, beak_y + beak_w * 0.14),
        (beak_x + beak_w * 0.1, beak_y + beak_w * 0.34),
    ], fill=mouth)
    # upper mandible
    draw.polygon([
        (beak_x - beak_w * 0.08, beak_y - beak_w * 0.12),
        (beak_x + beak_w * 1.02, beak_y + beak_w * 0.12),
        (beak_x + beak_w * 0.08, beak_y + beak_w * 0.04),
    ], fill=top_beak)
    # lower mandible
    draw.polygon([
        (beak_x - beak_w * 0.02, beak_y + beak_w * 0.3),
        (beak_x + beak_w * 0.9, beak_y + beak_w * 0.18),
        (beak_x + beak_w * 0.1, beak_y + beak_w * 0.46),
    ], fill=bot_beak)

    # Music notes floating from beak (the "auto" singing bird for an audio app)
    note_col = (36, 28, 24, 255)
    def note(nx, ny, scale):
        head_r = W * 0.028 * scale
        ellipse(draw, nx, ny, head_r * 1.3, head_r, fill=note_col)
        stem_h = W * 0.11 * scale
        draw.line([(nx + head_r * 1.15, ny),
                   (nx + head_r * 1.15, ny - stem_h)],
                  fill=note_col, width=int(W * 0.012 * scale))
        draw.line([(nx + head_r * 1.15, ny - stem_h),
                   (nx + head_r * 1.15 + W * 0.045 * scale, ny - stem_h + W * 0.02 * scale)],
                  fill=note_col, width=int(W * 0.013 * scale))
    note(W * 0.80, W * 0.40, 1.1)
    note(W * 0.90, W * 0.30, 0.8)

    # Composite bird layer onto background
    out = bg.convert("RGBA")
    out = Image.alpha_composite(out, layer)

    # Apply rounded-square mask
    mask = rounded_mask(W, int(W * 0.22))
    rounded = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    rounded.paste(out, (0, 0), mask)

    # Subtle inner border highlight
    bd = ImageDraw.Draw(rounded)
    bd.rounded_rectangle([W*0.012, W*0.012, W-W*0.012, W-W*0.012],
                         radius=int(W * 0.205), outline=(255, 230, 180, 70),
                         width=int(W * 0.01))

    master = rounded.resize((S, S), Image.LANCZOS)

    # Export PNGs
    png_sizes = [16, 24, 32, 48, 64, 128, 256, 512, 1024]
    for sz in png_sizes:
        im = master.resize((sz, sz), Image.LANCZOS)
        im.save(os.path.join(OUT_DIR, f"icon_{sz}.png"))

    master.save(os.path.join(OUT_DIR, "appicon.png"))

    # Multi-resolution .ico
    ico_sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64),
                 (128, 128), (256, 256)]
    master.save(os.path.join(OUT_DIR, "appicon.ico"), format="ICO", sizes=ico_sizes)

    print("Wrote icons to", os.path.abspath(OUT_DIR))

if __name__ == "__main__":
    main()
