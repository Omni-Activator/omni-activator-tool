"""One-time asset conversion: cut the white background out of bundled device images.

The bundled device mockups (iphone4s.png, iphonex.jpg, ...) carry an opaque
white backdrop that renders as a white rounded box inside the dark device
panel. This script converts each of them into a PNG with a real alpha channel
(*-cutout.png) written next to the original. Originals are never modified.

How the background is removed:
  1. Flood fill from every image border pixel: connected near-white pixels
     (per-channel distance from white <= tolerance) become transparent.
     Screen content and highlights inside the device are NOT connected to the
     border, so they stay opaque.
  2. The foreground alpha mask is eroded by 1 px (MinFilter 3x3) and softly
     feathered (Gaussian blur 0.75 px) to avoid a white halo on dark themes.
  3. A verification composite over the app's dark panel colour (#11151F) is
     written to a temp folder for visual inspection, plus a simple halo metric
     (bright, nearly-opaque pixels adjacent to transparency).

Images that already have a real alpha channel are copied verbatim to the
-cutout name (background removal is skipped for them) and reported.

Requires Pillow. Usage:
    python make-device-cutouts.py [--out-dir DIR] [--verify-dir DIR]
"""

from __future__ import annotations

import argparse
import shutil
import sys
from collections import deque
from pathlib import Path

from PIL import Image, ImageFilter

# Per-channel tolerance below 255 for a pixel to count as "near white".
# Chosen from measured border noise: iphone4s is pure 255 white, iphonex.jpg
# is a clean 250 grey-white (JPEG), so small tolerances are safe.
TOLERANCES = {
    "iphone4s": 12,
    "iphonex": 20,
}

# Dark panel colour used behind the preview in DeviceVisualizer.xaml.
VERIFY_BACKGROUND = (0x11, 0x15, 0x1F)

SUFFIX = "-cutout"
HERE = Path(__file__).resolve().parent


def has_real_alpha(img: Image.Image) -> bool:
    """True when the image has an alpha channel that is actually used."""
    if "A" not in img.getbands():
        return False
    alpha = img.getchannel("A")
    lo, hi = alpha.getextrema()
    return lo < 255


def flood_background_white(img: Image.Image, tolerance: int) -> Image.Image:
    """Return an L-mode alpha mask (255 = keep, 0 = background).

    Background = pixels connected to the image border whose channels are all
    within `tolerance` of white. Pure flood fill, no global colour replace.
    """
    rgb = img.convert("RGB")
    width, height = rgb.size
    pixels = rgb.load()

    limit = 255 - tolerance
    visited = bytearray(width * height)  # 1 = background
    queue: deque[tuple[int, int]] = deque()

    def near_white(x: int, y: int) -> bool:
        r, g, b = pixels[x, y]
        return r >= limit and g >= limit and b >= limit

    # Seed with every border pixel that is near white (covers non-contiguous
    # background edges, e.g. the device touching one border).
    for x in range(width):
        for y in (0, height - 1):
            if not visited[y * width + x] and near_white(x, y):
                visited[y * width + x] = 1
                queue.append((x, y))
    for y in range(height):
        for x in (0, width - 1):
            if not visited[y * width + x] and near_white(x, y):
                visited[y * width + x] = 1
                queue.append((x, y))

    while queue:
        x, y = queue.popleft()
        for nx, ny in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
            if 0 <= nx < width and 0 <= ny < height:
                idx = ny * width + nx
                if not visited[idx] and near_white(nx, ny):
                    visited[idx] = 1
                    queue.append((nx, ny))

    mask = Image.new("L", (width, height), 0)
    mask.putdata([0 if flag else 255 for flag in visited])
    return mask


def soften_edge(mask: Image.Image) -> Image.Image:
    """Erode the opaque region by 1 px, then feather the alpha edge."""
    eroded = mask.filter(ImageFilter.MinFilter(3))
    return eroded.filter(ImageFilter.GaussianBlur(0.75))


def halo_metric(img: Image.Image) -> int:
    """Count bright, nearly-opaque pixels adjacent to transparent pixels.

    A healthy cut-out has a low count: the outline is dark, not white.
    """
    rgba = img.convert("RGBA")
    width, height = rgba.size
    px = rgba.load()
    bright = 0
    for y in range(height):
        for x in range(width):
            r, g, b, a = px[x, y]
            if a < 220 or min(r, g, b) < 240:
                continue
            for nx, ny in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
                if 0 <= nx < width and 0 <= ny < height and px[nx, ny][3] < 128:
                    bright += 1
                    break
    return bright


def composite_on(img: Image.Image, background: tuple[int, int, int]) -> Image.Image:
    base = Image.new("RGB", img.size, background)
    base.paste(img, mask=img.getchannel("A"))
    return base


def process(source: Path, out_dir: Path, verify_dir: Path) -> str:
    stem = source.stem
    output = out_dir / f"{stem}{SUFFIX}.png"
    tolerance = TOLERANCES.get(stem.lower(), 16)

    with Image.open(source) as img:
        if has_real_alpha(img):
            # Already cut out (real alpha channel): copy verbatim, no processing.
            shutil.copyfile(source, output)
            return (
                f"[skip] {source.name}: already has a real alpha channel "
                f"({img.mode}, {img.size[0]}x{img.size[1]}); copied verbatim to {output.name}"
            )

        mask = flood_background_white(img, tolerance)
        transparent = mask.histogram()[0] if hasattr(mask, "histogram") else 0
        total = mask.size[0] * mask.size[1]
        alpha = soften_edge(mask)
        cutout = img.convert("RGB").convert("RGBA")
        cutout.putalpha(alpha)
        cutout.save(output, "PNG")

    bright = halo_metric(Image.open(output))
    composite_on(Image.open(output), VERIFY_BACKGROUND).save(
        verify_dir / f"{stem}{SUFFIX}-on-dark.png", "PNG"
    )
    return (
        f"[done] {source.name} -> {output.name}: tolerance={tolerance} per channel, "
        f"background={100.0 * transparent / total:.1f}% of pixels removed, "
        f"1px erode + 0.75px feather, bright-edge(halo) pixels={bright}"
        + ("  <-- check visually, may be imperfect" if bright > 400 else "")
    )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--out-dir", type=Path, default=HERE,
                        help="where to write the -cutout files (default: next to the originals)")
    parser.add_argument("--verify-dir", type=Path,
                        default=Path(__import__("tempfile").gettempdir()) / "opencode" / "cutout-verify",
                        help="where to write dark-theme verification composites")
    args = parser.parse_args()

    args.verify_dir.mkdir(parents=True, exist_ok=True)
    sources = [
        HERE / "iphone4s.png",
        HERE / "iphone7.png",
        HERE / "iphone8.png",
        HERE / "iphonex.jpg",
    ]
    missing = [s for s in sources if not s.exists()]
    for name in missing:
        print(f"[error] missing bundled image: {name}")
    if missing:
        return 1

    for source in sources:
        print(process(source, args.out_dir, args.verify_dir))
    print(f"verify composites: {args.verify_dir}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
