"""路由表和一次请求的处理：核对字段、账套、登录，写路由在副本上执行，成功后换上，预演不换。"""

from __future__ import annotations

import copy
import hashlib
import json
import re
import threading
from collections.abc import Callable
from datetime import datetime, timezone
from pathlib import Path

from co.simbridge import archives, ledger, reading, snapshot, vouchers
from co.simbridge.errors import SimError, bad, missing, unsupported
from co.simbridge.kinds import KINDS
from co.simbridge.store import Account, Call, Result, as_date

PREFIX = "/u8co/v1"
_DATA = Path(__file__).with_name("data.json")
_KEY = re.compile(r"[!-~]{1,128}")
# 不参与幂等内容摘要的字段（docs/guide/writes.md「幂等键」）。
_NOT_DIGESTED = frozenset(("password_enc", "date", "idempotency_key", "caller", "caller_trust"))
_ROLLED_BACK = "预演完成，已回滚，没有写入"
_CHECKED = "预演完成：只做了提交前的校验，没有调用 U8 组件，没有写入"

READS: dict[str, Callable[[Call], Result]] = {
    "login-check": lambda call: Result({"ok": True, "operator": call.operator, "operator_name": call.operator_name}),
    "vouchers/load": reading.load,
    "vouchers/load_many": reading.load_many,
    "vouchers/list": reading.listing,
    "vouchers/search": reading.search,
    "archives/get": archives.get,
    "archives/get_many": archives.get_many,
    "archives/list": archives.listing,
    "gl/vouchers/load": ledger.load,
    "gl/vouchers/list": ledger.listing,
}
WRITES: dict[str, Callable[[Call], Result]] = {
    "vouchers/create": vouchers.create,
    "vouchers/update": vouchers.update,
    "vouchers/verify": vouchers.verify,
    "vouchers/delete": vouchers.delete,
    "vouchers/generate": vouchers.generate,
    "sale-orders/verify": vouchers.verify_as("sale_order"),
    "dispatches/verify": vouchers.verify_as("dispatch"),
    "gl/vouchers/create": ledger.create,
    "gl/vouchers/update": ledger.update,
    "gl/vouchers/delete": ledger.delete,
    "gl/vouchers/verify": ledger.verify,
    "gl/vouchers/unverify": ledger.unverify,
    "gl/vouchers/void": ledger.void,
    "gl/vouchers/unvoid": ledger.unvoid,
}
# 不登录的两条和查幂等记录的一条，由 Simulator 自己处理。
_OWN = ("meta", "meta/accounts", "idempotency/get")

Reply = tuple[int, dict, dict[str, str]]


