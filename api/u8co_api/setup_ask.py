"""setup 的提问：只问缺的项；非交互时取缺省值，没有缺省值的报出对应的参数名。口令和密钥不回显。"""

from __future__ import annotations

import getpass
import sys

from u8co_api.setup_dir import SetupError


class Asker:
    def __init__(self, interactive: bool) -> None:
        self.interactive = interactive

    def text(self, prompt: str, default: str = "") -> str:
        if not self.interactive:
            return default
        shown = f"{prompt} [{default}]: " if default else f"{prompt}: "
        return self._read(input, shown) or default

    def hidden(self, prompt: str) -> str:
        return self._read(getpass.getpass, f"{prompt}（输入不回显）: ") if self.interactive else ""

    def yes(self, prompt: str, default: bool) -> bool:
        if not self.interactive:
            return False
        answer = self._read(input, f"{prompt} [{'Y/n' if default else 'y/N'}]: ").lower()
        return default if not answer else answer in ("y", "yes", "是")

    def required(self, prompt: str, option: str, hidden: bool = False) -> str:
        value = self.hidden(prompt) if hidden else self.text(prompt)
        if not value:
            raise SetupError(f"缺少{prompt}：用 {option} 给出，或在终端里运行（docker run 加 -it）")
        return value

    def _read(self, reader, shown: str) -> str:
        sys.stdout.flush()
        try:
            return reader(shown).strip()
        except EOFError:
            raise SetupError("输入已结束") from None


def secret_text(path: str, option: str) -> str:
    """从文件或标准输入（-）读一行口令或密钥。"""
    try:
        if path == "-":
            return sys.stdin.readline().rstrip("\r\n")
        with open(path, encoding="utf-8-sig") as handle:
            return handle.readline().rstrip("\r\n")
    except (OSError, UnicodeDecodeError):
        raise SetupError(f"无法读取 {option} 指定的文件: {path}") from None
