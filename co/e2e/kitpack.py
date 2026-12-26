"""把桥源码打成一个 zip，回归只上传这一份。source_hash 是同一批文件的 SHA-256，用来判断服务器上的桥是否已是这份源码。"""

from __future__ import annotations

import hashlib
import zipfile
from collections.abc import Callable
from pathlib import Path


def _src_files(target: Path, arc: str) -> list[tuple[Path, str]]:
    found = sorted(target.glob("*.cs"))
    if not found:
        raise RuntimeError("src 下没有 .cs")
    return [(path, f"{arc}/{path.name}") for path in found]


def _private_files(target: Path, arc: str) -> list[tuple[Path, str]]:
    return [(path, f"{arc}/{path.name}") for path in sorted(target.glob("*.cs"))]


def _sql_root(target: Path, arc: str) -> list[tuple[Path, str]]:
    del arc
    return sql_files(target.parent)


def _res_root(target: Path, arc: str) -> list[tuple[Path, str]]:
    del arc
    return res_files(target.parent)


def _single_file(target: Path, arc: str) -> list[tuple[Path, str]]:
    return [(target, arc)]


# 桥套件的仓库内根路径与收集规则（单处维护：KIT_ROOTS 与 kit_files 同源，release 脏工作区检查共用 KIT_ROOTS）。
_KIT_SPECS: tuple[tuple[str, Callable[[Path, str], list[tuple[Path, str]]]], ...] = (
    ("co/bridge/src", _src_files),
    ("/".join(("co", "bridge", "private")), _private_files),  # 可选的附加源码目录
    ("co/bridge/sql", _sql_root),
    ("co/bridge/res", _res_root),
    ("co/bridge/build.ps1", _single_file),
    ("co/bridge/u8co-bridge.exe.config", _single_file),
    ("co/SafePath.ps1", _single_file),
    ("co/Version.ps1", _single_file),  # build.ps1 经它读 VERSION，写进程序的版本属性
    ("VERSION", _single_file),
)
KIT_ROOTS: tuple[str, ...] = tuple(rel for rel, _ in _KIT_SPECS)


def repo_root() -> Path:
    return Path(__file__).resolve().parents[2]


def kit_files(root: Path) -> list[tuple[Path, str]]:
    """[(本机路径, 压缩包内路径)]，按压缩包内路径排好。由 KIT_ROOTS 单表驱动。"""
    items: list[tuple[Path, str]] = []
    for rel, collect in _KIT_SPECS:
        items.extend(collect(root / rel, rel.removeprefix("co/")))
    items.sort(key=lambda item: item[1])
    return items


def sql_files(bridge: Path) -> list[tuple[Path, str]]:
    """bridge/sql 下的 .sql（build.ps1 把它们嵌进 exe）。压缩包内路径是 bridge/ 加相对路径，用 /。没有 sql 目录时为空。
    只认一层模块目录 sql/<模块>/*.sql（扩展名小写），与 build.ps1、remote/kit-extract.ps1 同一规则；别处的 .sql 直接报错。"""
    folder = bridge / "sql"
    if not folder.is_dir():
        return []
    found = []
    for path in folder.rglob("*"):
        if not path.is_file() or path.suffix.lower() != ".sql":
            continue
        rel = path.relative_to(bridge)
        if len(rel.parts) != 3 or path.suffix != ".sql":
            raise RuntimeError(
                "sql 脚本只能放在 sql/<模块>/ 下、扩展名小写 .sql：" + rel.as_posix()
            )
        found.append((path, "bridge/" + rel.as_posix()))
    return sorted(found, key=lambda item: item[1])


RES_EXTS = (".txt", ".json")


def res_files(bridge: Path) -> list[tuple[Path, str]]:
    """bridge/res 下一层、扩展名小写 .txt 或 .json 的文件（与 build.ps1 嵌入 exe 的规则相同，如兼容性自检的引用清单、
    模块权限选项表）。没有 res 目录时为空。"""
    folder = bridge / "res"
    if not folder.is_dir():
        return []
    # 与 build.ps1 一致：任意层级里扩展名（不分大小写）是 .txt / .json 的文件，不在 res 下一层或扩展名不是小写都拒绝。
    bad = [
        str(p.relative_to(folder))
        for p in folder.rglob("*")
        if p.is_file()
        and p.suffix.lower() in RES_EXTS
        and (p.parent != folder or p.suffix not in RES_EXTS)
    ]
    if bad:
        raise ValueError(
            "资源文件只能放在 res 下一层、扩展名小写 .txt 或 .json: "
            + ", ".join(sorted(bad))
        )
    return [
        (path, "bridge/res/" + path.name)
        for path in sorted(folder.iterdir())
        if path.is_file() and path.suffix in RES_EXTS
    ]


def pack_bridge(dest: Path) -> None:
    root = repo_root()
    with zipfile.ZipFile(dest, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for path, name in kit_files(root):
            _add(archive, path, name, root)


def source_hash(root: Path | None = None) -> str:
    """套件文件的 SHA-256（小写十六进制）：按压缩包内路径排序，每个文件写入「路径、长度、原样字节」。
    不统一换行：上传的就是这些字节，换行不同编出来的程序（例如字符串常量里的换行）也可能不同。"""
    base = root or repo_root()
    digest = hashlib.sha256()
    for path, name in kit_files(base):
        full = _checked(path, name, base)
        data = full.read_bytes()
        digest.update(
            name.encode("utf-8") + b"\0" + str(len(data)).encode("ascii") + b"\0"
        )
        digest.update(data)
    return digest.hexdigest()


def _checked(path: Path, name: str, root: Path) -> Path:
    _check_arc(name)
    full = path.resolve()
    if not full.is_file():
        raise RuntimeError("套件文件缺失")
    base = root.resolve()
    if full != base and base not in full.parents:
        raise RuntimeError("拒绝上传仓库以外的文件")
    return full


def _add(archive: zipfile.ZipFile, path: Path, name: str, root: Path) -> None:
    archive.write(_checked(path, name, root), name)


def _check_arc(name: str) -> None:
    parts = name.split("/")
    if name.startswith("/") or "\\" in name or ".." in parts or "" in parts:
        raise RuntimeError("压缩包路径非法")
