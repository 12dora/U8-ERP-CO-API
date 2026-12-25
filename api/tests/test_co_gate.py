"""CO gates. The fake bridge is never a socket to the Windows host."""

from tests.gate_arap_voucher import ARAP_VOUCHER_BUILDERS
from tests.gate_builders import EXTRA_BUILDERS, _flow
from tests.gate_customer import CUSTOMER_BUILDERS
from tests.support import base_claims, entry, make_client
from u8co_api.co_clock import login_defaults
from u8co_api.errors import ApiError

_SECRET = "sentinel-not-a-password"
_HEX = "11" * 32
_LOCAL = "http://127.0.0.1:9/u8co"


class FakeBridge:
    def __init__(self) -> None:
        self.calls: list[tuple[str, dict]] = []
        self.error: ApiError | None = None

    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        return bridge_body(path, payload)

    def health(self) -> dict:
        if self.error is not None:
            raise self.error
        return {"ok": True, "version": "test"}


def _verified(payload: dict) -> dict:
    return {
        "ok": True,
        "acc": payload["acc"],
        "id": payload["id"],
        "action": payload["action"],
        "verified_by": "张三",
        "verified_at": "2026-09-27T00:00:00",
    }


def bridge_body(path: str, payload: dict) -> dict:
    builder = _BUILDERS.get(path)
    if builder is not None:
        return builder(payload)
    if path.startswith("/v1/workflow/"):
        return _flow(payload)
    return {"ok": True}


def _login_out(payload: dict) -> dict:
    return {"ok": True, "operator": payload["operator"], "operator_name": "张三"}


def _voucher_verify(payload: dict) -> dict:
    data = _verified(payload)
    data["type"] = payload["type"]
    if payload.get("type") == "transfer" and payload.get("action") == "verify":
        data["generated"] = [{"type": "other_out", "id": 8}, {"type": "other_in", "id": 9}]
    return data


def _doc_state() -> dict:
    return {"verified": False, "verifier": "", "verified_at": ""}


def _loaded(payload: dict) -> dict:
    return {
        "ok": True,
        "type": payload.get("type", "other_in"),
        "id": payload.get("id", 1),
        "code": "0000000001",
        "head": {"cCode": "0000000001"},
        "lines": [{"cInvCode": "A", "iQuantity": "1"}],
        "state": _doc_state(),
    }


def _created(payload: dict) -> dict:
    return {"ok": True, "type": payload["type"], "id": 1, "code": "0000000001", "state": _doc_state()}


def _deleted(payload: dict) -> dict:
    return {"ok": True, "type": payload["type"], "id": payload["id"], "deleted": True}


def _edited(payload: dict) -> dict:
    return {
        "ok": True,
        "type": payload["type"],
        "id": payload["id"],
        "code": "0000000001",
        "state": _doc_state(),
        "lines": 2,
    }


_SOURCE_OF = {
    "dispatch": "sale_order",
    "sale_out": "dispatch",
    "purchase_in": "purchase_order",
    "sale_invoice": "dispatch",
    "material_out": "production_order",
    "product_in": "qm_product_check",
    "purchase_invoice": "purchase_in",
    "arrival": "purchase_order",
    # 采购退货单缺省参照原蓝字到货单。
    "purchase_return": "arrival",
    # 退货单参照原蓝字发货单。
    "sale_return": "dispatch",
    # 报检单参照到货单或生产订单，检验单参照报检单。
    "qm_incoming_inspect": "arrival",
    "qm_product_inspect": "production_order",
    "qm_incoming_check": "qm_incoming_inspect",
    "qm_product_check": "qm_product_inspect",
    # 不良品处理单参照检验单。
    "qm_incoming_reject": "qm_incoming_check",
    "qm_product_reject": "qm_product_check",
    # 调拨单参照调拨申请单；销售订单参照销售报价单。
    "transfer": "transfer_request", "sale_order": "sale_quote", "arrival_reject": "arrival", "qm_other_check": "qm_other_inspect",
    # 采购结算单参照采购发票；生产订单参照销售订单（ATO）；领料申请单参照生产订单。
    "purchase_settle": "purchase_invoice", "production_order": "sale_order", "material_app": "production_order",
}


def _generated_doc(payload: dict) -> dict:
    # 多张发货单：source_id 是第一张，另给 source_ids；合并检验没有 id，source_ids 照请求。
    sources = payload.get("sources") or [{"id": payload.get("id", 7)}]
    saved = {**_edited({**payload, "id": 42}), "source_id": sources[0]["id"]}
    saved["source_type"] = payload.get("source_type") or _SOURCE_OF[payload["type"]]
    if "sources" in payload or "source_ids" in payload:
        saved["source_ids"] = payload.get("source_ids") or [one["id"] for one in sources]
    return saved


