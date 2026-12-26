#!/usr/bin/env python3
"""产品版本号一致性：仓库根的 VERSION 是唯一来源，各处写下的版本号必须与它相同。

  check_version.py                 核对 API、事件服务、MCP、锁文件、Compose 样例；桥的源码里不得自带版本属性
  check_version.py --tag vX.Y.Z    另核对发布标签
  check_version.py --notes         打印 CHANGELOG.md 中本版本一节（发布说明），没有这一节时失败
桥和管理工具的版本属性由构建脚本按 VERSION 生成，不在源码里维护。
"""

from __future__ import annotations

import argparse
import re
import sys
import tomllib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
_SEMVER = re.compile(r"\d+\.\d+\.\d+\Z")
_PROJECTS = (("api", "u8co-api"), ("events", "u8co-events"))
_IMAGES = (("api/compose.example.yml", "u8-erp-co-api"), ("events/compose.example.yml", "u8-erp-co-events"))
_ASSEMBLY = re.compile(r"\[assembly:\s*Assembly(?:File|Informational)?Version")


def read_version(root: Path) -> str:
    text = (root / "VERSION").read_text(encoding="utf-8").strip()
    if not _SEMVER.match(text):
        raise ValueError("VERSION 的内容应为 x.y.z")
    return text


def _toml(path: Path) -> dict:
    return tomllib.loads(path.read_text(encoding="utf-8"))


def _locked(root: Path, folder: str, name: str) -> str | None:
    for package in _toml(root / folder / "uv.lock").get("package", []):
        if package.get("name") == name:
            return package.get("version")
    return None


def _found(root: Path) -> list[tuple[str, str | None]]:
    """[(位置, 那里写的版本号)]；没写时版本号为 None。"""
    found: list[tuple[str, str | None]] = []
    for folder, name in _PROJECTS:
        found.append((folder + "/pyproject.toml", _toml(root / folder / "pyproject.toml")["project"].get("version")))
        found.append((folder + "/uv.lock", _locked(root, folder, name)))
    mcp = (root / "mcp/u8co_mcp/__init__.py").read_text(encoding="utf-8")
    match = re.search(r'^__version__ = "([^"]*)"', mcp, re.M)
    found.append(("mcp/u8co_mcp/__init__.py", match.group(1) if match else None))
    for path, image in _IMAGES:
        tags = re.findall(re.escape(image) + r":([^\s\"'}]+)", (root / path).read_text(encoding="utf-8"))
        found.extend((path, tag) for tag in (tags or [None]))
    return found


def problems(root: Path, tag: str | None = None) -> list[str]:
    version = read_version(root)
    out = [
        "%s 的版本号是 %s，VERSION 是 %s" % (where, value or "（没有）", version)
        for where, value in _found(root)
        if value != version
    ]
    for source in sorted((root / "co/bridge/src").glob("*.cs")):
        if _ASSEMBLY.search(source.read_text(encoding="utf-8-sig")):
            out.append("%s 自带版本属性；版本属性只由构建脚本生成" % source.relative_to(root).as_posix())
    if tag is not None and tag != "v" + version:
        out.append("标签 %s 与 VERSION %s 不一致" % (tag, version))
    return out


def notes(root: Path, link_base: str = "") -> str:
    """CHANGELOG.md 里本版本一节的正文。给了 link_base 时把仓库内相对链接补成完整地址。"""
    version = read_version(root)
    text = (root / "CHANGELOG.md").read_text(encoding="utf-8")
    head = re.search(r"^## \[%s\][^\n]*\n" % re.escape(version), text, re.M)
    if head is None:
        raise ValueError("CHANGELOG.md 没有 [%s] 一节" % version)
    rest = text[head.end():]
    following = re.search(r"^## ", rest, re.M)
    body = (rest[: following.start()] if following else rest).strip()
    if not body:
        raise ValueError("CHANGELOG.md 的 [%s] 一节是空的" % version)
    if link_base:
        base = link_base.rstrip("/") + "/"
        body = re.sub(r"\]\((?![a-z]+:|#)([^)]+)\)", lambda m: "](" + base + m.group(1) + ")", body)
    return body + "\n"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="核对产品版本号")
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--tag")
    parser.add_argument("--notes", action="store_true")
    parser.add_argument("--link-base", default="")
    args = parser.parse_args(argv)
    try:
        if args.notes:
            sys.stdout.write(notes(args.root, args.link_base))
            return 0
        found = problems(args.root, args.tag)
    except (OSError, ValueError, KeyError) as exc:
        print("版本检查失败: %s" % exc, file=sys.stderr)
        return 1
    for line in found:
        print(line)
    print("version FAIL %d" % len(found) if found else "version OK " + read_version(args.root))
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main())
