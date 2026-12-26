"""用真实的客户端库经 HTTP 调模拟桥：协议、状态规则、预演、幂等键。"""

from __future__ import annotations

import http.client
import json
import threading
import time
import unittest
from datetime import datetime

from co.client.u8co_client import U8Call, U8CoClient, VoucherDraft, VoucherGen
from co.client.u8co_crypto import SignedRequest, auth_headers, derive_keys
from co.client.u8co_errors import U8CoError
from co.simbridge.app import READS, WRITES, Simulator
from co.simbridge.errors import SimError
from co.simbridge.server import HOST, create_server
from co.simbridge.snapshot import is_write, routes
from co.simbridge.wire import Gate

SECRET = "11" * 32
YEAR = str(datetime.now().year)
ORDER, ORDER_LINE = 1000001, 1000002


def _call(**extra) -> U8Call:
    fields = {"acc": "801", "year": YEAR, "operator": "op001", "password": "demo", "date": f"{YEAR}-01-20"}
    return U8Call(**{**fields, **extra})


class SimCase(unittest.TestCase):
    def setUp(self) -> None:
        self.server = create_server(Simulator(), SECRET)
        worker = threading.Thread(target=self.server.serve_forever, kwargs={"poll_interval": 0.02}, daemon=True)
        worker.start()
        self.addCleanup(worker.join)
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)
        self.client = U8CoClient(f"http://{HOST}:{self.server.server_port}/u8co", SECRET)

    def post(self, route: str, /, **fields) -> dict:
        common = {"acc": "801", "year": YEAR, "operator": "op001", "password": "demo", "date": f"{YEAR}-01-20"}
        return self.client.call(f"/v1/{route}", {**common, **fields})

    def refused(self, code: str, route: str, /, **fields) -> U8CoError:
        with self.assertRaises(U8CoError) as caught:
            self.post(route, **fields)
        self.assertEqual(caught.exception.code, code)
        return caught.exception

    def raw(self, method: str, path: str, body: bytes = b"", headers: dict | None = None) -> tuple[int, dict]:
        conn = http.client.HTTPConnection(HOST, self.server.server_port, timeout=5)
        self.addCleanup(conn.close)
        conn.request(method, path, body=body, headers=headers or {})
        reply = conn.getresponse()
        return reply.status, json.loads(reply.read())


class ProtocolTest(SimCase):
    def test_health_is_unsigned_and_says_simulated(self) -> None:
        self.assertEqual(self.client.health(), {"ok": True, "version": "1", "simulated": True})

    def test_health_reports_the_signature_check_only_when_signed(self) -> None:
        k_mac, _ = derive_keys(SECRET)
        path = "/u8co/v1/health"
        headers = auth_headers(k_mac, SignedRequest("GET", path, b"", str(int(time.time())), "ef" * 16))
        plain = {"ok": True, "version": "1", "simulated": True}
        self.assertEqual(self.raw("GET", path, b"", headers), (200, {**plain, "auth": True}))
        self.assertEqual(self.raw("GET", path, b"", headers), (200, {**plain, "auth": False}))
        self.assertEqual(self.raw("GET", path, b"", {"X-U8co-Sig": "0" * 64}), (200, {**plain, "auth": False}))
        self.assertEqual(self.raw("GET", path), (200, plain))

    def test_listens_on_loopback_only(self) -> None:
        self.assertEqual(self.server.server_address[0], "127.0.0.1")

    def test_signature_nonce_and_time_window(self) -> None:
        k_mac, _ = derive_keys(SECRET)
        path, body = "/u8co/v1/meta", b"{}"
        denied = (401, {"ok": False, "code": "unauthorized", "message": "未授权"})
        self.assertEqual(self.raw("POST", path, body), denied)
        signed = SignedRequest("POST", path, body, str(int(time.time())), "ab" * 16)
        headers = auth_headers(k_mac, signed)
        self.assertEqual(self.raw("POST", path, b"{ }", headers), denied)
        self.assertEqual(self.raw("POST", path, body, headers)[0], 200)
        self.assertEqual(self.raw("POST", path, body, headers), denied)
        old = SignedRequest("POST", path, body, str(int(time.time()) - 200), "cd" * 16)
        self.assertEqual(self.raw("POST", path, body, auth_headers(k_mac, old)), denied)

    def test_login_checks_the_encrypted_password_and_the_account(self) -> None:
        self.assertEqual(self.client.login_check(_call())["operator_name"], "张三")
        for call, code in ((_call(password="x"), "login_failed"), (_call(acc="803"), "account_not_allowed")):
            with self.assertRaises(U8CoError) as caught:
                self.client.login_check(call)
            self.assertEqual(caught.exception.code, code)

    def test_unsupported_route_is_501_and_unknown_field_is_400(self) -> None:
        self.assertEqual(self.refused("not_simulated", "ia/post").status, 501)
        self.assertEqual(self.refused("not_simulated", "vouchers/load", type="transfer", id=1).status, 501)
        self.refused("bad_request", "vouchers/load", type="sale_order", id=1, extra=1)

    def test_sealed_password_must_decrypt(self) -> None:
        with self.assertRaises(SimError) as caught:
            Gate(SECRET).password("AAAA")
        self.assertEqual(caught.exception.status, 400)

    def test_route_tables_match_the_snapshot(self) -> None:
        self.assertTrue(all(is_write(route) for route in WRITES))
        self.assertFalse(any(is_write(route) for route in READS if route in routes()))

    def test_meta_is_the_static_snapshot(self) -> None:
        meta = self.client.meta()
        self.assertTrue(meta["features"]["simulated"])
        self.assertIn("vouchers/create", meta["features"]["simulated_routes"])


