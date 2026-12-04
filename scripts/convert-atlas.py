"""Lossless container conversion of the original Luma atlas (WebP -> PNG).

The desktop app embeds a PNG because a WebP codec is not guaranteed on a clean
Windows install. No pixel is edited: the script decodes the original WebP,
writes RGBA PNG, decodes the PNG again and asserts byte-identical RGBA data.
"""
import hashlib
import sys
from pathlib import Path

from PIL import Image

root = Path(__file__).resolve().parents[1]
src = root / "assets" / "luma-pet" / "spritesheet.webp"
dst = root / "src" / "Luma" / "Assets" / "luma-atlas.png"
EXPECTED = "3968af492f7be6cb2c8c1b62d7b81544311af29aeaf2b2a79358594cc39cda81"

digest = hashlib.sha256(src.read_bytes()).hexdigest()
if digest != EXPECTED:
    sys.exit(f"Unexpected source atlas hash {digest}")

with Image.open(src) as image:
    rgba = image.convert("RGBA")
    if rgba.size != (1536, 2288):
        sys.exit(f"Unexpected atlas size {rgba.size}")
    original = rgba.tobytes()
    dst.parent.mkdir(parents=True, exist_ok=True)
    rgba.save(dst, format="PNG", optimize=True)

with Image.open(dst) as check:
    if check.convert("RGBA").tobytes() != original:
        sys.exit("PNG pixels differ from the original atlas")

print(f"source sha256 {digest}")
print(f"png sha256    {hashlib.sha256(dst.read_bytes()).hexdigest()}")
print(f"pixels identical: {len(original)} bytes RGBA")
