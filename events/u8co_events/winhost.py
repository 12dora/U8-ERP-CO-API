"""Windows 上运行时与 Linux 不同的两处：缺省路径和标准输出编码。其他系统上不改任何行为。"""

from __future__ import annotations

import os
import sys


def default_path(posix: str, *windows: str) -> str:
    """缺省文件路径；Windows 上在 %ProgramData%\\U8Co 下。"""
    if sys.platform != "win32":
        return posix
    return os.path.join(os.environ.get("ProgramData") or "C:\\ProgramData", "U8Co", *windows)


# 霰弹豁免：API 服务同名函数的镜像，两个包分别发布、互不依赖
def utf8_stdio() -> None:
    """Windows 上重定向的标准输出缺省是本机代码页，审计和日志里的中文会写坏或抛错：改为 UTF-8。"""
    if sys.platform != "win32":
        return
    for stream in (sys.stdout, sys.stderr):
        reconfigure = getattr(stream, "reconfigure", None)
        if reconfigure is not None:
            reconfigure(encoding="utf-8")
