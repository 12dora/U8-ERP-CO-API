"""测试安装脚本里的纯函数：在 pwsh 里 dot-source 公共文件，执行一段脚本，取回 JSON。"""

from __future__ import annotations

import json
import os
import shutil
import subprocess
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
COMMON = ("co/SafePath.ps1", "co/InstallCommon.ps1", "api/windows/ApiCommon.ps1", "api/windows/PayloadCommon.ps1")


def find_pwsh() -> str:
    """PATH 里的 pwsh，或质量门禁已下载并核对过的副本；没有时返回空串。"""
    found = shutil.which("pwsh")
    if found:
        return found
    cache = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache")
    copies = sorted(cache.glob("u8co/pwsh-*/pwsh"))
    return str(copies[-1]) if copies else ""


def run_ps(body: str, stdin: str | None = None) -> object:
    """body 的输出收成一个数组，按 JSON 返回；stdin 按 UTF-8 送给脚本的标准输入。"""
    loads = "\n".join(f". '{ROOT / name}'" for name in COMMON)
    script = (
        "$ErrorActionPreference = 'Stop'\n[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n"
        f"{loads}\n$found = @(& {{\n{body}\n}})\nConvertTo-Json -InputObject $found -Depth 6 -Compress\n"
    )
    with tempfile.TemporaryDirectory() as folder:
        path = Path(folder, "t.ps1")
        path.write_text(script, encoding="utf-8-sig")
        done = subprocess.run(
            [find_pwsh(), "-NoProfile", "-NonInteractive", "-File", str(path)],
            input=stdin, capture_output=True, text=True, encoding="utf-8", timeout=120, check=False,
        )
    if done.returncode != 0 or not done.stdout.strip():
        raise AssertionError(done.stderr or done.stdout)
    return json.loads(done.stdout.strip().splitlines()[-1])
