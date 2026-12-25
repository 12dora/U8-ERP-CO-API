"""公司间两账套实测（ic_pair）：场景、失败后的撤回、前提核对、密钥与令牌。假桥、假 API，只用回环地址。"""

from __future__ import annotations

import base64
import contextlib
import io
import json
import os
import re
import socket
import stat
import tempfile
import unittest
import urllib.error
import urllib.request
from contextlib import nullcontext
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.e2e import ic_pair, ic_pair_api, ic_pair_flow, ic_pair_lane, protect, settings
from co.e2e import lane as lane_rules
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.model import CaseSpec
from co.e2e.ic_pair_api import Endpoint, LocalApi
from co.e2e.lanelock import session_lock
from co.e2e.multi import Lane, UsageError
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support
from co.e2e.tests.chain_fake import PU_COLS, FakeU8, undone_in_reverse

_TODAY = "2026-12-24"
_DOCS = re.compile(r"FROM dbo\.(rdrecords01|PU_ArrivalVouchs) AS b WHERE b\.iPOsID")
_KINDS = {"rdrecords01": "purchase_in", "PU_ArrivalVouchs": "arrival"}
_OK = "0|1|1|1|0|0"
_GENERATE = "/v1/vouchers/generate"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class FakeSide(FakeU8):
    """FakeU8 加上「参照采购订单行的单据」查询：按桥上还在的单据回答。"""

    def sql(self, _env: object, query: str, label: str) -> str:
        found = _DOCS.search(query)
        if found is None:
            return super().sql(_env, query, label)
        return "".join(f"ROW:{doc}\n" for doc in self.docs(_KINDS[found.group(1)]))

    def docs(self, kind: str) -> list[str]:
        return [ref for name, ref in self.done if name == "create " + kind]


def _seller(ready: str = _OK) -> FakeSide:
    effects = {
        "create sale_order#1": {"so.qty": 2}, "verify sale_order#1": {"so.audited": 1},
        "create dispatch#1": {"dl.qty": 2, "so.shipped": 2}, "verify dispatch#1": {"dl.audited": 1},
        "create sale_out#1": {"out.qty": 2, "dl.out": 2}, "verify sale_out#1": {"out.audited": 1, "stock.qty": -2},
    }
    answers = [("cYjzzsCode", ready), ("JOIN dbo.Inventory AS i ON EXISTS (SELECT 1 FROM dbo.CurrentStock", "C900001|01|D901|P900001|I0001|W01"),
               ("MIN(d.iSOsID)", "21"), ("MIN(x.iDLsID)", "22"), (" = 10", "0|0")]
    return FakeSide(effects, answers)


def _buyer(arrival: str = "1", received: int = 2) -> FakeSide:
    effects = {
        "create purchase_order#1": {"po.qty": 2}, "verify purchase_order#1": {"po.audited": 1},
        "create purchase_in#1": {"rd.qty": 2, "po.received": received}, "verify purchase_in#1": {"rd.audited": 1, "stock.qty": 2},
        # 观察名相同：第二张订单的行从 0 开始，撤回后回到第一张订单的值。
        "create purchase_order#2": {"po.received": -2}, "create arrival#1": {"po.arrived": 2},
    }
    answers = [("cPuTaxCode", _OK), ("iBillType", arrival), ("bPTHavePO", "1"), ("pt.cPTCode", "W02|S900001|D902|I0002|01"),
               ("MIN(d.ID)", "11"), ("MIN(b.AutoID)", "14"), (" = 20", "0|0")]
    fake = FakeSide(effects, answers, PU_COLS)
    fake.next_id = 2000
    return fake


