"""下载锁文件里的分发包（核对 sha256），取出许可证标识和许可证文件原文。"""

from __future__ import annotations

import hashlib
import io
import re
import tarfile
import urllib.request
import zipfile
from dataclasses import dataclass
from email.parser import Parser
from pathlib import Path

from notices_lock import Component

_LICENSE_NAME = re.compile(r"(LICEN[CS]E|COPYING|NOTICE|AUTHORS)([._-].*)?\Z", re.I)
# 版权行里的联系邮箱不随声明分发（署名保留）。
_EMAIL = re.compile(r"[ \t]*[<(]?(?:mailto:)?[\w.+-]+@[\w-]+(?:\.[\w-]+)+[>)]?")


@dataclass(frozen=True)
class License:
    identifier: str
    files: tuple[tuple[str, str], ...]


def _download(url: str, digest: str, cache: Path) -> bytes:
    path = cache / digest
    if not path.is_file():
        cache.mkdir(parents=True, exist_ok=True)
        with urllib.request.urlopen(url, timeout=120) as reply:
            path.write_bytes(reply.read())
    data = path.read_bytes()
    if hashlib.sha256(data).hexdigest() != digest:
        path.unlink()
        raise ValueError("sha256 与锁文件不一致: " + url.rsplit("/", 1)[-1])
    return data


def _is_license(parts: list[str], wheel: bool) -> bool:
    """wheel：<名-版>.dist-info 下的 licenses/ 或许可证文件名；sdist：顶层目录下的许可证文件名。"""
    if wheel:
        if len(parts) < 2 or not parts[0].endswith(".dist-info"):
            return False
        return parts[1] == "licenses" or bool(_LICENSE_NAME.match(parts[-1]))
    return len(parts) == 2 and bool(_LICENSE_NAME.match(parts[-1]))


def _members(url: str, data: bytes) -> list[tuple[str, bytes]]:
    if url.endswith(".whl"):
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            return [(name, archive.read(name)) for name in archive.namelist() if not name.endswith("/")]
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as archive:
        return [(item.name, archive.extractfile(item).read()) for item in archive.getmembers() if item.isfile()]


def _identifier(members: list[tuple[str, bytes]]) -> str:
    for name, body in members:
        if name.endswith((".dist-info/METADATA", "/PKG-INFO")) and name.count("/") == 1:
            meta = Parser().parsestr(body.decode("utf-8", "replace"), headersonly=True)
            classifiers = [
                value.rsplit("::", 1)[-1].strip()
                for value in meta.get_all("Classifier", [])
                if value.startswith("License ::")
            ]
            declared = (meta.get("License-Expression") or "").strip()
            free = (meta.get("License") or "").strip()
            short = free if free and "\n" not in free and len(free) <= 80 else ""
            return declared or short or " / ".join(classifiers) or "见下列文件"
    return "见下列文件"


def _texts(members: list[tuple[str, bytes]], wheel: bool) -> tuple[tuple[str, str], ...]:
    found = []
    for name, body in sorted(members):
        parts = name.split("/")
        if _is_license(parts, wheel):
            shown = "/".join(parts[2:] if wheel and parts[1] == "licenses" else parts[1:])
            found.append((shown, _EMAIL.sub("", body.decode("utf-8", "replace"))))
    return tuple(found)


def fetch_license(part: Component, cache: Path) -> License:
    """依次看 wheel、sdist，取第一个带许可证文件的。"""
    identifier = ""
    for url, digest in part.files:
        members = _members(url, _download(url, digest, cache))
        identifier = identifier or _identifier(members)
        texts = _texts(members, url.endswith(".whl"))
        if texts:
            return License(identifier, texts)
    raise ValueError("%s %s 的分发包里没有许可证文件" % (part.name, part.version))
