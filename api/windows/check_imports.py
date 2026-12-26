"""离线包里每个 .exe / .dll / .pyd 引入的系统函数，支持的最低系统（Windows Server 2012 R2 / 8.1）上都要有。

两份依据：
- system-imports.txt：函数名，逐个对照 2012 R2 的系统文件生成（--reference）。
- Universal CRT：2012 R2 不带，由离线包自带；引入的函数要在包里 ucrtbase.dll / api-ms-win-crt-*.dll 的导出表里。
  这些文件是微软的可再发行组件（支持到更早的系统），它们自己引入什么不检查。
包里自带的其他 DLL 不算系统函数。运行时用 GetProcAddress 查找的函数不在检查范围。
只用标准库；不载入也不运行被检查的文件。

用法：
  check_imports.py <离线包目录> [--no-ucrt]          检查；--no-ucrt 用于没带 Universal CRT 的试生成包。
  check_imports.py <离线包目录> --reference <目录>   按目录里的 2012 R2 系统文件重新生成 system-imports.txt。
"""

from __future__ import annotations

import re
import struct
import sys
import textwrap
from collections.abc import Iterator
from pathlib import Path

ALLOWED = Path(__file__).with_name("system-imports.txt")
SUFFIXES = {".exe", ".dll", ".pyd"}
_UCRT = re.compile(r"ucrtbase\.dll|api-ms-win-crt-[a-z0-9-]+\.dll")
_EXPORT_DIR, _IMPORT_DIR, _DELAY_DIR = 0, 1, 13
_ORDINAL = 1 << 63
_HEADER = """# 离线包引入的系统函数：DLL 名，后接函数名或 #序号。逐个对照过 Windows Server 2012 R2（内部版本 9600）的系统文件。
# 只列离线包用到的；Universal CRT 的函数不在这里（由包里自带的文件提供）。不要手工增删，重新生成：
# python check_imports.py <离线包目录> --reference <放 2012 R2 系统文件的目录>
"""


class Pe:
    """64 位 PE 文件的引入表和导出表。"""

    def __init__(self, data: bytes) -> None:
        self.data = data
        head = self._u32(0x3C)
        if data[:2] != b"MZ" or data[head : head + 4] != b"PE\0\0":
            raise ValueError("不是 PE 文件")
        count, size = self._u16(head + 6), self._u16(head + 20)
        optional = head + 24
        if self._u16(optional) != 0x20B:
            raise ValueError("不是 64 位程序")
        self._dirs = optional + 112
        table = optional + size
        self._sections = [struct.unpack_from("<4I", data, table + 40 * i + 8) for i in range(count)]

    def _u16(self, at: int) -> int:
        return struct.unpack_from("<H", self.data, at)[0]

    def _u32(self, at: int) -> int:
        return struct.unpack_from("<I", self.data, at)[0]

    def _offset(self, rva: int) -> int:
        for virtual, start, raw, pointer in self._sections:
            if start <= rva < start + max(virtual, raw):
                return rva - start + pointer
        raise ValueError("引入表或导出表的位置不对")

    def _text(self, rva: int) -> str:
        at = self._offset(rva)
        return self.data[at : self.data.index(b"\0", at)].decode("ascii")

    def _thunks(self, rva: int) -> Iterator[str]:
        at = self._offset(rva)
        while value := struct.unpack_from("<Q", self.data, at)[0]:
            yield f"#{value & 0xFFFF}" if value & _ORDINAL else self._text((value & 0x7FFFFFFF) + 2)
            at += 8

    def _descriptors(self, index: int, size: int, name_at: int, thunk_at: int) -> Iterator[tuple[str, str]]:
        rva = self._u32(self._dirs + 8 * index)
        if rva == 0:
            return
        at = self._offset(rva)
        while name := self._u32(at + name_at):
            thunk = self._u32(at + thunk_at) or self._u32(at + 16)
            for function in self._thunks(thunk):
                yield self._text(name).lower(), function
            at += size

    def imports(self) -> Iterator[tuple[str, str]]:
        """（DLL 小写名，函数名或 #序号），含延迟载入的。"""
        yield from self._descriptors(_IMPORT_DIR, 20, 12, 0)
        yield from self._descriptors(_DELAY_DIR, 32, 4, 16)

    def exports(self) -> set[str]:
        """导出的函数名和 #序号。"""
        rva = self._u32(self._dirs + 8 * _EXPORT_DIR)
        if rva == 0:
            return set()
        base, functions, names, function_table, name_table = struct.unpack_from("<5I", self.data, self._offset(rva) + 16)
        found = set()
        if functions:
            at = self._offset(function_table)
            found = {f"#{base + i}" for i in range(functions) if self._u32(at + 4 * i)}
        if names:
            at = self._offset(name_table)
            found.update(self._text(self._u32(at + 4 * i)) for i in range(names))
        return found