class FakeLane:
    def __init__(self, acc: str, title: str, fake: FakeSide) -> None:
        operator = SimpleNamespace(acc=acc, year="2026", code="op001", password="x")
        env = SimpleNamespace(client=fake, operator=operator, year="2026", today=_TODAY, bag={"home_currency": "人民币", "tax_rate": "13"},
                              ctx=SimpleNamespace(warnings=[]))
        self.acc, self.title, self.fake = acc, title, fake
        self.run = sp._Run(env, CaseSpec("ic-pair", "t"))
        self.cfg = SimpleNamespace(lane="", timezone="Asia/Shanghai")
        self.session_dir = "/nonexistent/session"

    def active(self) -> contextlib.AbstractContextManager[None]:
        return nullcontext()

    def login(self) -> dict:
        return {"acc": self.acc}

    def endpoint(self) -> Endpoint:
        return Endpoint(self.acc, "http://192.0.2.10:18089/u8co", "/nonexistent/secret.hex")

    def after_problem(self) -> str:
        return ""


class FakeApi:
    """只实现场景依赖的契约：预演不落库，同键重放，已收完 409，按两边现存单据对账。"""

    def __init__(self, seller: FakeSide, buyer: FakeSide) -> None:
        self.seller, self.buyer = seller, buyer
        self.keys: dict[str, dict] = {}
        self.bodies: list[tuple[str, dict, str]] = []
        self.replay_again = False
        self.lose_reply = False
        self.ignore_dry_run = False
        self.stopped = 0

    def start(self) -> None:
        return

    def stop(self) -> str:
        self.stopped += 1
        return "log"

    def call(self, path: str, body: dict, key: str = "") -> tuple[int, dict]:
        self.bodies.append((path, body, key))
        if path == ic_pair_flow.MATCH:
            return 200, self._match()
        return self._generate(body, key)

    def _match(self) -> dict:
        outs, ins = self.seller.docs("sale_out"), self.buyer.docs("purchase_in")
        pairs = [{"seller": {"id": int(out)}, "buyer": {"id": int(doc)}} for out, doc in zip(outs, ins, strict=False)]
        count = len(pairs)
        return {"matched": pairs, "unmatched_seller": [{"id": int(doc)} for doc in outs[count:]],
                "unmatched_buyer": [{"id": int(doc)} for doc in ins[count:]]}

    def _generate(self, body: dict, key: str) -> tuple[int, dict]:
        if key in self.keys and not self.replay_again:
            return 200, self.keys[key]
        if body["type"] == "purchase_in" and self.buyer.docs("purchase_in") and not self.replay_again:
            return 409, {"code": "ic_no_open_po", "message": "没有余量"}
        plan = {"po_id": body["po_id"], "lines": [{"buyer_inv_code": "I0002", "source_line_id": 11, "quantity": "2"}]}
        if body.get("dry_run", True) and not self.ignore_dry_run:
            return 200, {"ok": True, "dry_run": True, "plan": plan}
        made = self.buyer.call(_GENERATE, {"type": body["type"]})
        if self.lose_reply:
            return 504, {"code": "outcome_unknown", "message": "超时"}
        self.keys[key] = {"ok": True, "id": made["id"], "plan": plan}
        return 200, self.keys[key]


class BrokenOut(io.StringIO):
    """写了就报管道已断开的标准输出。"""

    def write(self, _text: str) -> int:
        raise BrokenPipeError


class Scene:
    def __init__(self, seller: FakeSide | None = None, buyer: FakeSide | None = None) -> None:
        self.seller = FakeLane("801", "卖方 801", seller or _seller())
        self.buyer = FakeLane("802", "买方 802", buyer or _buyer())
        self.api = FakeApi(self.seller.fake, self.buyer.fake)
        self.report: dict = {}
        self.maps: list[dict] = []

    def _make_api(self, _ends: object, ic_map: dict, _zone: str, _needles: list[str]) -> FakeApi:
        self.maps.append(ic_map)
        return self.api

    def go(self, out: io.StringIO | None = None) -> int:
        flow = ic_pair_flow.PairFlow(self.seller, self.buyer, ic_pair_flow.StepLog(["top-secret"]))
        with tempfile.TemporaryDirectory() as raw, contextlib.redirect_stdout(out or io.StringIO()), \
                mock.patch.object(sp, "run_guarded", lambda env, query, label: env.client.sql(env, query, label)), \
                mock.patch.object(ic_pair, "LocalApi", self._make_api), mock.patch.object(ic_pair, "git_sha", return_value=""):
            folder = Path(raw)
            code = ic_pair._write_report(flow, folder, ic_pair._execute(flow, folder))
            self.report = json.loads((folder / "report.json").read_text(encoding="utf-8"))
        return code

    def failed(self) -> list[dict]:
        return [row for row in self.report["steps"] if row["status"] == "FAIL"]


