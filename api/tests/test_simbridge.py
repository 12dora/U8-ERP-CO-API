"""API 经 HTTP 调模拟桥（co/simbridge）的端到端测试：请求、签名、响应模型和错误映射都走真实代码。"""

import sys
import threading
from datetime import datetime
from pathlib import Path

import pytest

from tests.support import base_claims, make_client
from u8co_api.bridge_state import state_of
from u8co_api.co_client import CoBridge

ROOT = Path(__file__).resolve().parents[2]
sys.path.append(str(ROOT))

from co.simbridge.app import READS, WRITES, Simulator  # noqa: E402  仓库根目录要先加进 sys.path
from co.simbridge.server import create_server  # noqa: E402

_SECRET = "11" * 32
_DATE = f"{datetime.now().year}-01-20"
_ORDER, _ORDER_LINE = 1000001, 1000002


@pytest.fixture
def api():
    server = create_server(Simulator(), _SECRET)
    worker = threading.Thread(target=server.serve_forever, kwargs={"poll_interval": 0.02}, daemon=True)
    worker.start()
    url = f"http://127.0.0.1:{server.server_port}/u8co"
    flags = {"enabled": True, "accounts": ("801", "802"), "bridge_secret": _SECRET, "bridge_url": url}
    client = make_client(claims=base_claims(u8co_write=True), **flags)
    assert isinstance(client.app.state.co_bridge, CoBridge)
    yield client
    server.shutdown()
    server.server_close()
    worker.join()


def _post(api, route: str, status: int = 200, headers: dict | None = None, **fields) -> dict:
    body = {"acc": "801", "operator": "op001", "password": "demo", "date": _DATE, **fields}
    reply = api.post(f"/v1/co/{route}", json=body, headers=headers or {})
    assert reply.status_code == status, reply.text
    return reply.json()


def test_health_and_meta_say_simulated(api):
    assert api.get("/v1/co/health").json()["simulated"] is True
    meta = api.get("/v1/co/meta").json()
    assert set(meta["features"]["simulated_routes"]) >= {*READS, *WRITES}
    sets = api.get("/v1/co/meta/accounts").json()["accounts"]
    assert [item["acc"] for item in sets] == ["801", "802"]


def test_health_state_follows_the_shared_secret(api):
    good = api.app.state.co_bridge
    assert state_of(good.health_status()) == "ok"
    other = CoBridge(f"http://127.0.0.1:{good._parts.port}/u8co", "22" * 32)
    assert state_of(other.health_status()) == "refused"
    api.app.state.co_bridge = other
    reply = api.get("/v1/co/health")
    assert (reply.status_code, reply.json()["ok"], reply.json()["bridge"]) == (200, True, "refused")


def test_real_bridge_health_has_no_simulated_field(api):
    api.app.state.co_bridge.health = lambda: {"ok": True, "version": "1", "simulated": "yes"}
    assert "simulated" not in api.get("/v1/co/health").json()


def test_login_and_account_errors(api):
    assert _post(api, "login-check")["operator_name"] == "张三"
    assert _post(api, "login-check", 422, password="x")["error"]["code"] == "login_failed"
    assert _post(api, "login-check", 403, acc="803")["error"]["code"] == "account_not_allowed"


def test_order_to_invoice(api):
    lines = [{"source_line_id": _ORDER_LINE, "quantity": 60}]
    ask = {"type": "dispatch", "id": _ORDER, "lines": lines}
    dry = _post(api, "vouchers/generate", **ask, dry_run=True)
    assert (dry["mode"], [doc["type"] for doc in dry["docs"]]) == ("rollback", ["sale_order", "dispatch"])
    key = {"Idempotency-Key": "order-1"}
    made = _post(api, "vouchers/generate", headers=key, **ask)
    assert _post(api, "vouchers/generate", headers=key, **ask) == made
    found = _post(api, "idempotency/get", path="/v1/co/vouchers/generate", key="order-1")
    assert found["response"]["id"] == made["id"]
    assert _post(api, "vouchers/verify", type="dispatch", id=made["id"], action="verify")["verified_by"] == "张三"
    row = _post(api, "vouchers/load", type="dispatch", id=made["id"])["lines"][0]
    source = {"source_line_id": int(row["idlsid"]), "quantity": 60}
    invoice = _post(api, "vouchers/generate", type="sale_invoice", id=made["id"], lines=[source])
    assert invoice["source_type"] == "dispatch"
    error = _post(api, "vouchers/verify", 409, type="dispatch", id=made["id"], action="unverify")["error"]
    assert error["code"] == "state_mismatch"


def test_purchase_order_to_receipt(api):
    head = {"cvencode": "S900001"}
    order = _post(api, "vouchers/create", type="purchase_order", head=head, lines=[{"cinvcode": "I0003", "iquantity": 5}])
    _post(api, "vouchers/update", type="purchase_order", id=order["id"], head={"cmemo": "示例备注"})
    _post(api, "vouchers/verify", type="purchase_order", id=order["id"], action="verify")
    row = _post(api, "vouchers/load", type="purchase_order", id=order["id"])["lines"][0]
    lines = [{"source_line_id": int(row["id"]), "quantity": 5}]
    receipt = _post(api, "vouchers/generate", type="purchase_in", id=order["id"], head={"cwhcode": "01"}, lines=lines)
    assert _post(api, "vouchers/delete", type="purchase_in", id=receipt["id"])["deleted"] is True


def test_reads(api):
    listed = _post(api, "vouchers/list", type="sale_order", filter={"verified": False}, limit=5)
    assert [row["id"] for row in listed["items"]] == [1000004]
    found = _post(api, "vouchers/search", type="sale_order", partner="C900001", order="desc")
    assert (found["order_applied"], [row["id"] for row in found["items"]]) == (True, [_ORDER])
    many = _post(api, "vouchers/load_many", type="sale_order", ids=[_ORDER, 5])
    assert many["items"][1]["error"]["code"] == "not_found"
    assert _post(api, "archives/get", archive="customer", code="C900001")["fields"]["name"] == "示例客户甲"
    assert len(_post(api, "archives/list", archive="inventory", code_prefix="I0")["items"]) == 3
    assert len(_post(api, "archives/get_many", archive="vendor", codes=["S900001"])["items"]) == 1


def test_ledger(api):
    lines = [{"account": "6601", "digest": "示例", "debit": 10}, {"account": "1002", "digest": "示例", "credit": 10}]
    made = _post(api, "gl/vouchers/create", head={"sign": "转"}, lines=lines)
    key = {name: made[name] for name in ("period", "sign", "no")}
    _post(api, "gl/vouchers/update", **key, head={"sign": "转"}, lines=lines)
    assert _post(api, "gl/vouchers/verify", **key)["state"]["verified"] is True
    assert _post(api, "gl/vouchers/void", 409, **key)["error"]["code"] == "state_mismatch"
    for step in ("unverify", "void", "unvoid", "void", "delete"):
        _post(api, f"gl/vouchers/{step}", **key)
    assert len(_post(api, "gl/vouchers/list", period_from=1, period_to=12)["items"]) == 1


def test_unsupported_route_keeps_its_code(api):
    error = _post(api, "stock/current", 501)["error"]
    assert (error["code"], error["retryable"]) == ("not_simulated", False)