def _read(path: Path, name: str, table: str) -> list[tuple[str, str]] | set[str]:
    try:
        pe = Pe(path.read_bytes())
        return list(pe.imports()) if table == "imports" else pe.exports()
    except (ValueError, struct.error) as exc:
        raise ValueError(f"{name}：{exc}") from exc


def _programs(root: Path) -> list[Path]:
    files = sorted(path for path in root.rglob("*") if path.suffix.lower() in SUFFIXES)
    if not files:
        raise ValueError(f"{root} 下没有程序文件")
    return files


def system_imports(root: Path) -> dict[tuple[str, str], str]:
    """离线包引入、但不由包里程序提供的函数（含 Universal CRT 的） -> 第一个用到它的文件。"""
    files = [path for path in _programs(root) if not _UCRT.fullmatch(path.name.lower())]
    bundled = {path.name.lower() for path in files}
    found: dict[tuple[str, str], str] = {}
    for path in files:
        name = path.relative_to(root).as_posix()
        for dll, function in _read(path, name, "imports"):
            if dll not in bundled:
                found.setdefault((dll, function), name)
    return found


def ucrt_exports(root: Path) -> set[tuple[str, str]]:
    """离线包自带的 Universal CRT 提供的（DLL，函数）。"""
    found: set[tuple[str, str]] = set()
    for path in _programs(root):
        dll = path.name.lower()
        if _UCRT.fullmatch(dll):
            found.update((dll, function) for function in _read(path, dll, "exports"))
    return found


def read_allowed(text: str) -> set[tuple[str, str]]:
    """每行「DLL 函数 函数 ...」；# 开头是注释（序号写成 #12，不在行首）。"""
    allowed: set[tuple[str, str]] = set()
    for line in text.splitlines():
        parts = line.split()
        if parts and not parts[0].startswith("#"):
            allowed.update((parts[0].lower(), function) for function in parts[1:])
    return allowed


def reference_text(keys: list[tuple[str, str]]) -> str:
    lines = []
    for dll in sorted({key[0] for key in keys}):
        functions = " ".join(sorted(function for name, function in keys if name == dll))
        wrapped = textwrap.wrap(functions, width=150 - len(dll), break_long_words=False, break_on_hyphens=False)
        lines.extend(f"{dll} {part}" for part in wrapped)
    return _HEADER + "\n".join(lines) + "\n"


def _missing_in(folder: Path, keys: list[tuple[str, str]]) -> list[tuple[str, str]]:
    """keys 里在目录的系统文件中找不到的。"""
    files = {path.name.lower(): path for path in folder.iterdir() if path.is_file()}
    exports = {dll: _read(files[dll], dll, "exports") for dll in {key[0] for key in keys} if dll in files}
    return [(dll, function) for dll, function in keys if function not in exports.get(dll, ())]


def make_reference(root: Path, folder: Path) -> int:
    keys = sorted(key for key in system_imports(root) if not _UCRT.fullmatch(key[0]))
    missing = _missing_in(folder, keys)
    for dll, function in missing:
        print(f"参照系统里没有：{dll} {function}", file=sys.stderr)
    if missing:
        return 1
    ALLOWED.write_text(reference_text(keys), encoding="utf-8", newline="\n")
    print(f"已写 {ALLOWED.name}：{len(keys)} 个函数")
    return 0


def check(root: Path, with_ucrt: bool) -> int:
    found = system_imports(root)
    allowed = read_allowed(ALLOWED.read_text(encoding="utf-8"))
    crt = ucrt_exports(root) if with_ucrt else set()
    fresh = []
    for key, user in sorted(found.items()):
        if not _UCRT.fullmatch(key[0]):
            if key not in allowed:
                fresh.append(f"2012 R2 上没有核对过的系统函数：{key[0]} {key[1]}（{user}）")
        elif with_ucrt and key not in crt:
            fresh.append(f"离线包的 Universal CRT 没有提供：{key[0]} {key[1]}（{user}）")
    for line in fresh:
        print(line, file=sys.stderr)
    print(f"系统函数 {len(found)} 个，不满足 {len(fresh)} 个")
    return 1 if fresh else 0


def main(argv: list[str]) -> int:
    root, options = Path(argv[0]), argv[1:]
    if options[:1] == ["--reference"]:
        return make_reference(root, Path(options[1]))
    return check(root, "--no-ucrt" not in options)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
