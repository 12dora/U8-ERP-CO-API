"""技能的示例程序对着一个小的假服务运行：不重复写入、判断不了就停下、读回核对、验签。只用标准库。

同一组场景也能跑 C# 示例：环境变量 SKILL_EXAMPLE 给出运行它的命令（如 dotnet U8CoExample.dll），缺省是 Python 示例。
"""

from __future__ import annotations

import base64
import contextlib
import hashlib
import hmac
import json
import os
import shlex
import socket
import subprocess
import sys
import tempfile
import threading
import time
import types
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

SOURCE = Path(__file__).resolve().parents[2] / "skills/u8co-api/references/u8co_example.py"
COMMAND = shlex.split(os.environ.get("SKILL_EXAMPLE", "")) or [sys.executable, str(SOURCE)]
ORDER = {"head": {"ccuscode": "C900001", "cdepcode": "D901", "cstcode": "01", "ddate": "2026-01-15"},
         "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxunitprice": 1.13}]}
DONE = {"ok": True, "type": "sale_order", "id": 2, "code": "0000000002"}
SAVED = {"ok": True, "type": "sale_order", "id": 2, "code": "0000000002",
         "head": {"ccuscode": "C900001", "cdepcode": "D901", "cstcode": "01", "ddate": "2026-01-15"},
         "lines": [{"cinvcode": "I0001", "iquantity": "10.000000", "itaxunitprice": "1.130000"}]}
PREVIEW = {"ok": True, "dry_run": True, "mode": "rollback", "type": "sale_order",
           "docs": [{"type": "sale_order", "id": 2, "state": "exists", "head": {"ccuscode": "C900001"},
                     "lines": [{"cinvcode": "I0001"}], "lines_total": 1}]}
NOT_FOUND = {"ok": True, "found": False}
UNKNOWN = {"ok": True, "found": True, "state": "outcome_unknown", "response": {"error": {"message": "单号 0000000002"}}}
LOST = object()  # 不回应答，直接断开


def refused(status: int, code: str, retryable: bool = False, after: int = 0, **more: object) -> tuple:
    return status, {"error": {"code": code, "message": "示例", "retryable": retryable, **more}}, after


class Server(ThreadingHTTPServer):
    """按脚本应答：writes 是各次正式写入的应答，orders 是当天该客户的订单。记录收到的写请求。"""

    daemon_threads = True

    def __init__(self) -> None:
        super().__init__(("127.0.0.1", 0), Handler)
        self.orders, self.writes, self.lookups, self.loaded, self.preview = [1], [DONE], [NOT_FOUND], SAVED, PREVIEW
        self.appears: list[int] = []  # 第一次写请求之后别人新增的订单
        self.sent: list[tuple[str, dict]] = []
        self.requests: list[tuple[str, dict]] = []
        self.arrived, self.release = threading.Event(), threading.Event()
        self.release.set()

    def answer(self, route: str, body: dict, key: str | None) -> object:
        self.requests.append((route, body))
        if route == "vouchers/search":
            at = body.get("after", 0)  # 每页一张，示例要自己翻页
            return {"ok": True, "items": [{"id": one} for one in self.orders[at:at + 1]],
                    **({"next": at + 1} if at + 1 < len(self.orders) else {})}
        if route == "idempotency/get":
            return self.lookups.pop(0) if len(self.lookups) > 1 else self.lookups[0]
        if route == "vouchers/load":
            return self.loaded
        if body.get("dry_run"):
            return self.preview
        self.sent.append((key or "", body))
        self.arrived.set()
        self.release.wait(20)
        self.orders = self.orders + self.appears
        return self.writes.pop(0)


class Handler(BaseHTTPRequestHandler):
    server: Server

    def do_POST(self) -> None:
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        step = self.server.answer(self.path.removeprefix("/v1/co/"), body, self.headers.get("Idempotency-Key"))
        if step is LOST:
            self.close_connection = True
            return
        status, reply, after = step if isinstance(step, tuple) else (200, step, 0)
        data = reply.encode() if isinstance(reply, str) else json.dumps(reply).encode()
        self.send_response(status)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Retry-After", str(after))
        self.end_headers()
        with contextlib.suppress(OSError):
            self.wfile.write(data)

    def log_message(self, *args: object) -> None:
        pass