class Simulator:
    def __init__(self) -> None:
        data = json.loads(_DATA.read_text(encoding="utf-8"))
        self._operators: dict[str, str] = data["operators"]
        self._password: str = data["password"]
        self._accounts = {
            acc: Account(acc, name, copy.deepcopy(data["archives"])) for acc, name in data["accounts"].items()
        }
        self._records: dict[tuple, dict] = {}
        self._lock = threading.Lock()
        self._seed(data["documents"])

    def summary(self) -> dict[str, str]:
        operators = "、".join(self._operators)
        return {"accounts": "、".join(self._accounts), "operators": operators, "password": self._password}

    def health(self) -> dict:
        return {"ok": True, "version": "1", "simulated": True}

    def handle(self, path: str, body: dict, unseal: Callable[[object], str]) -> Reply:
        """path 是带前缀的路径；unseal 解密 password_enc。"""
        route = path.removeprefix(PREFIX + "/")
        if route not in snapshot.routes():
            raise missing("没有这个路由")
        if route not in READS and route not in WRITES and route not in _OWN:
            raise unsupported(f"路由 {route}")
        snapshot.check_request(route, body)
        if route == "meta":
            routes = sorted((*READS, *WRITES, *_OWN))
            features = {"max_lines": 500, "simulated": True, "simulated_routes": routes}
            return 200, {"ok": True, **snapshot.document(), "features": features}, {}
        if route == "meta/accounts":
            return 200, archives.account_sets(self._accounts, body, datetime.now().year), {}
        operator = self._login(body, unseal)
        # 整个模拟桥一次只处理一个请求，相当于真实桥全局串行的写闸门。
        with self._lock:
            if route == "idempotency/get":
                return 200, self._recorded(body, operator), {}
            if route in READS:
                return 200, READS[route](self._call(body, operator, body["acc"])).body, {}
            return self._write(route, body, operator)

    def _login(self, body: dict, unseal: Callable[[object], str]) -> str:
        if str(body.get("acc")) not in self._accounts:
            raise SimError(403, "account_not_allowed", "账套不在模拟桥的范围内")
        as_date(body.get("date"), "date")
        if not re.fullmatch(r"\d{4}", str(body.get("year"))):
            raise bad("year 必须是 4 位年度", "year")
        operator = str(body.get("operator") or "").strip().lower()
        if operator not in self._operators or unseal(body.get("password_enc")) != self._password:
            raise SimError(422, "login_failed", "操作员或口令不正确")
        return operator

    def _call(self, body: dict, operator: str, acc: str) -> Call:
        return Call(self._accounts[acc], body, operator, self._operators[operator])

    def _write(self, route: str, body: dict, operator: str) -> Reply:
        key = body.get("idempotency_key")
        if key is None:
            return 200, self._execute(route, body, operator), {}
        if not isinstance(key, str) or not _KEY.fullmatch(key):
            raise bad("idempotency_key 必须是 1 到 128 个可见 ASCII 字符", "idempotency_key")
        if body.get("dry_run") is True:
            raise bad("预演不能带 Idempotency-Key", "idempotency_key")
        place = (body.get("caller") or "direct", body["acc"], route, key)
        digest = _digest(body)
        found = self._records.get(place)
        if found is not None:
            if found["digest"] != digest:
                raise SimError(409, "idempotency_mismatch", "同一个幂等键的请求内容不同")
            return 200, found["response"], {"Idempotent-Replayed": "true"}
        response = self._execute(route, body, operator)
        created = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        self._records[place] = {"digest": digest, "response": response, "operator": operator, "created_utc": created}
        return 200, response, {}

    def _execute(self, route: str, body: dict, operator: str) -> dict:
        acc = body["acc"]
        work = copy.deepcopy(self._accounts[acc])
        result = WRITES[route](Call(work, body, operator, self._operators[operator]))
        if body.get("dry_run") is True:
            return _dry_reply(route, body, result, work)
        self._accounts[acc] = work
        return result.body

    def _recorded(self, body: dict, operator: str) -> dict:
        route = str(body.get("route") or "").removeprefix(PREFIX + "/")
        if route not in snapshot.routes() or not snapshot.is_write(route):
            raise bad("route 必须是写路由", "route")
        found = self._records.get((body.get("caller") or "direct", body["acc"], route, body.get("idempotency_key")))
        if found is None or found["operator"] != operator:
            return {"ok": True, "found": False}
        reply = {"ok": True, "found": True, "state": "ok", "status": 200}
        return {**reply, "created_utc": found["created_utc"], "response": found["response"]}

    def _seed(self, steps: list[dict]) -> None:
        """示例单据用同一套写路由生成。日期取当年 1 月，任何时候启动都在登录年度内。"""
        year = str(datetime.now().year)
        operator = next(iter(self._operators))
        for step in steps:
            common = {"acc": step["acc"], "year": year, "date": f"{year}-01-15"}
            self._execute(step["route"], {**common, **copy.deepcopy(step["body"])}, operator)


def _dry_reply(route: str, body: dict, result: Result, work: Account) -> dict:
    op = route.rsplit("/", 1)[1]
    kind = body["type"] if route.startswith("vouchers/") else ""
    mode = snapshot.dry_mode(route, op, kind, result.source)
    if mode is None:
        raise bad("该操作不支持预演", "dry_run")
    out: dict = {"ok": True, "dry_run": True, "mode": mode, "route": route}
    if kind:
        out["type"] = kind
    out["action"] = body.get("action") or op
    if mode == "validate":
        return {**out, "docs": [], "warnings": ["validate_only"], "message": _CHECKED}
    warnings = ["number_may_skip"] if op in ("create", "generate") else []
    docs = reading.dry_docs(work, result.docs)
    return {**out, "docs": docs, "warnings": [*warnings, "locks_held"], "message": _ROLLED_BACK}


def _digest(body: dict) -> str:
    kept = {key: value for key, value in body.items() if key not in _NOT_DIGESTED}
    canonical = json.dumps(kept, ensure_ascii=False, sort_keys=True, default=str)
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


# 示例数据和路由表都只覆盖 KINDS 里的类型；快照里没有的类型在这里就报错，不等到请求时。
if not set(KINDS) <= set(snapshot.kinds()):
    raise RuntimeError("元数据快照缺少模拟的单据类型")
