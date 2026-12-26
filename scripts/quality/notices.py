#!/usr/bin/env python3
"""第三方组件声明：按 api、events 的 uv.lock 列出运行时依赖，附各组件随包分发的许可证原文。

  notices.py --check       离线核对三个声明文件与锁文件、LICENSE、NOTICE 一致（门禁用）
  notices.py --write       按锁文件重新生成；组件包按锁文件里的地址下载并核对 sha256（--cache 指定缓存目录）
生成的文件：THIRD-PARTY-NOTICES.txt（全部）、api/ 和 events/ 下同名文件（各自镜像用）。锁文件变了就要重新生成。
"""

from __future__ import annotations

import argparse
import sys
import tempfile
from pathlib import Path

from notices_fetch import License, fetch_license
from notices_lock import Component, runtime_closure

ROOT = Path(__file__).resolve().parents[2]
NAME = "THIRD-PARTY-NOTICES.txt"
_PARTS = {"api": "u8co-api", "events": "u8co-events"}
_TARGETS = {NAME: ("api", "events"), "api/" + NAME: ("api",), "events/" + NAME: ("events",)}
_RULE = "=" * 78
_MARK = "组件："
_PREAMBLE = """第三方组件声明（THIRD-PARTY NOTICES）

本项目按 Apache License 2.0 发布，许可证和声明全文见下。之后逐项列出随发布物分发的 Python 组件及其许可证原文。
原文中的电子邮件地址已略去，署名保留。
部分组件的二进制包静态链接了其他库（例如 cryptography 包含 OpenSSL，Apache-2.0），以各组件包内的声明为准。
发布物另含下列内容，各自带有许可证文件：
- 容器镜像的基础系统和 Python 解释器（PSF-2.0；Debian 组件见镜像内 /usr/share/doc/*/copyright）。
- Windows 安装包中的 Python 嵌入版（PSF-2.0，见包内 LICENSE.txt）。
- Windows 安装程序由 Inno Setup 生成（Inno Setup License，https://jrsoftware.org/files/is/license.txt）。
"""


def _block(title: str, text: str) -> str:
    return "\n--- %s ---\n%s\n" % (title, text.replace("\r\n", "\n").strip("\n"))


def header(root: Path) -> str:
    own = "".join(_block(name, (root / name).read_text(encoding="utf-8")) for name in ("LICENSE", "NOTICE"))
    return _PREAMBLE + own


def _closures(root: Path) -> dict[str, list[Component]]:
    return {folder: runtime_closure(root / folder / "uv.lock", name) for folder, name in _PARTS.items()}


def listed(root: Path) -> dict[str, list[tuple[Component, tuple[str, ...]]]]:
    """{声明文件: [(组件, 用到它的部分)]}，按组件名和版本排序。"""
    closures = _closures(root)
    out = {}
    for target, folders in _TARGETS.items():
        users: dict[tuple[str, str], tuple[Component, tuple[str, ...]]] = {}
        for folder in folders:
            for part in closures[folder]:
                _, seen = users.get(part.key, (part, ()))
                users[part.key] = (part, (*seen, folder))
        out[target] = [users[key] for key in sorted(users)]
    return out


def _title(part: Component) -> str:
    return "%s%s %s" % (_MARK, part.name, part.version)


def render(root: Path, items: list, licenses: dict[tuple[str, str], License]) -> str:
    chunks = [header(root)]
    for part, users in items:
        found = licenses[part.key]
        chunks.append("\n%s\n%s\n许可证：%s\n用于：%s\n来源：https://pypi.org/project/%s/%s/\n%s\n" % (
            _RULE, _title(part), found.identifier, "、".join(users), part.name, part.version, _RULE))
        chunks.extend(_block(name, text) for name, text in found.files)
    return "".join(chunks)


def _declared(text: str) -> list[str]:
    lines = text.split("\n")
    return [line for before, line in zip(lines, lines[1:]) if before == _RULE and line.startswith(_MARK)]


def problems(root: Path) -> list[str]:
    out = []
    head = header(root)
    for target, items in listed(root).items():
        path = root / target
        if not path.is_file():
            out.append("缺少 " + target)
            continue
        text = path.read_text(encoding="utf-8")
        want = [_title(part) for part, _ in items]
        if not text.startswith(head):
            out.append(target + " 的开头与 LICENSE、NOTICE 或固定说明不一致")
        if _declared(text) != want:
            diff = sorted(set(want) ^ set(_declared(text)))
            out.append("%s 与锁文件不一致：%s" % (target, "；".join(diff) or "顺序不同"))
    return out


def write(root: Path, cache: Path) -> None:
    targets = listed(root)
    licenses = {part.key: fetch_license(part, cache) for part, _ in targets[NAME]}
    for target, items in targets.items():
        (root / target).write_text(render(root, items, licenses), encoding="utf-8", newline="\n")
        print("已生成 %s（%d 个组件）" % (target, len(items)))


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="生成或核对第三方组件声明")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--check", action="store_true")
    mode.add_argument("--write", action="store_true")
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--cache", type=Path, default=Path(tempfile.gettempdir()) / "u8co-notices")
    args = parser.parse_args(argv)
    try:
        if args.write:
            write(args.root, args.cache)
            return 0
        found = problems(args.root)
    except (OSError, ValueError, KeyError) as exc:
        print("第三方组件声明处理失败: %s" % exc, file=sys.stderr)
        return 1
    for line in found:
        print(line)
    if found:
        print("重新生成：python3 scripts/quality/notices.py --write")
    print("notices FAIL %d" % len(found) if found else "notices OK")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main())
