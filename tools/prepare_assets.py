import math
import os
import cv2
import numpy as np
from PIL import Image, ImageDraw

BASE_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC_PATH = os.path.join(BASE_DIR, "assets", "cat_original.png")
ASSETS_DIR = os.path.join(BASE_DIR, "assets")
PREVIEW_PATH = os.path.join(BASE_DIR, "dist", "expressions_preview.png")

PAD = 14


def smooth_outer_alpha(rgba_arr):
    """Apply subtle sub-pixel AA only to the hard 1-bit outer silhouette edge."""
    h, w, _ = rgba_arr.shape
    out = rgba_arr.copy()
    alpha = (out[:, :, 3] > 128).astype(np.uint8)

    # Slight 0.65px Gaussian feather on the outer alpha silhouette without shrinking the outline
    dist_in = cv2.distanceTransform(alpha, cv2.DIST_L2, 5)
    dist_out = cv2.distanceTransform(1 - alpha, cv2.DIST_L2, 5)
    signed = dist_in - dist_out  # >0 inside, <0 outside

    # Smooth transition across [-0.55, +0.65] px
    aa_alpha = np.clip((signed + 0.55) / 1.20, 0.0, 1.0)
    # Keep solid interior 100% opaque
    aa_alpha[signed >= 0.65] = 1.0
    aa_alpha[signed <= -0.55] = 0.0

    # Dilate RGB into the 1-px transparent fringe so bilinear filtering never samples black/zero RGB
    fg_mask = alpha > 0
    rgb = out[:, :, :3].copy()
    # Simple 3x3 nearest-foreground fill for pixels just outside boundary
    for _ in range(2):
        missing = (~fg_mask)
        if not np.any(missing):
            break
        # Dilate RGB via max/mean of opaque neighbors
        acc = np.zeros((h, w, 3), dtype=np.float32)
        cnt = np.zeros((h, w), dtype=np.float32)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                if dx == 0 and dy == 0:
                    continue
                sy0, sy1 = max(0, -dy), min(h, h - dy)
                sx0, sx1 = max(0, -dx), min(w, w - dx)
                ty0, ty1 = max(0, dy), min(h, h + dy)
                tx0, tx1 = max(0, dx), min(w, w + dx)
                m = fg_mask[sy0:sy1, sx0:sx1]
                acc[ty0:ty1, tx0:tx1][m] += rgb[sy0:sy1, sx0:sx1][m]
                cnt[ty0:ty1, tx0:tx1][m] += 1.0
        fill = missing & (cnt > 0)
        rgb[fill] = np.clip(acc[fill] / cnt[fill, None], 0, 255).astype(np.uint8)
        fg_mask = fg_mask | fill

    out[:, :, :3] = rgb
    out[:, :, 3] = np.round(aa_alpha * 255.0).astype(np.uint8)
    return out


def draw_thick_polyline(canvas_rgba, pts, thickness, color=(12, 12, 12, 255)):
    """Draw supersampled (4x) smooth hand-drawn round-capped strokes onto RGBA array."""
    h, w, _ = canvas_rgba.shape
    scale = 4
    layer = Image.new("RGBA", (w * scale, h * scale), (0, 0, 0, 0))
    draw = ImageDraw.Draw(layer)
    s_pts = [(p[0] * scale, p[1] * scale) for p in pts]
    r = thickness * scale * 0.5
    width_px = max(1, int(round(thickness * scale)))
    if len(s_pts) >= 2:
        draw.line(s_pts, fill=color, width=width_px, joint="curve")
    for x, y in s_pts:
        draw.ellipse((x - r, y - r, x + r, y + r), fill=color)
    down = layer.resize((w, h), Image.Resampling.LANCZOS)
    base = Image.fromarray(canvas_rgba, "RGBA")
    comp = Image.alpha_composite(base, down)
    return np.array(comp)


def erase_eyes(rgba_arr, eye_boxes):
    """Replace the two small dot eyes with pure opaque white."""
    out = rgba_arr.copy()
    for (x, y, bw, bh) in eye_boxes:
        pad = 3
        y0, y1 = max(0, y - pad), min(out.shape[0], y + bh + pad)
        x0, x1 = max(0, x - pad), min(out.shape[1], x + bw + pad)
        out[y0:y1, x0:x1, :3] = 255
        out[y0:y1, x0:x1, 3] = 255
    return out


