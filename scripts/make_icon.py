"""Writes the Good flow tab icon (64x64 RGBA PNG): three bars, stdlib only."""
import struct, sys, zlib

W = H = 64
bars = [  # (y0, y1, length, rgb) - store / consume / supply colours used in the tab
    (10, 22, 54, (220, 178, 76)),
    (26, 38, 36, (209, 92, 76)),
    (42, 54, 46, (117, 178, 87)),
]
rows = []
for y in range(H):
    row = bytearray([0])
    for x in range(W):
        px = (0, 0, 0, 0)
        for y0, y1, length, rgb in bars:
            if y0 <= y < y1 and 5 <= x < 5 + length:
                px = rgb + (255,)
        row += bytes(px)
    rows.append(bytes(row))

def chunk(tag, data):
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", W, H, 8, 6, 0, 0, 0)) \
    + chunk(b"IDAT", zlib.compress(b"".join(rows), 9)) + chunk(b"IEND", b"")
open(sys.argv[1], "wb").write(png)
