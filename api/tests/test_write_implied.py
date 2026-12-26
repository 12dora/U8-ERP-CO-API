"""销售出库单复合修改连带的写入（write_implied，同桥 SaleOutJointImplied）：写入策略、只读例外都要连带的每一条也放行，
行数上限算上 dispatch.lines。假桥，不访问网络。"""

from __future__ import annotations

import json
import re
from pathlib import Path

from tests.test_co_gate import FakeBridge, _client, _login
from tests.test_readonly_exceptions_voucher_ops import _ask, _rule
from u8co_api.readonly_exceptions import allows
from u8co_api.write_class import classify
from u8co_api.write_implied import IMPLIED, implied
from u8co_api.write_policy import WritePolicy

_UPDATE = "/v1/co/vouchers/update"
_DISP = {"id": 7, "lines": [{"line_id": 70, "iquantity": 3}]}
_LINES = [{"op": "update", "line_id": 5, "iquantity": 3}]


def _joint(**extra) -> dict:
    return _login(type="sale_out", id=9, lines=_LINES, **extra)


def test_implied_pairs() -> None:
    got = implied("co:vouchers/update", {"acc": "803", "type": "sale_out", "id": 9, "dispatch": _DISP, "reverify": True,
                                         "head": {"ddate": "2026-01-15"}})
    assert [(route, body["type"], body["id"], body.get("action")) for route, body in got] == [
        ("co:vouchers/change", "dispatch", 7, None),
        ("co:vouchers/verify", "sale_out", 9, "unverify"),
        ("co:vouchers/verify", "sale_out", 9, "verify"),
    ]
    assert got[2][1]["head"] == {"ddate": "2026-01-15"} and "head" not in got[0][1]
    assert implied("co:vouchers/update", {"type": "sale_out", "reverify": False}) == []
    dated = implied("co:vouchers/update", {"type": "sale_out", "id": 9, "dispatch": {"id": 7, "ddate": "2026-01-14"}, "unverify": True})
    assert [(route, body["type"], body.get("action"), body.get("head")) for route, body in dated] == [
        ("co:vouchers/change", "dispatch", None, {"ddate": "2026-01-14"}),
        ("co:vouchers/verify", "sale_out", "unverify", None),
    ]
    assert implied("co:vouchers/update", {"type": "dispatch", "reverify": True}) == []
    assert implied("co:vouchers/change", {"type": "sale_out", "reverify": True}) == []


def test_limit_issue_pairs() -> None:
    asked = {"acc": "803", "type": "limit_issue", "id": 7}
    assert implied("co:vouchers/delete", asked) == [("co:vouchers/delete", {"acc": "803", "type": "material_out"})]
    made = {"acc": "803", "type": "material_out", "source_type": "limit_issue", "id": 7}
    assert implied("co:vouchers/generate", made) == [
        ("co:vouchers/verify", {"acc": "803", "type": "limit_issue", "action": "verify", "id": 7})
    ]
    assert implied("co:vouchers/generate", {**made, "source_type": "material_app"}) == []
    assert implied("co:vouchers/delete", {**asked, "type": "material_out"}) == []


def test_table_matches_the_bridge() -> None:
    src = (Path(__file__).resolve().parents[2] / "co/bridge/src/SaleOutJointReq.cs").read_text(encoding="utf-8")
    table = src[src.index("Table = new string[][]"):]
    table = table[: table.index("};")]
    rows = re.findall(r'new string\[\] \{ SaleOutJointReq\.(\w+)Key, "(\w+)", ([\w."]+), ([\w.]+), ("?\w*"?) \}', table)
    keys = {"Dispatch": "dispatch", "Reverify": "reverify", "Unverify": "unverify"}
    ops = {"VoucherChange.Op": "change"}
    paths = {"VoucherChange.Path": "co:vouchers/change", "Verify": "co:vouchers/verify", "Update": "co:vouchers/update"}
    bridge = [
        (keys[key], kind, ops.get(op, op.strip('"')), paths[path], None if verb == "null" else verb.strip('"'))
        for key, kind, op, path, verb in rows
    ]
    api = [(key, kind, route.rsplit("/", 1)[1] if verb is None else verb, route, verb) for key, kind, route, verb in IMPLIED]
    assert len(rows) == len(IMPLIED) == 4
    assert bridge == api


def test_lines_count_dispatch_lines() -> None:
    info = classify("co:vouchers/update", {"type": "sale_out", "lines": _LINES, "dispatch": _DISP})
    assert info is not None and info.lines == 2


def test_read_only_needs_every_implied_rule() -> None:
    update = _rule("update", "sale_out")
    change = _rule("change", "dispatch")
    verify = _rule("verify", "sale_out")
    body = _ask("sale_out", dispatch=_DISP, reverify=True)
    assert allows(update, "co:vouchers/update", _ask("sale_out")) is True
    assert allows(update, "co:vouchers/update", body) is False
    assert allows(update + change, "co:vouchers/update", body) is False
    assert allows(update + change + verify, "co:vouchers/update", body) is True
    assert allows(update + change, "co:vouchers/update", _ask("sale_out", dispatch=_DISP)) is True


def test_write_policy_needs_every_implied_op(tmp_path) -> None:
    path = tmp_path / "write-policy.json"
    allow = [{"type": "sale_out", "ops": ["update"]}]
    path.write_text(json.dumps({"version": 1, "accounts": {"803": {"allow": allow}}}), encoding="utf-8")
    fake = FakeBridge()
    client = _client(fake, write_policy_file=str(path))
    client.app.state.write_policy = WritePolicy(str(path))
    assert client.post(_UPDATE, json=_joint()).status_code == 200
    refused = client.post(_UPDATE, json=_joint(dispatch=_DISP))
    assert refused.status_code == 403, refused.text
    refused = client.post(_UPDATE, json=_joint(reverify=True))
    assert refused.status_code == 403, refused.text
    assert len(fake.calls) == 1
    allow += [{"type": "dispatch", "ops": ["change"]}, {"type": "sale_out", "ops": ["verify", "unverify"]}]
    path.write_text(json.dumps({"version": 1, "accounts": {"803": {"allow": allow}}}), encoding="utf-8")
    client.app.state.write_policy = WritePolicy(str(path))
    assert client.post(_UPDATE, json=_joint(dispatch=_DISP, reverify=True)).status_code == 200
