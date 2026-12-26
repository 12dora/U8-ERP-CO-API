"""产品版本号。发布流水线在构建前写 u8co_api/build.txt，内容为 release；其他构建没有这个文件，版本号带 +local。

文件内容不是 release 时作为构建标记接在版本号后面（如提交号），用来区分试构建。
"""

from __future__ import annotations

import re
from importlib.metadata import PackageNotFoundError, version
from pathlib import Path

RELEASE = "release"
LOCAL = "local"
MARK_FILE = Path(__file__).with_name("build.txt")
_MARK = re.compile(r"[0-9A-Za-z]+(\.[0-9A-Za-z]+)*")


def product_version(mark_file: Path = MARK_FILE) -> str:
    try:
        number = version("u8co-api")
    except PackageNotFoundError:
        number = "0.0.0"
    mark = _mark(mark_file)
    return number if mark == RELEASE else f"{number}+{mark}"


def _mark(path: Path) -> str:
    try:
        text = path.read_text(encoding="ascii").strip()
    except (OSError, UnicodeDecodeError):
        return LOCAL
    return text if len(text) <= 40 and _MARK.fullmatch(text) else LOCAL
