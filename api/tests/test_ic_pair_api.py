"""公司间两账套实测（co/e2e/ic_pair_api.py）写出的配置和令牌能让真实的 API 进程起来并通过授权。

只用回环地址；两个桥地址指向没有监听的端口，所以授权通过后得到的是 503。
"""

from __future__ import annotations

import socket
import sys
from pathlib import Path

import pytest

pytestmark = pytest.mark.skipif(sys.platform == "win32", reason="回归工具只在 Linux 上运行")

_ROOT = Path(__file__).resolve().parents[2]
_MAP = {
    "groups": [
        {
            "id": "ic-pair",
            "accounts": ["801", "802"],
            "as_customer": {"801": {"802": "C900001"}},
            "as_vendor": {"802": {"801": "S900001"}},
            "inventory": [{"id": "ic-pair-1", "codes": {"801": "I0001", "802": "I0002"}}],
        }
    ]
}


def _match_body(buyer: str) -> dict:
    return {
        "logins": [{"acc": acc, "operator": "op001", "password": "x"} for acc in ("801", buyer)],
        "seller": {"acc": "801", "type": "sale_out"},
        "buyer": {"acc": buyer, "type": "purchase_in"},
        "date_from": "2026-12-24",
        "date_to": "2026-12-24",
    }


@pytest.fixture
def local_api(tmp_path, monkeypatch):
    monkeypatch.syspath_prepend(str(_ROOT))
    from co.e2e import ic_pair_api

    monkeypatch.setattr(ic_pair_api, "api_python", lambda: sys.executable)
    secret = tmp_path / "secret.hex"
    secret.write_text("ab" * 32, encoding="ascii")
    secret.chmod(0o600)
    ends = tuple(ic_pair_api.Endpoint(acc, "http://127.0.0.1:9/u8co", str(secret)) for acc in ("801", "802"))
    api = ic_pair_api.LocalApi(ends, _MAP, "Asia/Shanghai", [])
    try:
        api.start()
        yield api
    finally:
        api.stop()


def test_generated_configuration_starts_the_api_and_authorises_both_accounts(local_api):
    status, error = local_api.call("/v1/co/reports/intercompany_match", _match_body("802"))
    assert status == 503, error
    status, error = local_api.call("/v1/co/reports/intercompany_match", _match_body("803"))
    assert (status, error["code"]) == (400, "ic_group_mismatch")


def test_port_stays_with_the_parent_after_the_child_is_gone(local_api):
    port = int(local_api.base.rsplit(":", 1)[1])
    local_api._stop_child()
    with socket.socket() as other, pytest.raises(OSError):
        other.bind(("127.0.0.1", port))