class ScenarioTests(unittest.TestCase):
    def assert_clean(self, scene: Scene) -> None:
        self.assertEqual((scene.seller.fake.done, scene.buyer.fake.done), ({}, {}))
        self.assertEqual(scene.report["left"], [])

    def test_whole_scenario_passes_and_undoes_everything(self) -> None:
        scene = Scene()
        self.assertEqual(scene.go(), 0, scene.report)
        self.assertEqual(scene.report["overall"], "PASS")
        self.assert_clean(scene)
        self.assertTrue(undone_in_reverse(scene.seller.fake.calls))
        self.assertIn("create arrival#1", scene.buyer.fake.calls)
        self.assertEqual(scene.api.stopped, 1)
        group = scene.maps[0]["groups"][0]
        self.assertEqual(group["as_customer"], {"801": {"802": "C900001"}})
        self.assertEqual(group["as_vendor"], {"802": {"801": "S900001"}})
        self.assertEqual(group["inventory"][0]["codes"], {"801": "I0001", "802": "I0002"})

    def test_requests_follow_the_readme(self) -> None:
        scene = Scene()
        scene.go()
        asked = [(body.get("dry_run"), key) for path, body, key in scene.api.bodies if path == ic_pair_flow.GENERATE and body["type"] == "purchase_in"]
        self.assertEqual(asked[0], (None, ""))
        self.assertEqual([dry for dry, _key in asked[1:]], [False, False, False])
        self.assertEqual(asked[1][1], asked[2][1])
        self.assertNotEqual(asked[2][1], asked[3][1])

    def test_account_without_arrivals_is_reported(self) -> None:
        scene = Scene(buyer=_buyer(arrival="0"))
        self.assertEqual(scene.go(), 0, scene.report)
        row = next(row for row in scene.report["steps"] if row["status"] == "N/A")
        self.assertIn("不用到货单", row["detail"])

    def test_missing_precondition_fails_before_any_write(self) -> None:
        scene = Scene(seller=_seller(ready="1|1|1|1|0|0"))
        self.assertEqual(scene.go(), 1)
        self.assertIn("已结账", scene.failed()[0]["detail"])
        self.assertEqual(scene.seller.fake.calls + scene.buyer.fake.calls, [])

    def test_wrong_received_quantity_fails_and_is_undone(self) -> None:
        scene = Scene(buyer=_buyer(received=1))
        self.assertEqual(scene.go(), 1)
        self.assertIn("po.received", scene.failed()[0]["detail"])
        self.assert_clean(scene)

    def test_dry_run_that_writes_is_found_and_undone(self) -> None:
        scene = Scene()
        scene.api.ignore_dry_run = True
        self.assertEqual(scene.go(), 1)
        self.assertIn("预演", scene.failed()[0]["name"])
        self.assert_clean(scene)

    def test_second_document_on_replay_is_found_and_undone(self) -> None:
        scene = Scene()
        original = scene.api._generate
        scene.api._generate = lambda body, key: (setattr(scene.api, "replay_again", key in scene.api.keys), original(body, key))[1]
        self.assertEqual(scene.go(), 1)
        self.assertIn("多出单据", scene.failed()[0]["detail"])
        self.assert_clean(scene)

    def test_lost_reply_still_undoes_the_document(self) -> None:
        scene = Scene()
        scene.api.lose_reply = True
        self.assertEqual(scene.go(), 1)
        self.assertIn("outcome_unknown", scene.failed()[0]["detail"])
        self.assert_clean(scene)

    def test_wrong_id_in_the_reply_is_never_undone(self) -> None:
        scene = Scene()
        original = scene.api._generate

        def wrong(body: dict, key: str) -> tuple[int, dict]:
            status, reply = original(body, key)
            return status, {**reply, "id": 101} if "id" in reply else reply

        scene.api._generate = wrong
        self.assertEqual(scene.go(), 1)
        self.assertIn("应只有 101", scene.failed()[0]["detail"])
        self.assertNotIn(101, [fields.get("id") for _route, fields in scene.buyer.fake.bodies])
        self.assert_clean(scene)

    def test_broken_output_does_not_stop_the_run_or_the_undo(self) -> None:
        scene = Scene(buyer=_buyer(received=1))
        self.assertEqual(scene.go(BrokenOut()), 1)
        self.assertIn("po.received", scene.failed()[0]["detail"])
        self.assertEqual(scene.api.stopped, 1)
        self.assert_clean(scene)

    def test_unexpected_exit_still_winds_down(self) -> None:
        scene = Scene()
        with mock.patch.object(ic_pair_flow.PairFlow, "_buyer_steps", side_effect=SystemExit(3)), self.assertRaises(SystemExit):
            scene.go()
        self.assertEqual(scene.api.stopped, 1)
        self.assertEqual((scene.seller.fake.done, scene.buyer.fake.done), ({}, {}))

    def test_documents_that_cannot_be_undone_are_listed(self) -> None:
        scene = Scene(buyer=_buyer(received=1))
        scene.buyer.fake.refuse["create purchase_in#1"] = "不能删除"
        self.assertEqual(scene.go(), 1)
        self.assertIn("purchase_in", "".join(scene.report["left"]))
        self.assertEqual(scene.seller.fake.done, {})

    def test_interrupt_undoes(self) -> None:
        scene = Scene()
        with mock.patch.object(ic_pair_flow.PairFlow, "_buyer_steps", side_effect=KeyboardInterrupt):
            self.assertEqual(scene.go(), 1)
        self.assertEqual(scene.failed()[0]["name"], "中断")
        self.assert_clean(scene)

    def test_steps_do_not_show_secrets(self) -> None:
        log = ic_pair_flow.StepLog(["top-secret"])
        with contextlib.redirect_stdout(io.StringIO()) as out:
            log.add("x", "FAIL", "a top-secret b")
        self.assertNotIn("top-secret", out.getvalue() + json.dumps(log.rows))