class Case(unittest.TestCase):
    def setUp(self) -> None:
        self.server = Server()
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.order = Path(folder.name) / "order.json"
        self.state = Path(folder.name) / "order.json.state.json"
        self.write_order(ORDER)
        self.env = {"U8CO_URL": f"http://127.0.0.1:{self.server.server_port}/", "U8CO_TOKEN": "demo-token", "U8CO_ACC": "801",
                    "U8CO_OPERATOR": "op001", "U8CO_PASSWORD": "demo-password"}

    def write_order(self, order: dict | str) -> None:
        self.order.write_text(order if isinstance(order, str) else json.dumps(order), encoding="utf-8")

    def start(self, *args: str) -> subprocess.Popen:
        kept = {name: value for name, value in os.environ.items() if not name.startswith("U8CO_")}
        return subprocess.Popen([*COMMAND, str(self.order), *args], env={**kept, "PYTHONIOENCODING": "utf-8", **self.env},
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE)

    def finish(self, process: subprocess.Popen) -> tuple[int, str]:
        out, err = process.communicate(timeout=60)
        return process.returncode, (out + err).decode("utf-8")

    def run_example(self, *args: str, code: int) -> str:
        actual, text = self.finish(self.start(*args))
        self.assertEqual(actual, code, text)
        return text

    def preview(self) -> None:
        self.run_example(code=4)  # 当天已有订单 1

    def commit(self, code: int = 0) -> str:
        return self.run_example("--commit", code=code)

    def change_env(self, name: str, value: str) -> None:
        self.env = {**self.env, name: value}

    def record(self) -> dict:
        return json.loads(self.state.read_text(encoding="utf-8"))

    def change_record(self, **changes: object) -> None:
        self.state.write_text(json.dumps({**self.record(), **changes}), encoding="utf-8")


class StateTests(Case):
    def test_normal_run(self) -> None:
        self.preview()
        self.assertEqual(self.server.sent, [])
        self.assertIn("0000000002", self.commit())
        self.commit()  # 再运行一次只读回，不再写
        self.assertEqual(len(self.server.sent), 1)
        self.assertTrue(all(body["date"] == "2026-01-15" and body["year"] == "2026" for _, body in self.server.requests))

    def test_no_similar_order(self) -> None:
        self.server.orders = []
        self.run_example(code=0)

    def test_state_has_context_but_no_secrets(self) -> None:
        self.preview()
        self.commit()
        record = self.record()
        self.assertEqual(record["format"], 1)
        self.assertEqual(record["context"], {
            "url": self.env["U8CO_URL"].rstrip("/"), "acc": "801", "operator": "op001", "date": "2026-01-15", "year": "2026",
            "route": "vouchers/create"})
        self.assertEqual((record["candidates"], record["result"]), ([1], DONE))
        self.assertAlmostEqual(record["first_sent"], time.time(), delta=60)
        text = self.state.read_text(encoding="utf-8")
        self.assertNotIn("demo-token", text)
        self.assertNotIn("demo-password", text)

    def test_commit_needs_a_preview(self) -> None:
        self.assertIn("预演", self.commit(code=1))
        self.assertEqual(self.server.sent, [])

    def test_two_runs_at_once(self) -> None:
        self.preview()
        self.server.release.clear()
        first = self.start("--commit")
        self.assertTrue(self.server.arrived.wait(30))
        self.assertIn("already running", self.commit(code=1))
        self.server.release.set()
        code, text = self.finish(first)
        self.assertEqual(code, 0, text)
        self.assertEqual(len(self.server.sent), 1)

    def test_changed_context_stops(self) -> None:
        self.preview()
        self.server.writes, self.server.lookups = [LOST], [UNKNOWN]
        self.commit(code=1)
        before = self.record()
        original = dict(self.env)
        for name, value, shown in (("U8CO_ACC", "802", "acc"), ("U8CO_OPERATOR", "op002", "operator"),
                                   ("U8CO_YEAR", "2025", "year"), ("U8CO_DATE", "2026-01-31", "date"),
                                   ("U8CO_URL", self.env["U8CO_URL"].replace("127.0.0.1", "localhost"), "url")):
            with self.subTest(name=name):
                self.env = {**original, name: value}
                self.assertIn(f"{shown}：", self.commit(code=1))
        self.assertEqual((len(self.server.sent), self.record()), (1, before))

    def test_changed_context_stops_after_success(self) -> None:
        self.preview()
        self.commit()
        self.env["U8CO_ACC"] = "802"
        self.assertIn("801", self.commit(code=1))

    def test_changed_order_stops(self) -> None:
        self.preview()
        self.write_order({**ORDER, "lines": [{**ORDER["lines"][0], "iquantity": 11}]})
        self.assertIn("重新预演", self.commit(code=1))
        self.assertEqual(self.server.sent, [])

    def test_unreadable_or_foreign_state_stops(self) -> None:
        for text in ('{"format": 1, "con', '{"format": 2}', '{"key": "k"}'):
            with self.subTest(text=text):
                self.state.write_text(text, encoding="utf-8")
                self.commit(code=1)
                self.run_example(code=1)
                self.assertEqual(self.state.read_text(encoding="utf-8"), text)
        self.assertEqual(self.server.sent, [])