def make_expression_variants():
    orig = Image.open(SRC_PATH).convert("RGBA")
    w, h = orig.size
    padded = Image.new("RGBA", (w + PAD * 2, h + PAD * 2), (0, 0, 0, 0))
    padded.paste(orig, (PAD, PAD))
    base_arr = smooth_outer_alpha(np.array(padded))

    # Locate the two dot eyes in padded coordinates
    dark = ((base_arr[:, :, 3] > 128) & (base_arr[:, :, 0] < 100)).astype(np.uint8)
    num, labels, stats, centroids = cv2.connectedComponentsWithStats(dark)
    eyes = []
    for i in range(1, num):
        area = stats[i, cv2.CC_STAT_AREA]
        if 30 <= area <= 400:
            eyes.append((
                float(centroids[i][0]),
                float(centroids[i][1]),
                (int(stats[i, 0]), int(stats[i, 1]), int(stats[i, 2]), int(stats[i, 3]))
            ))
    eyes.sort(key=lambda e: e[0])
    assert len(eyes) == 2, f"Expected 2 dot eyes, found {len(eyes)}"

    (lx, ly, lbox), (rx, ry, rbox) = eyes
    # Check horizontal white clearance around right eye so strokes stay cleanly inside the face
    row_r = base_arr[int(round(ry)), :, 0]
    right_wall = int(round(rx))
    while right_wall < base_arr.shape[1] - 1 and row_r[right_wall + 1] > 120:
        right_wall += 1
    r_clearance = right_wall - rx
    print(f"Left eye: ({lx:.1f},{ly:.1f}), Right eye: ({rx:.1f},{ry:.1f}), right clearance: {r_clearance:.1f}px")

    # Face slight tilt angle
    tilt = math.atan2(ry - ly, rx - lx)
    ct, st = math.cos(tilt), math.sin(tilt)

    def rot_pts(cx, cy, local_pts):
        return [(cx + px * ct - py * st, cy + px * st + py * ct) for (px, py) in local_pts]

    # Slightly pull right-eye expression center inward by 3px so cute wide arcs never touch the right cheek outline
    rx_adj = rx - min(4.0, max(0.0, 16.0 - r_clearance))

    # Save idle (exact original + smooth padded alpha)
    Image.fromarray(base_arr, "RGBA").save(os.path.join(ASSETS_DIR, "cat_idle.png"))

    blank = erase_eyes(base_arr, [lbox, rbox])

    # 1. Blink: cute gentle horizontal dashes (-  -)
    blink = blank.copy()
    dash_l = rot_pts(lx, ly + 1.0, [(-11, 1.5), (0, -0.8), (11, 1.5)])
    dash_r = rot_pts(rx_adj, ry + 1.0, [(-10, 1.5), (0, -0.8), (10, 1.5)])
    blink = draw_thick_polyline(blink, dash_l, 7.0)
    blink = draw_thick_polyline(blink, dash_r, 7.0)
    Image.fromarray(blink, "RGBA").save(os.path.join(ASSETS_DIR, "cat_blink.png"))

    # 2. Happy: cute curved upward squinting arcs (^  ^)
    happy = blank.copy()
    arc_l = rot_pts(lx, ly + 2.0, [(-12, 4.5), (-5, -3.5), (0, -5.5), (5, -3.5), (12, 4.5)])
    arc_r = rot_pts(rx_adj, ry + 2.0, [(-11, 4.5), (-4.5, -3.5), (0, -5.5), (4.5, -3.5), (11, 4.5)])
    happy = draw_thick_polyline(happy, arc_l, 7.2)
    happy = draw_thick_polyline(happy, arc_r, 7.2)
    Image.fromarray(happy, "RGBA").save(os.path.join(ASSETS_DIR, "cat_happy.png"))

    # 3. Dizzy / Squished: cute flustered (>  <)
    dizzy = blank.copy()
    gt_l = rot_pts(lx, ly, [(-10, -7.5), (8, 0.0), (-10, 7.5)])
    lt_r = rot_pts(rx_adj, ry, [(9, -7.5), (-8, 0.0), (9, 7.5)])
    dizzy = draw_thick_polyline(dizzy, gt_l, 7.0)
    dizzy = draw_thick_polyline(dizzy, lt_r, 7.0)
    Image.fromarray(dizzy, "RGBA").save(os.path.join(ASSETS_DIR, "cat_dizzy.png"))

    # 4. Sleep: cozy downward curved closed eyes (u  u)
    sleep = blank.copy()
    u_l = rot_pts(lx, ly - 1.0, [(-11, -2.5), (-5, 3.5), (0, 5.0), (5, 3.5), (11, -2.5)])
    u_r = rot_pts(rx_adj, ry - 1.0, [(-10, -2.5), (-4.5, 3.5), (0, 5.0), (4.5, 3.5), (10, -2.5)])
    sleep = draw_thick_polyline(sleep, u_l, 6.8)
    sleep = draw_thick_polyline(sleep, u_r, 6.8)
    Image.fromarray(sleep, "RGBA").save(os.path.join(ASSETS_DIR, "cat_sleep.png"))

    # 5. Surprised: cute wide hollow circles (o  o)
    surprised = blank.copy()
    def circle_pts(cx, cy, radius, n=20):
        return [(cx + radius * math.cos(2 * math.pi * k / n), cy + radius * math.sin(2 * math.pi * k / n)) for k in range(n + 1)]
    surprised = draw_thick_polyline(surprised, circle_pts(lx, ly, 8.2), 5.6)
    surprised = draw_thick_polyline(surprised, circle_pts(rx_adj, ry, 7.8), 5.6)
    Image.fromarray(surprised, "RGBA").save(os.path.join(ASSETS_DIR, "cat_surprised.png"))

    # 6. Tray & EXE icon (.ico)
    side = max(base_arr.shape[0], base_arr.shape[1]) + 16
    sq = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    idle_img = Image.fromarray(base_arr, "RGBA")
    sq.paste(idle_img, ((side - idle_img.width) // 2, (side - idle_img.height) // 2))
    ico_path = os.path.join(ASSETS_DIR, "tray_icon.ico")
    sq.save(ico_path, format="ICO", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])

    # 7. Save contact sheet preview to verify visually
    os.makedirs(os.path.dirname(PREVIEW_PATH), exist_ok=True)
    names = [
        ("idle", base_arr),
        ("blink", blink),
        ("happy", happy),
        ("dizzy", dizzy),
        ("sleep", sleep),
        ("surprised", surprised),
    ]
    cw, ch = 220, 210
    sheet = Image.new("RGBA", (cw * 3, ch * 2), (242, 245, 250, 255))
    draw = ImageDraw.Draw(sheet)
    for idx, (label, arr) in enumerate(names):
        col, row = idx % 3, idx // 3
        thumb = Image.fromarray(arr, "RGBA").resize((190, int(190 * arr.shape[0] / arr.shape[1])), Image.Resampling.LANCZOS)
        ox = col * cw + (cw - thumb.width) // 2
        oy = row * ch + (ch - thumb.height) // 2 + 8
        sheet.paste(thumb, (ox, oy), thumb)
        draw.text((col * cw + 12, row * ch + 6), label, fill=(40, 40, 60, 255))
    sheet.save(PREVIEW_PATH)

    # Print normalized cheek UV coordinates for dynamic blush rendering
    pw, ph = base_arr.shape[1], base_arr.shape[0]
    print(f"Padded size: {pw} x {ph}")
    print(f"Left eye UV: ({lx/pw:.4f}, {ly/ph:.4f}), Right eye UV: ({rx/pw:.4f}, {ry/ph:.4f})")
    print(f"Suggested left cheek blush UV: ({(lx - 14)/pw:.4f}, {(ly + 36)/ph:.4f})")
    print(f"Suggested right cheek blush UV: ({(rx_adj + 2)/pw:.4f}, {(ry + 36)/ph:.4f})")
    print("All assets generated successfully!")


if __name__ == "__main__":
    make_expression_variants()
