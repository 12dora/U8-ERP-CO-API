"""/v1/co/arap/voucher/redo：应收凭证重做（销售发票生成的凭证原号重拼）。桥是本地假桥。"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line as _audit_line
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, WRITE
from u8co_api.co_bridge import to_api_error
from u8co_api.co_models_arap_voucher_redo import ArapVoucherRedoBillOut
from u8co_api.write_class import RULES, classify

_PATH = "/v1/co/arap/voucher/redo"
_PZ = "AR0000000004751"
_HASH = "a" * 64
_AFTER_HASH = "b" * 64


def _redo(**extra) -> dict:
    return _auth(flag="AR", type="sale_invoice", pz_id=_PZ, **extra)


def test_redo_forwards_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        body = _redo(digest="销售", income_accounts={"101": " 600101 "}, expect={"rows_hash": _HASH})
        response = client.post(_PATH, json=body)
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co/v1/arap/voucher/redo"
    keys = ("flag", "type", "pz_id", "digest", "income_accounts", "expect", "caller", "caller_trust")
    assert set(sent) == _sealed(*keys)
    assert (sent["flag"], sent["type"], sent["pz_id"]) == ("AR", "sale_invoice", _PZ)
    # 科目编码去掉首尾空格（同制单）。
    assert sent["income_accounts"] == {"101": "600101"}
    assert sent["expect"] == {"rows_hash": _HASH}
    assert _SECRET.encode() not in raw


def test_redo_omits_optional_fields_and_keeps_bridge_extras() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_PATH, json=_redo())
    assert ok.status_code == 200, ok.text
    path, payload = fake.calls[-1]
    assert path == "/v1/arap/voucher/redo"
    assert "digest" not in payload and "income_accounts" not in payload and "expect" not in payload
    assert "repair" not in payload and "rebuild" not in payload
    body = ok.json()
    assert (body["pz_id"], body["voucher"]["no"], body["voucher"]["pz_id"]) == (_PZ, 172, _PZ)
    assert [row["inid"] for row in body["after"]] == [1, 2]
    assert body["hand_edited"] is False
    assert (body["rows_hash"], body["after_hash"]) == (_HASH, "b" * 64)
    # v2：发票行、现在的收入科目、认不出的行。
    assert body["bills"][0]["lines"][0] == {"id": 101, "inv_code": "A", "inv_name": "存货甲", "amount": 100}
    assert body["current_accounts"] == {"101": "600101"}
    assert body["bills"][0]["digest"] == "销售"
    assert (body["reset_lines"], body["repaired"], body["needs_repair"]) == ([], False, False)
    assert body["reset_digest_lines"] == []
    # 桥多给的字段不丢。
    assert body["memo"] == "x"


@pytest.mark.parametrize("digest", ("销售", None))
def test_redo_bill_model_carries_the_current_whole_digest(digest: str | None) -> None:
    # 判断不出时桥给 null，模型照收。
    field = ArapVoucherRedoBillOut.model_fields["digest"]
    assert field.description
    bill = ArapVoucherRedoBillOut.model_validate({"type": "sale_invoice", "id": 1, "digest": digest})
    assert bill.model_dump()["digest"] == digest


def test_redo_repair_forwards_alone_and_returns_the_current_state() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_PATH, json=_redo(repair=True))
    assert ok.status_code == 200, ok.text
    path, payload = fake.calls[-1]
    assert path == "/v1/arap/voucher/redo" and payload["repair"] is True
    body = ok.json()
    assert body["after"] == body["before"] and body["after_hash"] == body["rows_hash"]


def test_redo_dry_run_reaches_the_bridge_and_keeps_the_diff() -> None:
    fake = FakeBridge()
    dry = _client(fake).post(_PATH, json=_redo(dry_run=True))
    assert dry.status_code == 200, dry.text
    assert fake.calls[-1][1]["dry_run"] is True
    body = dry.json()
    assert (body["dry_run"], body["mode"]) == (True, "validate")
    assert body["before"][0]["account"] == "112201" and body["rows_hash"] == _HASH


@pytest.mark.parametrize(
    "body",
    (
        _auth(flag="AP", type="sale_invoice", pz_id="AP0000000004751"),
        _auth(flag="AR", type="purchase_invoice", pz_id=_PZ),
        _auth(flag="AR", type="ar_receipt", pz_id=_PZ, income_accounts={"1": "6001"}),
        _auth(flag="AR", pz_id=_PZ),
        _auth(flag="AR", type="sale_invoice", pz_id="AP0000000004751"),
        _auth(flag="AR", type="sale_invoice", pz_id="GL0000000004229"),
        _auth(flag="AR", type="sale_invoice"),
        _redo(id=1),
        _redo(digest="x" * 121),
        _redo(income_accounts={"0": "6001"}),
        _redo(income_accounts={"101": "60 01"}),
        _redo(expect={"rows_hash": "A" * 64}),
        _redo(expect={"rows_hash": "abc"}),
        _redo(expect={"rows_hash": _HASH, "x": 1}),
        _redo(expect=_HASH),
        _redo(repair="yes"),
        _redo(repair=True, digest="销售"),
        _redo(repair=True, income_accounts={"101": "600101"}),
        _redo(repair=True, expect={"rows_hash": _HASH}),
        _redo(repair=True, rebuild=True),
        _redo(rebuild="yes"),
        _redo(rebuild=True),
        _redo(rebuild=True, digest="销售"),
        _redo(rebuild=True, expect={"rows_hash": _HASH}),
        _redo(rebuild=True, expect={"rows_hash": _HASH, "after_hash": "bad"}),
        _redo(expect={"rows_hash": _HASH, "after_hash": _AFTER_HASH}),
    ),
)
def test_redo_rejects_bad_bodies_before_the_bridge(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []


def test_redo_is_audited_with_the_pz_id(capsys: pytest.CaptureFixture[str]) -> None:
    ok = _client().post(_PATH, json=_redo())
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    assert _audit_line(out, _PATH)["action"] == "co:arap/voucher/redo:redo#" + _PZ


def test_redo_accepts_ap_invoice_and_receipt_and_bills() -> None:
    fake = FakeBridge()
    ap_ok = _client(fake).post(
        _PATH,
        json=_auth(
            flag="AP",
            type="purchase_invoice",
            pz_id="AP0000000004751",
            income_accounts={"10": "140201"},
            line_digests={"10": "采购摘要"},
        ),
    )
    assert ap_ok.status_code == 200, ap_ok.text
    rec_ok = _client(fake).post(
        _PATH,
        json=_auth(flag="AR", type="ar_receipt", pz_id=_PZ, line_digests={"20": "收款摘要"}),
    )
    assert rec_ok.status_code == 200, rec_ok.text
    bill_ok = _client(fake).post(
        _PATH,
        json=_auth(flag="AP", type="ap_bill", pz_id="AP0000000004752", income_accounts={"30": "660201"}),
    )
    assert bill_ok.status_code == 200, bill_ok.text


def test_redo_is_a_write_route_with_its_own_class() -> None:
    assert ACCESS["co:arap/voucher/redo"] == WRITE
    assert RULES["arap/voucher/redo"] == ("arap", "voucher_redo")
    info = classify("co:arap/voucher/redo", {"acc": "801", "operator": "op001", "flag": "AR", "type": "sale_invoice"})
    assert info is not None and (info.type, info.op) == ("arap", "voucher_redo")


def test_redo_is_in_openapi() -> None:
    made = _spec()["paths"][_PATH]["post"]
    assert made["summary"] == "重做应收应付凭证"
    assert made["operationId"] == "coArapVoucherRedo"


def test_redo_gate_refusal_keeps_the_read_only_view() -> None:
    # 凭证闸门拒绝（已审核等）时桥在 detail 里带只读视图，调用方照样能显示这张凭证。
    view = {
        "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 172, "pz_id": _PZ},
        "before": [{"inid": 1, "account": "112201", "digest": "销售", "debit": 113, "credit": 0, "qty": 0}],
        "rows_hash": _HASH,
        "bills": [{"type": "sale_invoice", "id": 1, "code": "SV001", "lines": []}],
        "current_accounts": {},
    }
    fake = FakeBridge()
    fake.error = to_api_error(409, {"ok": False, "code": "state_mismatch", "message": "此凭证已审核，不能修改", "detail": view})
    denied = _client(fake).post(_PATH, json=_redo(dry_run=True))
    assert denied.status_code == 409, denied.text
    error = denied.json()["error"]
    assert (error["code"], error["detail"]) == ("state_mismatch", view)


def test_redo_repair_conflict_keeps_legacy_message_without_rebuild() -> None:
    legacy = "请求参数无效：repair 只补完上次中断的重做，不能同时给 digest、income_accounts、opposite_accounts、line_digests、expect"
    fake = FakeBridge()
    for extra in (
        {"digest": "销售"},
        {"income_accounts": {"101": "600101"}},
        {"opposite_accounts": ["640101"]},
        {"line_digests": {"101": "销售"}},
        {"expect": {"rows_hash": _HASH}},
    ):
        denied = _client(fake).post(_PATH, json=_redo(repair=True, **extra))
        assert denied.status_code == 400, denied.text
        err = denied.json()["error"]
        assert err["field"] == "repair" and err["message"] == legacy
        assert "rebuild" not in err["message"]
    both = _client(fake).post(_PATH, json=_redo(repair=True, rebuild=True))
    assert both.status_code == 400, both.text
    assert both.json()["error"]["field"] == "repair"
    assert both.json()["error"]["message"] == "请求参数无效：repair 不能与 rebuild 同给"
    assert fake.calls == []


def test_redo_rebuild_allows_dry_run_without_expect_and_forwards_apply_with_expect() -> None:
    fake = FakeBridge()
    dry = _client(fake).post(_PATH, json=_redo(rebuild=True, dry_run=True))
    assert dry.status_code == 200, dry.text
    assert fake.calls[-1][1]["rebuild"] is True and fake.calls[-1][1]["dry_run"] is True
    assert "expect" not in fake.calls[-1][1]
    assert dry.json()["rebuild"] is True
    with _Up() as server:
        client = _wired(server.base_url)
        ok = client.post(_PATH, json=_redo(rebuild=True, expect={"rows_hash": _HASH, "after_hash": _AFTER_HASH}))
        assert ok.status_code == 200, ok.text
        sent = json.loads(server.httpd.hits[-1][2])
    assert set(sent) == _sealed("flag", "type", "pz_id", "rebuild", "expect", "caller", "caller_trust")
    assert sent["rebuild"] is True and sent["expect"] == {"rows_hash": _HASH, "after_hash": _AFTER_HASH}
    assert ok.json()["rebuild"] is True
