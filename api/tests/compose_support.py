"""复合写入（POST /v1/co/transactions）测试共用构造器与辅助函数。"""

from __future__ import annotations

import json
from datetime import datetime

from tests.test_co_gate import FakeBridge, _client, _login
from u8co_api.write_policy import WritePolicy

_URL = "/v1/co/transactions"
_FRIDAY = datetime(2026, 10, 2, 10, 0)

_CREATE_SO = {
    "path": "vouchers/create",
    "as": "so",
    "body": {"type": "sale_order", "head": {"cCusCode": "C900001"}, "lines": [{"cInvCode": "I0001", "iQuantity": 1}]},
}
_VERIFY_SO = {
    "path": "vouchers/verify",
    "body": {"type": "sale_order", "action": "verify", "id": {"$ref": "so.id"}},
}


def _req(steps: list[dict], **extra) -> dict:
    return _login(steps=steps, **extra)


def _policy_client(tmp_path, policy_data: dict, fake: FakeBridge | None = None):
    path = tmp_path / "write-policy.json"
    path.write_text(json.dumps(policy_data, ensure_ascii=False), encoding="utf-8")
    bridge = fake if fake is not None else FakeBridge()
    client = _client(bridge, write_policy_file=str(path))
    client.app.state.write_policy = WritePolicy(str(path), now=lambda: _FRIDAY)
    return client, bridge


def _denied_line(out: str, endpoint: str) -> dict:
    rows = [json.loads(x) for x in out.splitlines() if x.startswith("{")]
    return next(r for r in rows if r.get("endpoint") == endpoint and r.get("status") == 403)
