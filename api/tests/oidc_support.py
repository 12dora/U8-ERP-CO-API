"""OIDC 信任项命令和运行时测试共用：信任配置文件、命令调用器。"""

from __future__ import annotations

import io
import json
import sys
from pathlib import Path

import pytest
from tests.support import AUD, ISS, JWKS_URL
from u8co_api import cli

ROW = {"name": "app-a", "issuer": ISS, "audience": AUD, "jwks_url": JWKS_URL}


def write_trust(path: Path, *rows: dict) -> str:
    path.write_text(json.dumps(list(rows)), encoding="utf-8")
    path.chmod(0o600)
    return str(path)


@pytest.fixture
def run(tmp_path, monkeypatch, capsys):
    """run(命令…, stdin=内容, code=退出码) 调 u8co-api oidc …--json，返回结果。"""
    path = tmp_path / "trust.json"
    monkeypatch.setenv("U8CO_TRUST_FILE", str(path))
    for name in ("U8CO_KEYS_FILE", "U8CO_OIDC_ISSUER", "U8CO_ACCOUNTS", "U8CO_JWT_LEEWAY"):
        monkeypatch.delenv(name, raising=False)

    def call(*args: str, stdin: object = None, code: int = 0) -> dict:
        text = stdin if isinstance(stdin, str) or stdin is None else json.dumps(stdin, ensure_ascii=False)
        monkeypatch.setattr(sys, "stdin", io.TextIOWrapper(io.BytesIO((text or "").encode("utf-8"))))
        capsys.readouterr()
        assert cli.main(["oidc", *args, "--json"]) == code
        out = capsys.readouterr()
        assert out.out.isascii() and out.out.count("\n") == 1 and out.err == ""
        return json.loads(out.out)

    call.path = path
    return call