def _closed(payload: dict) -> dict:
    shut = payload["action"] == "close"
    ids = payload.get("line_ids") or [1]
    stamp = "2026-09-27 12:00:00" if shut else ""
    return {
        "ok": True,
        "type": payload["type"],
        "id": payload["id"],
        "action": payload["action"],
        "closed": shut,
        "closed_by": "张三" if shut else "",
        "closed_at": stamp,
        "lines": [{"line_id": item, "closed": shut} for item in ids],
    }


def _arc_key(payload: dict) -> dict:
    return {"ok": True, "archive": payload["archive"], "code": payload["code"]}


def _arc_deleted(payload: dict) -> dict:
    data = _arc_key(payload)
    data["deleted"] = True
    return data


def _arc_got(payload: dict) -> dict:
    data = _arc_key(payload)
    data["fields"] = {"name": "客户甲", "abbrname": "甲", "ccusmngtypecode": "999"}
    return data


def _arc_listed(_payload: dict) -> dict:
    items = [{"code": "C900001", "name": "客户甲", "class_code": "C90", "ufts": "25131156"}]
    return {"ok": True, "items": items, "next": "C900001", "watermark": "25131155"}


def _voucher_listed(payload: dict) -> dict:
    items = [{"id": 1, "code": "0000000001", "ufts": "25131156", "verified": 0}]
    return {"ok": True, "type": payload["type"], "items": items, "next": 1, "watermark": "25131155"}


def _stock(_payload: dict) -> dict:
    row = {"id": 20, "wh_code": "01", "inv_code": "INV0001", "batch": "20260801", "qty": "120"}
    row["qty_available"] = "120"
    return {"ok": True, "items": [row], "next": 20, "watermark": "25131155"}


def _moves(_payload: dict) -> dict:
    row = {"id": 30, "doc_type": "other_out", "doc_id": 5, "direction": "out", "position": "A1", "qty": "2"}
    return {"ok": True, "items": [row], "next": None, "watermark": "25131155"}


def _serials(_payload: dict) -> dict:
    row = {"id": 40, "sn": "SN0001", "inv_code": "INV0001", "state": "2", "state_name": "在库"}
    return {"ok": True, "items": [row], "next": None}


def _serial_history(_payload: dict) -> dict:
    row = {"source": "ST_SNDetail_OtherIN", "doc_type": "other_in", "doc_id": "5", "inv_code": "INV0001"}
    return {"ok": True, "items": [row]}


def _locked(payload: dict) -> dict:
    locking = payload["action"] == "lock"
    return {
        "ok": True,
        "type": payload["type"],
        "id": payload["id"],
        "action": payload["action"],
        "locked": locking,
        "locker": "张三" if locking else "",
    }


def _composed(payload: dict) -> dict:
    # 复合写入（test_co_compose）：按步调用对应路由的假桥构造器回显结果，满足各步骤单路由 out_model；预演回 dry_run="rollback"。
    out = []
    for step in payload["steps"]:
        step_payload = {key: payload[key] for key in ("acc", "operator", "date", "year") if key in payload}
        step_payload.update(step.get("body") or {})
        if isinstance(step_payload.get("id"), dict):
            step_payload["id"] = 1
        item: dict = {"path": step["path"], "result": bridge_body(f"/v1/{step['path']}", step_payload)}
        if "as" in step:
            item["as"] = step["as"]
        out.append(item)
    reply: dict = {"ok": True, "steps": out}
    if payload.get("dry_run") is True:
        reply["dry_run"] = "rollback"
    return reply


_BUILDERS = {
    **EXTRA_BUILDERS,
    "/v1/archives/get": _arc_got,
    "/v1/archives/list": _arc_listed,
    "/v1/archives/create": _arc_key,
    "/v1/archives/update": _arc_key,
    "/v1/archives/delete": _arc_deleted,
    **CUSTOMER_BUILDERS,
    "/v1/vouchers/list": _voucher_listed,
    "/v1/stock/current": _stock,
    "/v1/stock/position_moves": _moves,
    "/v1/stock/serials": _serials,
    "/v1/stock/serial_history": _serial_history,
    "/v1/health": lambda _payload: {"ok": True, "version": "test"},
    "/v1/login-check": _login_out,
    "/v1/sale-orders/verify": _verified,
    "/v1/dispatches/verify": _verified,
    "/v1/vouchers/verify": _voucher_verify,
    "/v1/vouchers/load": _loaded,
    "/v1/vouchers/create": _created,
    "/v1/vouchers/delete": _deleted,
    "/v1/vouchers/update": _edited,
    "/v1/vouchers/close": _closed,
    "/v1/vouchers/generate": _generated_doc,
    # 销售订单 / 采购订单锁定、解锁（test_co_lock）。
    "/v1/vouchers/lock": _locked,
    **ARAP_VOUCHER_BUILDERS,
    # 幂等结果查询（test_co_idem_get）。
    "/v1/idempotency/get": lambda _payload: {"ok": True, "found": False},
    # 字段标签、单据查询、批量读取（test_co_lookup_routes）。
    "/v1/meta/fields": lambda payload: {"ok": True, "type": payload.get("type"), "head": [], "lines": []},
    "/v1/vouchers/search": lambda payload: {"ok": True, "type": payload["type"], "items": []},
    "/v1/vouchers/load_many": lambda payload: {"ok": True, "type": payload["type"], "items": []},
    "/v1/vouchers/parity": lambda payload: {"ok": True, "type": payload["type"], "items": [], "missing": []},
    "/v1/archives/get_many": lambda payload: {"ok": True, "archive": payload["archive"], "items": []},
    "/v1/transactions": _composed,
}