class SqlTests(unittest.TestCase):
    def test_document_queries_pass_the_guard(self) -> None:
        for kind in ("purchase_in", "arrival"):
            self.assertEqual(sql_block_reason(ic_pair_flow.made_docs_sql(kind, 11)), "")
        with self.assertRaises(ValueError):
            ic_pair_flow.made_docs_sql("purchase_in", 0)


class LaneTests(unittest.TestCase):
    def setUp(self) -> None:
        self.folder = tempfile.TemporaryDirectory()
        self.addCleanup(self.folder.cleanup)
        self.addCleanup(support.install)
        formal = Path(self.folder.name) / "release.json"
        formal.write_text(json.dumps(support.sample_dict()), encoding="utf-8")
        patch = mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(formal)})
        patch.start()
        self.addCleanup(patch.stop)

    def config(self, code: str) -> str:
        data = support.lane_dict(code)
        data["report"] = {"dir": str(Path(self.folder.name) / ("runs-" + code))}
        port = 17288 + int(code)
        data["bridge"].update(port=port, url=f"http://192.0.2.10:{port}/u8co")
        path = Path(self.folder.name) / (code + ".json")
        path.write_text(json.dumps(data), encoding="utf-8")
        return str(path)

    def lane(self, label: str, code: str) -> ic_pair_lane.LaneRun:
        path = Path(self.config(code))
        return ic_pair_lane.LaneRun(Lane(label, path, settings.load_lane(path)))

    def test_same_account_and_formal_bridge_are_refused(self) -> None:
        with self.assertRaisesRegex(UsageError, "account 相同"):
            ic_pair_lane.pair_lanes(self.config("802"), self.config("802"))
        with mock.patch.object(ic_pair_lane, "assert_unprotected", side_effect=RuntimeError("目标是正式桥")), \
                self.assertRaisesRegex(RuntimeError, "正式桥"):
            ic_pair_lane.pair_lanes(self.config("802"), self.config("803"))

    def test_missing_or_disabled_protection_is_refused(self) -> None:
        paths = self.config("802"), self.config("803")
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: protect.DISABLED_SENTINEL}), \
                self.assertRaisesRegex(RuntimeError, "没有正式桥保护配置"):
            ic_pair_lane.pair_lanes(*paths)
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(Path(self.folder.name) / "none.json")}), \
                self.assertRaisesRegex(RuntimeError, "找不到正式桥配置"):
            ic_pair_lane.pair_lanes(*paths)

    def test_formal_address_under_another_name_is_refused(self) -> None:
        # 名字、目录都和正式桥不同，只有桥地址是它：主机换了写法，端口相同。
        formal = support.sample_dict()
        formal["server"]["host"] = "server.example.com"
        formal["bridge"].update(port=18090, url="http://bridge.example.com:18090/u8co")
        Path(os.environ[protect.ENV_RELEASE_CONFIG]).write_text(json.dumps(formal), encoding="utf-8")
        same = {"bridge.example.com": frozenset(("192.0.2.10",))}
        with mock.patch.object(lane_rules, "resolve_host", lambda host: same.get(host, frozenset((host,)))), \
                self.assertRaisesRegex(RuntimeError, "目标是正式桥"):
            ic_pair_lane.pair_lanes(self.config("802"), self.config("803"))

    def test_session_opened_with_another_secret_is_refused_before_connecting(self) -> None:
        lane = self.lane("seller", "802")
        marker = {"report_dir": "/nonexistent/s", "owner": "session", "secret_path": "/nonexistent/other.hex"}
        with mock.patch.object(ic_pair_lane, "read_linux_marker", return_value=marker), \
                mock.patch.object(ic_pair_lane, "make_remote") as remote:
            self.assertIn("桥密钥文件", lane.refusal(20, True))
        remote.assert_not_called()

    def test_closed_session_exits_1_without_touching_the_server(self) -> None:
        out = io.StringIO()
        with contextlib.redirect_stdout(out), mock.patch.object(ic_pair_lane, "make_remote") as remote, \
                mock.patch.object(ic_pair.signal, "signal"):
            code = ic_pair.main(["--seller", self.config("802"), "--buyer", self.config("803"), "--allow-daytime"])
        self.assertEqual(code, 1)
        self.assertIn("卖方 802：没有打开的会话", out.getvalue())
        self.assertIn("买方 803：没有打开的会话", out.getvalue())
        remote.return_value.run_script.assert_not_called()

    def test_active_switches_the_config_and_both_lanes_are_locked(self) -> None:
        lanes = [self.lane("seller", "802"), self.lane("buyer", "803")]
        with ic_pair_lane.locked(lanes):
            for lane, code in zip(lanes, ("802", "803"), strict=True):
                with lane.active():
                    self.assertEqual(settings.conf().account, code)
                    with self.assertRaises(RuntimeError), session_lock(False):
                        pass