class VoucherTest(SimCase):
    def test_order_to_invoice_and_back(self) -> None:
        self.refused("state_mismatch", "vouchers/update", type="sale_order", id=ORDER, head={"cmemo": "示例"})
        lines = [{"source_line_id": ORDER_LINE, "quantity": 61}]
        self.refused("state_mismatch", "vouchers/generate", type="dispatch", id=ORDER, lines=lines)
        lines[0]["quantity"] = 60
        dispatch = self.client.generate_voucher(_call(doc_id=ORDER), VoucherGen("dispatch", {}, lines))
        self.assertEqual((dispatch["source_type"], dispatch["source_id"], dispatch["lines"]), ("sale_order", ORDER, 1))
        loaded = self.client.load_voucher(_call(doc_id=ORDER), "sale_order")
        self.assertEqual(loaded["lines"][0]["ifhquantity"], "100")
        row = self.client.load_voucher(_call(doc_id=dispatch["id"]), "dispatch")["lines"][0]
        source = {"source_line_id": int(row["idlsid"]), "quantity": 60}
        ask = {"type": "sale_invoice", "id": dispatch["id"], "lines": [source]}
        self.refused("state_mismatch", "vouchers/generate", **ask)
        self.post("dispatches/verify", id=dispatch["id"], action="verify")
        invoice = self.post("vouchers/generate", **ask)
        self.refused("state_mismatch", "vouchers/verify", type="dispatch", id=dispatch["id"], action="unverify")
        self.post("vouchers/delete", type="sale_invoice", id=invoice["id"])
        self.post("vouchers/verify", type="dispatch", id=dispatch["id"], action="unverify")
        self.assertTrue(self.post("vouchers/delete", type="dispatch", id=dispatch["id"])["deleted"])
        self.refused("not_found", "vouchers/load", type="dispatch", id=dispatch["id"])

    def test_purchase_receipt(self) -> None:
        lines = [{"source_line_id": 1000009, "quantity": 200}]
        receipt = self.post("vouchers/generate", type="purchase_in", id=1000008, lines=lines)
        loaded = self.post("vouchers/load", type="purchase_in", id=receipt["id"])
        self.assertEqual(loaded["lines"][0]["iquantity"], "200")
        self.refused("state_mismatch", "vouchers/generate", type="purchase_in", id=1000008, lines=lines)

    def test_create_update_and_field_checks(self) -> None:
        draft = VoucherDraft("sale_order", {"cCusCode": "C900001"}, [{"cInvCode": "I0001", "iQuantity": 1.5}])
        made = self.client.create_voucher(_call(), draft)
        line = self.post("vouchers/load", type="sale_order", id=made["id"])["lines"][0]
        self.assertEqual((line["cinvcode"], line["iquantity"]), ("I0001", "1.5"))
        changes = [{"op": "update", "line_id": int(line["isosid"]), "iquantity": 2}]
        changes.append({"op": "add", "cinvcode": "I0002", "iquantity": 3})
        changed = self.post("vouchers/update", type="sale_order", id=made["id"], lines=changes)
        self.assertEqual(changed["lines"], 2)
        rows = [{"cinvcode": "I0009", "iquantity": 1}]
        ask = {"type": "sale_order", "head": {"ccuscode": "C900001"}}
        self.assertEqual(self.refused("bad_request", "vouchers/create", **ask, lines=rows).field, "lines.0.cinvcode")
        head = {"ccuscode": "C900001", "cverifier": "x"}
        self.assertEqual(
            self.refused("bad_request", "vouchers/create", type="sale_order", head=head, lines=rows).field,
            "head.cverifier",
        )

    def test_failed_update_changes_nothing(self) -> None:
        before = self.post("vouchers/load", type="sale_order", id=1000004)
        lines = [{"op": "delete", "line_id": 1000005}]
        self.refused("bad_request", "vouchers/update", type="sale_order", id=1000004, head={"cmemo": "甲"}, lines=lines)
        self.assertEqual(self.post("vouchers/load", type="sale_order", id=1000004), before)

    def test_list_search_and_increment(self) -> None:
        first = self.post("vouchers/list", type="sale_order", limit=1)
        self.assertEqual((len(first["items"]), first["next"]), (1, ORDER))
        rest = self.post("vouchers/list", type="sale_order", after=first["next"])
        self.assertEqual([row["id"] for row in rest["items"]], [1000004])
        self.assertIsNone(rest["next"])
        self.post("vouchers/verify", type="sale_order", id=1000004, action="verify")
        changed = self.post("vouchers/list", type="sale_order", changed_since=first["watermark"])
        self.assertEqual([row["id"] for row in changed["items"]], [1000004])
        newest = self.post("vouchers/search", type="sale_order", order="desc", limit=1)
        self.assertEqual((newest["items"][0]["id"], newest["items"][0]["partner_name"]), (1000004, "示例客户乙"))
        older = self.post("vouchers/search", type="sale_order", order="desc", after=newest["next"])
        self.assertEqual([row["id"] for row in older["items"]], [ORDER])
        self.refused("not_simulated", "vouchers/search", type="sale_order", source_type="sale_quote", source_id=1)

    def test_accounts_are_separate(self) -> None:
        self.assertEqual(self.post("vouchers/list", acc="802", type="sale_order")["items"], [])