def _login(**extra) -> dict:
    body = {"acc": "803", "operator": "op001", "password": _SECRET}
    body.update(extra)
    return body


def _client(fake=None, claims=None, auth=True, **flags):
    enabled = flags.pop("co_enabled", True)
    configured = flags.pop("co_configured", True)
    accounts = flags.pop("co_accounts", ("803",))
    if claims is None:
        claims = base_claims(u8co_write=True)
    client = make_client(
        claims=claims,
        auth=auth,
        enabled=enabled,
        accounts=accounts,
        bridge_secret=_HEX if configured else "",
        bridge_url=_LOCAL,
        **flags,
    )
    bridge = fake if fake is not None else FakeBridge()
    client.app.state.co_bridge = bridge
    return client


def test_missing_token_is_401():
    client = _client(auth=False)
    denied = client.post("/v1/co/login-check", json=_login())
    assert denied.status_code == 401
    assert denied.headers["www-authenticate"] == "Bearer"
    assert client.app.state.co_bridge.calls == []


def test_claim_must_be_true():
    missing = _client(claims=base_claims())
    denied = missing.post("/v1/co/login-check", json=_login())
    assert denied.status_code == 403
    assert denied.json()["error"]["message"] == "无权使用 CO 接口"
    false_claim = _client(claims=base_claims(u8co_write=False))
    assert false_claim.post("/v1/co/login-check", json=_login()).status_code == 403
    text = _client(claims=base_claims(u8co_write="true"))
    assert text.post("/v1/co/login-check", json=_login()).status_code == 403
    assert missing.app.state.co_bridge.calls == []


def test_disabled_is_404_before_the_bridge():
    fake = FakeBridge()
    client = _client(fake, co_enabled=False)
    denied = client.post("/v1/co/login-check", json=_login())
    assert denied.status_code == 404
    assert fake.calls == []


def test_unconfigured_is_503_before_the_bridge():
    fake = FakeBridge()
    client = _client(fake, co_configured=False)
    denied = client.post("/v1/co/login-check", json=_login())
    assert denied.status_code == 503
    assert denied.json()["error"]["code"] == "unavailable"
    assert fake.calls == []


def test_account_outside_allowlist_does_not_call():
    fake = FakeBridge()
    client = _client(fake)
    denied = client.post("/v1/co/login-check", json=_login(acc="001"))
    assert denied.status_code == 403
    assert denied.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []


def test_token_accounts_are_ignored_without_an_accounts_claim():
    fake = FakeBridge()
    claims = base_claims(u8co_accounts=["001"], u8co_write=True)
    client = _client(fake, claims=claims)
    ok = client.post("/v1/co/login-check", json=_login())
    assert ok.status_code == 200
    assert fake.calls[0][1]["acc"] == "803"


def test_accounts_claim_narrows_the_allowlist():
    fake = FakeBridge()
    trust = (entry(accounts_claim="u8co_accounts"),)
    narrow = _client(fake, claims=base_claims(u8co_accounts=["902"], u8co_write=True), trust=trust)
    denied = narrow.post("/v1/co/login-check", json=_login())
    assert denied.status_code == 403
    assert denied.json()["error"]["code"] == "account_not_allowed"
    missing = _client(fake, claims=base_claims(u8co_write=True), trust=trust)
    assert missing.post("/v1/co/login-check", json=_login()).status_code == 403
    text = _client(fake, claims=base_claims(u8co_accounts="803 902", u8co_write=True), trust=trust)
    assert text.post("/v1/co/login-check", json=_login()).status_code == 200
    both = _client(fake, claims=base_claims(u8co_accounts=["803", "001"], u8co_write=True), trust=trust)
    assert both.post("/v1/co/login-check", json=_login(acc="001")).status_code == 403
    assert len(fake.calls) == 1


def test_empty_allowlist_denies_every_account():
    fake = FakeBridge()
    client = _client(fake, co_accounts=())
    denied = client.post("/v1/co/login-check", json=_login())
    assert denied.status_code == 403
    assert denied.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []


def test_date_and_year_default_from_the_login_date():
    fake = FakeBridge()
    client = _client(fake)
    ok = client.post("/v1/co/login-check", json=_login())
    assert ok.status_code == 200
    payload = fake.calls[0][1]
    date, year = login_defaults()
    assert payload["date"] == date
    assert payload["year"] == year
    dated = client.post("/v1/co/login-check", json=_login(date="2024-03-01"))
    assert dated.status_code == 200
    assert fake.calls[1][1]["date"] == "2024-03-01"
    assert fake.calls[1][1]["year"] == "2024"