def _decode(part: str) -> dict:
    return json.loads(base64.urlsafe_b64decode(part + "=" * (-len(part) % 4)))


class ApiTests(unittest.TestCase):
    ends = (Endpoint("801", "http://192.0.2.10:18089/u8co", "/nonexistent/a.hex"),
            Endpoint("802", "http://192.0.2.10:18090/u8co", "/nonexistent/b.hex"))

    def test_token_only_covers_the_two_accounts(self) -> None:
        signer = ic_pair_api.Signer()
        head, claims, _sign = signer.token(["801", "802"]).split(".")
        self.assertEqual(_decode(head)["kid"], signer.jwks()["keys"][0]["kid"])
        self.assertEqual(_decode(claims)["u8co_accounts"], ["801", "802"])
        self.assertNotIn("d", signer.jwks()["keys"][0])

    def test_key_server_serves_only_the_public_keys(self) -> None:
        server = ic_pair_api.KeyServer({"keys": []})
        self.addCleanup(server.close)
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        with opener.open(server.url, timeout=5) as reply:
            self.assertEqual(json.loads(reply.read()), {"keys": []})
        with self.assertRaises(urllib.error.HTTPError) as caught:
            opener.open(server.url.replace("jwks.json", "other"), timeout=5)
        caught.exception.close()

    def test_child_environment_is_clean(self) -> None:
        env = ic_pair_api.clean_env({"PATH": "/bin", "U8CO_READONLY_ACCOUNTS": "801", "https_proxy": "http://192.0.2.1", "VIRTUAL_ENV": "/x"})
        self.assertEqual(env, {"PATH": "/bin"})

    def test_failed_start_stops_and_removes_the_directory(self) -> None:
        needles: list[str] = []
        api = LocalApi(self.ends, {"groups": []}, "Asia/Shanghai", needles)
        child = mock.Mock()
        child.poll.return_value = 1
        with mock.patch.object(ic_pair_api, "api_python", return_value="python"), \
                mock.patch.object(ic_pair_api.subprocess, "Popen", return_value=child) as popen:
            with self.assertRaisesRegex(RuntimeError, "没有起来"):
                api.start()
        folder = api.folder
        self.assertEqual(stat.S_IMODE(folder.stat().st_mode), 0o700)
        self.assertEqual({stat.S_IMODE(path.stat().st_mode) for path in folder.iterdir()}, {0o600})
        token = needles[0]
        self.assertFalse(any(token in path.read_text(encoding="utf-8") for path in folder.iterdir()))
        args, options = popen.call_args
        self.assertNotIn(token, json.dumps(args) + json.dumps(options["env"]))
        self.assertEqual(options["pass_fds"], (int(args[0][-1]),))
        api.stop()
        self.assertFalse(os.path.exists(folder))

    def test_port_is_held_from_before_the_child_until_stop(self) -> None:
        api = LocalApi(self.ends, {"groups": []}, "Asia/Shanghai", [])
        self.addCleanup(api.stop)
        child = mock.Mock()
        child.poll.return_value = None

        def prepare() -> str:
            # 准备解释器可能很久；这段时间别的进程不能占走端口。
            host, port = api._sock.getsockname()
            self.assertEqual(host, "127.0.0.1")
            with socket.socket() as other, self.assertRaises(OSError):
                other.bind((host, port))
            return "python"

        with mock.patch.object(ic_pair_api, "api_python", prepare), mock.patch.object(api, "_wait_ready"), \
                mock.patch.object(ic_pair_api.subprocess, "Popen", return_value=child) as popen:
            api.start()
        self.assertEqual(popen.call_args.kwargs["pass_fds"], (api._sock.fileno(),))
        child.poll.return_value = 1
        with self.assertRaisesRegex(RuntimeError, "已退出"):
            api.call("/v1/x", {})
        api.stop()
        self.assertEqual((api.base, api._sock), ("", None))

    def test_stop_kills_a_child_that_does_not_exit(self) -> None:
        api = LocalApi(self.ends, {}, "Asia/Shanghai", [])
        child = mock.Mock()
        child.poll.return_value = None
        child.wait.side_effect = [ic_pair_api.subprocess.TimeoutExpired("api", 1), 0]
        api._child = child
        api.stop()
        child.terminate.assert_called_once()
        child.kill.assert_called_once()


if __name__ == "__main__":
    unittest.main()