class WriteRulesTest(SimCase):
    def test_dry_run_writes_nothing(self) -> None:
        lines = [{"source_line_id": ORDER_LINE, "quantity": 1}]
        reply = self.post("vouchers/generate", type="dispatch", id=ORDER, lines=lines, dry_run=True)
        self.assertEqual((reply["mode"], [doc["type"] for doc in reply["docs"]]), ("rollback", ["sale_order", "dispatch"]))
        self.assertEqual(reply["docs"][1]["lines"][0]["iquantity"], 1)
        self.assertEqual(len(self.post("vouchers/list", type="dispatch")["items"]), 1)
        gone = self.post("vouchers/delete", type="sale_order", id=1000004, dry_run=True)
        self.assertEqual(gone["docs"][0]["state"], "deleted")
        self.refused("bad_request", "vouchers/delete", type="sale_order", id=1000004, dry_run=True, idempotency_key="a")

    def test_idempotency_key(self) -> None:
        ask = {"type": "sale_order", "id": 1000004, "action": "verify", "idempotency_key": "key-1"}
        first = self.post("vouchers/verify", **ask)
        self.assertEqual(self.post("vouchers/verify", **ask), first)
        self.refused("idempotency_mismatch", "vouchers/verify", **{**ask, "action": "unverify"})
        look = {"route": "/u8co/v1/vouchers/verify", "idempotency_key": "key-1"}
        self.assertEqual(self.post("idempotency/get", **look)["response"], first)
        self.assertFalse(self.post("idempotency/get", **look, operator="op002")["found"])

    def test_refused_write_does_not_take_the_key(self) -> None:
        ask = {"type": "sale_order", "id": 1000004, "idempotency_key": "key-2"}
        self.refused("state_mismatch", "vouchers/verify", **ask, action="unverify")
        self.assertTrue(self.post("vouchers/verify", **ask, action="verify")["ok"])