class OrderFileTests(Case):
    def test_other_keys_are_named(self) -> None:
        for name in ("acc", "password", "type"):
            with self.subTest(name=name):
                self.write_order({**ORDER, name: "x"})
                self.assertIn(name, self.run_example(code=1))
        self.assertEqual(self.server.requests, [])
        self.assertFalse(self.state.exists())

    def test_decimals_are_sent_as_text(self) -> None:
        text = json.dumps(ORDER).replace("1.13", "12345678901.123456")
        self.write_order(text)
        self.server.loaded = {**SAVED, "lines": [{**SAVED["lines"][0], "itaxunitprice": "12345678901.123456"}]}
        self.preview()
        self.commit()
        line = self.server.sent[0][1]["lines"][0]
        self.assertEqual((line["itaxunitprice"], line["iquantity"]), ("12345678901.123456", 10))


class PreviewTests(Case):
    def test_unclear_preview_blocks_everything(self) -> None:
        for answer in (LOST, refused(504, "outcome_unknown", detail={"id": 2}), {**PREVIEW, "dry_run": False}):
            with self.subTest(answer=str(answer)):
                self.state.unlink(missing_ok=True)
                self.server.preview = answer
                self.assertIn("在 U8 里", self.run_example(code=1))
                self.server.preview = PREVIEW
                self.assertIn("在 U8 里", self.run_example(code=1))
                self.assertIn("在 U8 里", self.commit(code=1))
        self.assertEqual(self.server.sent, [])
        self.assertEqual(sum(body.get("dry_run", False) for _, body in self.server.requests), 3)

    def test_refused_preview_can_be_repeated(self) -> None:
        self.server.preview = refused(400, "bad_request", field="lines.0.iquantity")
        self.assertIn("lines.0.iquantity", self.run_example(code=1))
        self.commit(code=1)
        self.server.preview = PREVIEW
        self.preview()
        self.commit()

    def test_incomplete_preview_cannot_be_committed(self) -> None:
        doc = PREVIEW["docs"][0]
        hidden = {"type": "sale_order", "id": 2, "state": "no_permission"}
        for change in ({"docs": []}, {"docs": [doc, doc]}, {"docs": [hidden]}, {"type": "dispatch"}, {"detail": {"truncated": True}},
                       {"docs": [{**doc, "lines_total": 2}]}, {"docs": [{**doc, "lines": []}]}, {"docs": [{**doc, "type": "dispatch"}]}):
            with self.subTest(change=str(change)):
                self.server.preview = {**PREVIEW, **change}
                self.run_example(code=3)
                self.commit(code=1)
        self.assertEqual(self.server.sent, [])


