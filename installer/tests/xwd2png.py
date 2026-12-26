"""把 Xvfb 的帧缓冲文件（XWD，32 位像素）转成 PNG，并裁掉黑色的空白桌面。用法：xwd2png.py 输入 输出"""

import struct
import sys
import zlib


def read_xwd(path: str) -> tuple[int, int, list[bytes]]:
    with open(path, "rb") as handle:
        data = handle.read()
    head = struct.unpack(">25I", data[:100])
    size, width, height, stride, colors = head[0], head[4], head[5], head[12], head[19]
    if head[11] != 32:
        raise SystemExit("只支持 32 位像素")
    start = size + colors * 12
    rows = []
    for y in range(height):
        row = data[start + y * stride : start + y * stride + width * 4]
        rgb = bytearray(width * 3)
        rgb[0::3], rgb[1::3], rgb[2::3] = row[2::4], row[1::4], row[0::4]
        rows.append(bytes(rgb))
    return width, height, rows


def crop(width: int, rows: list[bytes]) -> tuple[int, list[bytes]]:
    used = [row for row in rows if any(row)]
    if not used:
        return width, rows
    left = min(len(row) - len(row.lstrip(b"\0")) for row in used) // 3
    right = max(len(row.rstrip(b"\0")) + 2 for row in used) // 3
    return right - left, [row[left * 3 : right * 3] for row in used]


def chunk(kind: bytes, body: bytes) -> bytes:
    return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))


def main() -> None:
    width, _, rows = read_xwd(sys.argv[1])
    width, rows = crop(width, rows)
    head = struct.pack(">IIBBBBB", width, len(rows), 8, 2, 0, 0, 0)
    pixels = zlib.compress(b"".join(b"\0" + row for row in rows))
    with open(sys.argv[2], "wb") as handle:
        handle.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", head) + chunk(b"IDAT", pixels) + chunk(b"IEND", b""))


if __name__ == "__main__":
    main()
