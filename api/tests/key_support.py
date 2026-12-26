"""调用方密钥测试共用：造密钥、写密钥文件、建只用密钥或两种方式并用的客户端。"""

from __future__ import annotations

import json
from pathlib import Path

from fastapi.testclient import TestClient
from tests.support import settings, static_jwks
from u8co_api.caller_keys_file import secret_digest, token_of
from u8co_api.main import AppDeps, create_app

SECRET = "A" * 42 + "_"
SECRET_B = "b-" * 21 + "c"
ID_A = "00000000000000a1"
ID_B = "00000000000000b2"
CREATED = "2026-01-01T00:00:00Z"


def key_row(key_id: str = ID_A, secret: str = SECRET, **extra) -> dict:
    row = {
        "id": key_id,
        "name": "app-a",
        "secret_sha256": secret_digest(secret).hex(),
        "read": True,
        "accounts": ["801"],
        "created_at": CREATED,
    }
    row.update(extra)
    return row


def token(key_id: str = ID_A, secret: str = SECRET) -> str:
    return token_of(key_id, secret)


def write_keys_file(path: Path, *rows: dict) -> str:
    path.write_text(json.dumps({"version": 1, "keys": list(rows)}), encoding="utf-8")
    path.chmod(0o600)
    return str(path)


def key_client(path: str, *, peer: str = "192.0.2.10", bridge: object | None = None, **config) -> TestClient:
    config = {"trust": (), "accounts": ("801", "802"), **config}
    deps = AppDeps(settings=settings(keys_file=path, **config), jwks=static_jwks(), co_bridge=bridge)
    return TestClient(create_app(deps), client=(peer, 50000))


def bearer(value: str) -> dict[str, str]:
    return {"Authorization": f"Bearer {value}"}