class RecoveryTests(Case):
    def setUp(self) -> None:
        super().setUp()
        self.preview()

    def keys(self) -> list[str]:
        return [key for key, _ in self.server.sent]

    def test_lost_answer_is_looked_up_not_resent(self) -> None:
        self.server.writes, self.server.lookups = [LOST], [{"ok": True, "found": True, "state": "ok", "response": DONE}]
        self.commit()
        self.assertEqual(len(self.keys()), 1)

    def test_lookup_is_repeated_while_in_flight_or_failing(self) -> None:
        self.server.writes = [LOST]
        self.server.lookups = [{"ok": True, "found": True, "state": "in_flight"}, (502, "<html>", 0),
                               {"ok": True, "found": True, "state": "ok", "response": DONE}]
        self.commit()
        self.assertEqual(len(self.keys()), 1)

    def test_request_that_never_arrived_is_resent_once(self) -> None:
        self.server.writes = [LOST, DONE]
        self.commit()
        self.assertEqual((len(self.keys()), len(set(self.keys()))), (2, 1))
        self.assertEqual(self.server.sent[0], self.server.sent[1])

    def test_second_lost_answer_stops(self) -> None:
        self.server.writes = [LOST, LOST]
        self.commit(code=1)
        self.assertEqual((len(self.keys()), self.record()["stage"]), (2, "sending"))

    def test_refusal_after_a_lost_answer_stays_in_doubt(self) -> None:
        self.server.writes = [LOST, refused(409, "u8_rejected")]
        self.assertIn("前一次", self.commit(code=1))
        self.assertEqual(self.record()["stage"], "sending")

    def test_a_restart_never_sends_again(self) -> None:
        self.change_record(stage="sending", first_sent=time.time() - 60)
        for name, value in (("U8CO_TOKEN", "other-token"), ("U8CO_TOKEN", "demo-token")):  # 换了调用方也只会查不到
            self.change_env(name, value)
            text = self.commit(code=1)
            self.assertIn("在 U8 里", text)
            self.assertIn("删除", text)
        self.assertEqual((self.keys(), self.record()["stage"]), ([], "sending"))
        self.server.lookups = [{"ok": True, "found": True, "state": "ok", "response": DONE}]
        self.commit()
        self.assertEqual(self.keys(), [])

    def test_unclear_answers_are_never_a_refusal_or_success(self) -> None:
        answers = [(408, "<html>代理</html>", 0), (409, {"error": "x"}, 0), {"message": "accepted"}, {**DONE, "id": 0},
                   {**DONE, "type": "dispatch"}, refused(504, "outcome_unknown"), refused(502, "internal"),
                   refused(409, "idempotency_mismatch")]
        for answer in answers:
            with self.subTest(answer=str(answer)):
                self.change_record(stage="ready", result=None)
                self.server.writes, self.server.lookups = [answer], [UNKNOWN]
                self.commit(code=1)
                self.assertEqual((self.record()["stage"], self.record()["result"]), ("sending", None))

    def test_evidence_is_kept_and_shown(self) -> None:
        error = refused(504, "outcome_unknown", detail={"reason": "readback", "id": 2})
        self.server.writes, self.server.lookups = [error], [UNKNOWN]
        for _ in range(2):  # 重新运行时仍然给出
            text = self.commit(code=1)
            self.assertIn("readback", text)
            self.assertIn("单号 0000000002", text)
        record = self.record()
        self.assertEqual((record["error"]["code"], record["error"]["message"], record["error"]["detail"]),
                         ("outcome_unknown", "示例", {"reason": "readback", "id": 2}))
        self.assertEqual(record["lookup"], UNKNOWN)

    def test_new_order_since_the_preview_stops(self) -> None:
        self.server.orders = [1, 3]
        self.assertIn("3", self.commit(code=1))
        self.assertEqual((self.keys(), self.record()["stage"]), ([], "ready"))

    def test_new_order_before_any_resend_stops(self) -> None:
        for answer in (refused(429, "rate_limited", True), LOST):
            with self.subTest(answer=str(answer)):
                self.change_record(stage="ready")
                self.server.sent, self.server.orders, self.server.appears = [], [1], [7]
                self.server.writes = [answer, DONE]
                self.assertIn("7", self.commit(code=1))
                self.assertEqual(len(self.keys()), 1)


class RefusalTests(Case):
    def setUp(self) -> None:
        super().setUp()
        self.preview()

    def test_refusal_is_recorded(self) -> None:
        self.server.writes = [refused(400, "bad_request", field="lines.0.iquantity", detail={"max": 5})]
        self.assertIn("lines.0.iquantity", self.commit(code=1))
        record = self.record()["error"]
        self.assertEqual((record["code"], record["field"], record["detail"]), ("bad_request", "lines.0.iquantity", {"max": 5}))
        for args in ((), ("--commit",)):
            self.assertIn("删除", self.run_example(*args, code=1))
        self.assertEqual(len(self.server.sent), 1)

    def test_retryable_error_keeps_the_key(self) -> None:
        self.server.writes = [refused(429, "busy", True), refused(503, "busy_timeout", True, after=1), DONE]
        self.commit()
        self.assertEqual((len(self.server.sent), len({key for key, _ in self.server.sent})), (3, 1))

    def test_long_and_policy_waits_stop(self) -> None:
        for answer in (refused(503, "write_window", True, after=300), refused(429, "write_quota", True, after=3),
                       refused(429, "rate_limited", True, after=121)):
            with self.subTest(answer=str(answer)):
                self.server.writes = [answer]
                began = time.monotonic()
                self.assertIn("之后原样再运行", self.commit(code=1))
                self.assertLess(time.monotonic() - began, 20)
                self.assertEqual(self.record()["stage"], "ready")  # 没有执行：之后可以再发送
        self.server.writes = [DONE]
        self.commit()


    def test_time_already_used_counts(self) -> None:
        self.server.writes = [refused(429, "busy", True, after=1), refused(429, "busy", True, after=120)]
        began = time.monotonic()
        self.assertIn("之后原样再运行", self.commit(code=1))
        self.assertLess(time.monotonic() - began, 30)


