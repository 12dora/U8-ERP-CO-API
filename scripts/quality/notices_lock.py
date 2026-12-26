"""从 uv.lock 取运行时依赖闭包（不含开发依赖；各平台条件依赖取并集）。"""

from __future__ import annotations

import tomllib
from dataclasses import dataclass, field
from pathlib import Path


@dataclass(frozen=True)
class Component:
    name: str
    version: str
    # 锁文件里的分发包：(地址, sha256)。wheel 在前（许可证文件随包），sdist 在后。
    files: tuple[tuple[str, str], ...] = field(default=(), compare=False)

    @property
    def key(self) -> tuple[str, str]:
        return (self.name, self.version)


def _wheel_rank(url: str) -> tuple[int, str]:
    # 优先纯 Python 包，其次 Linux x86_64 的包；同级按地址排序，结果与运行的机器无关。
    name = url.rsplit("/", 1)[-1]
    if name.endswith("-none-any.whl"):
        return (0, name)
    return (1 if "manylinux" in name and "x86_64" in name and "cp3" in name else 2, name)


def _files(package: dict) -> tuple[tuple[str, str], ...]:
    wheels = sorted(package.get("wheels", []), key=lambda item: _wheel_rank(item["url"]))
    chosen = wheels[:1] + ([package["sdist"]] if "sdist" in package else [])
    return tuple((item["url"], item["hash"].removeprefix("sha256:")) for item in chosen)


def _edges(package: dict, extras: tuple[str, ...]) -> list[tuple[str, tuple[str, ...]]]:
    wanted = list(package.get("dependencies", []))
    for extra in extras:
        wanted.extend(package.get("optional-dependencies", {}).get(extra, []))
    return [(item["name"], tuple(item.get("extra", ()))) for item in wanted]


def runtime_closure(lock: Path, root_name: str) -> list[Component]:
    data = tomllib.loads(lock.read_text(encoding="utf-8"))
    packages: dict[str, list[dict]] = {}
    for package in data.get("package", []):
        packages.setdefault(package["name"], []).append(package)
    pending = _edges(packages[root_name][0], ())
    seen: set[tuple[str, tuple[str, ...]]] = set()
    found: dict[tuple[str, str], Component] = {}
    while pending:
        name, extras = pending.pop()
        if (name, extras) in seen:
            continue
        seen.add((name, extras))
        for package in packages[name]:
            part = Component(name, package["version"], _files(package))
            found[part.key] = part
            pending.extend(_edges(package, extras))
    return [found[key] for key in sorted(found)]
