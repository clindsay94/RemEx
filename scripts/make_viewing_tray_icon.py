"""Builds remex.desktop/Assets/icon-viewing.png, the tray icon shown while a phone views the screen,
and icon-peeking.png, the quieter one shown while a phone only peeks at it.

RemEx-vvzv5. It is icon.png with a filled red dot in the bottom-right corner inside a white ring,
so it reads at 16 px on both light and dark taskbars. The bottom-right corner is this badge's; the
other corners stay free for later, quieter badges. RemEx-xxz5f took the top-right for the peek dot.

Standard library only (zlib + struct), so it runs the same on Windows and CachyOS:
    uv run python scripts/make_viewing_tray_icon.py
Re-run it whenever icon.png changes, and commit both files.
"""
from __future__ import annotations

import struct
import sys
import zlib
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
SOURCE = REPO / "remex.desktop" / "Assets" / "icon.png"
TARGET = REPO / "remex.desktop" / "Assets" / "icon-viewing.png"

DOT_RGB = (0xE5, 0x48, 0x4D)
RING_RGB = (0xFF, 0xFF, 0xFF)
DOT_DIAMETER = 0.46   # of the icon's width, ring included
RING_WIDTH = 0.07     # of the icon's width
SUPERSAMPLE = 4

# A live peek (RemEx-xxz5f) is a glance, not a stream: smaller, muted, top-right.
PEEK_TARGET = REPO / "remex.desktop" / "Assets" / "icon-peeking.png"
PEEK_DOT_RGB = (0x8A, 0x94, 0xA6)
PEEK_DOT_DIAMETER = 0.34
PEEK_RING_WIDTH = 0.06


def read_png(path: Path) -> tuple[int, int, list[bytearray]]:
    data = path.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError(f"{path} is not a PNG")
    pos, idat, header = 8, bytearray(), None
    palette, transparency = None, None
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + length]
        pos += 12 + length
        if kind == b"IHDR":
            header = struct.unpack(">IIBBBBB", body)
        elif kind == b"PLTE":
            palette = [tuple(body[i:i + 3]) for i in range(0, len(body), 3)]
        elif kind == b"tRNS":
            transparency = body
        elif kind == b"IDAT":
            idat += body
        elif kind == b"IEND":
            break
    if header is None:
        raise ValueError("PNG has no IHDR")
    width, height, depth, color, _, _, interlace = header
    if depth != 8 or interlace != 0 or color not in (2, 3, 6):
        raise ValueError(f"unsupported PNG: depth={depth} color={color} interlace={interlace}")
    channels = {2: 3, 3: 1, 6: 4}[color]
    stride = width * channels
    raw = zlib.decompress(bytes(idat))
    rows, prev = [], bytearray(stride)
    for y in range(height):
        start = y * (stride + 1)
        kind, line = raw[start], bytearray(raw[start + 1:start + 1 + stride])
        for i in range(stride):
            left = line[i - channels] if i >= channels else 0
            up = prev[i]
            upleft = prev[i - channels] if i >= channels else 0
            if kind == 1:
                line[i] = (line[i] + left) & 0xFF
            elif kind == 2:
                line[i] = (line[i] + up) & 0xFF
            elif kind == 3:
                line[i] = (line[i] + ((left + up) >> 1)) & 0xFF
            elif kind == 4:
                p = left + up - upleft
                pa, pb, pc = abs(p - left), abs(p - up), abs(p - upleft)
                pred = left if pa <= pb and pa <= pc else up if pb <= pc else upleft
                line[i] = (line[i] + pred) & 0xFF
        prev = line
        rgba = bytearray(width * 4)
        for x in range(width):
            if color == 6:
                rgba[x * 4:x * 4 + 4] = line[x * 4:x * 4 + 4]
            elif color == 2:
                rgba[x * 4:x * 4 + 3] = line[x * 3:x * 3 + 3]
                rgba[x * 4 + 3] = 255
            else:
                index = line[x]
                rgba[x * 4:x * 4 + 3] = bytes(palette[index])
                rgba[x * 4 + 3] = transparency[index] if transparency and index < len(transparency) else 255
        rows.append(rgba)
    return width, height, rows


def write_png(path: Path, width: int, height: int, rows: list[bytearray]) -> None:
    def chunk(kind: bytes, body: bytes) -> bytes:
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF)

    raw = b"".join(b"\x00" + bytes(row) for row in rows)
    png = (b"\x89PNG\r\n\x1a\n"
           + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
           + chunk(b"IDAT", zlib.compress(raw, 9))
           + chunk(b"IEND", b""))
    path.write_bytes(png)


def blend(dst: bytearray, x: int, rgb: tuple[int, int, int], alpha: float) -> None:
    if alpha <= 0:
        return
    i = x * 4
    da = dst[i + 3] / 255
    out_a = alpha + da * (1 - alpha)
    for c in range(3):
        src, old = rgb[c], dst[i + c]
        dst[i + c] = round((src * alpha + old * da * (1 - alpha)) / out_a) if out_a else 0
    dst[i + 3] = round(out_a * 255)


def badge(width: int, height: int, rows: list[bytearray], *, top: bool, diameter: float,
          ring_width: float, dot_rgb: tuple[int, int, int]) -> None:
    size = min(width, height)
    outer = size * diameter / 2
    inner = outer - size * ring_width
    cx, cy = width - outer, (outer if top else height - outer)
    for y in range(height):
        for x in range(width):
            ring = dot = 0
            for sy in range(SUPERSAMPLE):
                for sx in range(SUPERSAMPLE):
                    px = x + (sx + 0.5) / SUPERSAMPLE - cx
                    py = y + (sy + 0.5) / SUPERSAMPLE - cy
                    d2 = px * px + py * py
                    if d2 <= inner * inner:
                        dot += 1
                    elif d2 <= outer * outer:
                        ring += 1
            samples = SUPERSAMPLE * SUPERSAMPLE
            blend(rows[y], x, RING_RGB, (ring + dot) / samples)
            blend(rows[y], x, dot_rgb, dot / samples)


def main() -> int:
    width, height, rows = read_png(SOURCE)
    badge(width, height, rows, top=False, diameter=DOT_DIAMETER, ring_width=RING_WIDTH, dot_rgb=DOT_RGB)
    write_png(TARGET, width, height, rows)
    print(f"Wrote {TARGET.relative_to(REPO)} ({width}x{height}).")

    width, height, rows = read_png(SOURCE)
    badge(width, height, rows, top=True, diameter=PEEK_DOT_DIAMETER, ring_width=PEEK_RING_WIDTH,
          dot_rgb=PEEK_DOT_RGB)
    write_png(PEEK_TARGET, width, height, rows)
    print(f"Wrote {PEEK_TARGET.relative_to(REPO)} ({width}x{height}). Commit both alongside icon.png.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