class ReadBackTests(Case):
    def setUp(self) -> None:
        super().setUp()
        self.preview()

    def test_failed_read_back_still_reports_the_order(self) -> None:
        for answer in (refused(403, "no_permission"), LOST, {"ok": True}):
            with self.subTest(answer=str(answer)):
                self.server.loaded = answer
                text = self.commit(code=3)
                self.assertIn("订单已保存：id=2 单号=0000000002", text)
                self.assertIn("仅读回核对未完成", text)
        self.assertEqual(len(self.server.sent), 1)

    def test_differences_are_listed(self) -> None:
        good, line = SAVED["head"], SAVED["lines"][0]
        for name, head, lines in (
            ("ccuscode", {**good, "ccuscode": "C900002"}, [line]), ("cdepcode", {**good, "cdepcode": "D902"}, [line]),
            ("cstcode", {**good, "cstcode": "02"}, [line]), ("ddate", {**good, "ddate": "2026-01-16"}, [line]),
            ("cinvcode", good, [{**line, "cinvcode": "I0002"}]), ("iquantity", good, [{**line, "iquantity": "9"}]),
            ("itaxunitprice", good, [{**line, "itaxunitprice": "1.1300001"}]), ("明细行数", good, []),
        ):
            with self.subTest(name=name):
                self.server.loaded = {**SAVED, "head": head, "lines": lines}
                self.assertIn(name, self.commit(code=3))

    def test_masked_or_missing_values_are_not_a_success(self) -> None:
        line = SAVED["lines"][0]
        masked = {**SAVED, "lines": [{**line, "itaxunitprice": None}], "masked_fields": ["itaxunitprice"]}
        missing = {**SAVED, "lines": [{name: value for name, value in line.items() if name != "itaxunitprice"}]}
        for loaded in (masked, missing):
            with self.subTest(loaded=str(loaded)):
                self.server.loaded = loaded
                text = self.commit(code=3)
                self.assertIn("没有核对", text)
                self.assertIn("itaxunitprice", text)

    def test_parity_warnings_are_shown(self) -> None:
        self.server.writes = [{**DONE, "parity_warnings": [{"rule": "P01", "column": "itax", "row": "head"}]}]
        self.assertIn("P01", self.commit())


class PythonTests(unittest.TestCase):
    """不经命令行的部分，只测 Python 示例。"""

    def setUp(self) -> None:
        self.lib = types.ModuleType("u8co_example")
        exec(compile(SOURCE.read_text(encoding="utf-8"), str(SOURCE), "exec"), self.lib.__dict__)

    def test_deadline_limits_the_request(self) -> None:
        with contextlib.closing(socket.create_server(("127.0.0.1", 0))) as silent:  # 接受连接但不应答
            self.lib.TOTAL_SECONDS = 1
            client = self.lib.Client(f"http://127.0.0.1:{silent.getsockname()[1]}", "demo-token", {})
            began = time.monotonic()
            for _ in range(2):
                with self.assertRaises(self.lib.Unclear):
                    client.post("vouchers/create", {})
            self.assertLess(time.monotonic() - began, 5)

    def test_signature(self) -> None:
        raw, body = b"k" * 32, b'{"event_id":"a"}'
        key = self.lib.push_key("whsec_" + base64.b64encode(raw).decode() + "\n")
        digest = hmac.new(raw, b"a.1000." + body, hashlib.sha256).digest()
        headers = {"webhook-id": "a", "webhook-timestamp": "1000",
                   "webhook-signature": "v1,other v1," + base64.b64encode(digest).decode()}
        self.assertTrue(self.lib.verify_push(key, headers, body, now=1100))
        self.assertFalse(self.lib.verify_push(key, headers, body + b" ", now=1100))
        self.assertFalse(self.lib.verify_push(key, headers, body, now=2000))

    def test_bad_keys_are_refused(self) -> None:
        good = base64.b64encode(b"k" * 32).decode()
        for secret in ("", "whsec_", good, "other_" + good, "whsec_" + good[:8] + "*" + good[8:], "whsec_" + good[:-1],
                       "whsec_" + base64.b64encode(b"k" * 23).decode(), "whsec_" + base64.b64encode(b"k" * 65).decode()):
            with self.subTest(secret=secret), self.assertRaises(ValueError):
                self.lib.push_key(secret)


if __name__ == "__main__":
    unittest.main()