class LedgerTest(SimCase):
    LINES = [{"account": "6601", "digest": "示例", "debit": 10.5}, {"account": "1002", "digest": "示例", "credit": 10.5}]

    def test_voucher_states(self) -> None:
        made = self.post("gl/vouchers/create", head={"sign": "转"}, lines=self.LINES)
        key = {name: made[name] for name in ("period", "sign", "no")}
        self.assertEqual(key, {"period": 1, "sign": "转", "no": 1})
        self.assertTrue(self.post("gl/vouchers/verify", **key)["state"]["verified"])
        self.refused("state_mismatch", "gl/vouchers/update", **key, head={"sign": "转"}, lines=self.LINES)
        self.refused("state_mismatch", "gl/vouchers/void", **key)
        self.post("gl/vouchers/unverify", **key)
        self.refused("state_mismatch", "gl/vouchers/delete", **key)
        self.post("gl/vouchers/void", **key)
        self.assertTrue(self.post("gl/vouchers/delete", **key)["deleted"])
        self.refused("not_found", "gl/vouchers/load", **key)

    def test_fiscal_year_is_the_login_year(self) -> None:
        made = self.post("gl/vouchers/create", head={"sign": "转"}, lines=self.LINES)
        key = {name: made[name] for name in ("period", "sign", "no")}
        before = f"{int(YEAR) - 1}-01-20"
        self.refused("not_found", "gl/vouchers/load", date=before, **key)
        self.refused("not_found", "gl/vouchers/void", date=before, **key)
        self.assertEqual(self.post("gl/vouchers/list", date=before)["items"], [])
        other = self.post("gl/vouchers/create", date=before, head={"sign": "转"}, lines=self.LINES)
        self.assertEqual(other["no"], 1)
        self.assertEqual(self.post("gl/vouchers/load", date=before, **key)["voucher"]["date"], before)
        self.assertEqual(self.post("gl/vouchers/load", **key)["voucher"]["date"], f"{YEAR}-01-20")

    def test_balance_list_and_dry_run(self) -> None:
        uneven = [self.LINES[0], {**self.LINES[1], "credit": 10}]
        self.refused("bad_request", "gl/vouchers/create", head={"sign": "转"}, lines=uneven)
        dry = self.post("gl/vouchers/create", head={"sign": "转"}, lines=self.LINES, dry_run=True)
        self.assertEqual((dry["mode"], dry["docs"]), ("validate", []))
        listed = self.post("gl/vouchers/list", period_from=1, period_to=1)
        self.assertEqual([(row["sign"], row["debit_total"]) for row in listed["items"]], [("付", 100)])


class ArchiveTest(SimCase):
    def test_get_and_list(self) -> None:
        self.assertEqual(self.post("archives/get", archive="customer", code="C900001")["fields"]["name"], "示例客户甲")
        first = self.post("archives/list", archive="inventory", limit=2)
        self.assertEqual(first["next"], "I0002")
        self.assertEqual(len(self.post("archives/list", archive="inventory", after="I0002")["items"]), 1)
        self.refused("not_simulated", "archives/list", archive="currency")
        self.refused("not_simulated", "archives/create", archive="customer", code="C900009", fields={"name": "x"})
        many = self.post("archives/get_many", archive="vendor", codes=["S900001", "S900009"])
        self.assertEqual(many["items"][1]["error"]["code"], "not_found")


if __name__ == "__main__":
    unittest.main()
