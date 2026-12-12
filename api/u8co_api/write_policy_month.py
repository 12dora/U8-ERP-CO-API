"""写入策略的 sameMonth 段：登录日期与单据日期不在同一个月时警告或拒绝，与桥 WritePolicyMonth.cs / DocMonthGate.cs 同一套规则。

U8 的应收、存货期间按审核、记账时的登录日期取，跨月审核会把单据记进别的期间。规则行 {acc, type, op, mode}：
acc 为 "*" 或账套号，type 为下面 TYPES 里有单据日期的类型，op 为 "*" 或写入策略的操作词，mode 为 off、warn、block。
最具体的一行生效（具体账套优先于 "*"，其次具体操作优先于 "*"），没有匹配的行为 off。

API 没有数据库：这里只按请求体 head 里的单据日期提前拒绝（新增、生单，以及修改、变更带了新日期的）；已有单据存的日期由桥
在登录后读库判断，warn 也只在桥上记审计。没给单据日期时 U8 用登录日期，不判断；给了但不是日期 400。
带 Idempotency-Key 的请求这里不判断（co_service），由桥在幂等重放之后判断：丢了响应的重试照样拿到原结果。
"""

from __future__ import annotations

import hashlib
import json
import re
from dataclasses import dataclass
from datetime import datetime

from u8co_api.errors import ApiError, bad_request, conflict
from u8co_api.write_class import WriteInfo

CODE = "cross_month"
MESSAGE = "登录日期与单据日期不在同一个月"
BAD_DATE = "单据日期必须是 yyyy-MM-dd"
MODES = ("off", "warn", "block")
_DAY = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}", re.ASCII)

# 有单据日期的类型 → 表头日期列（与桥 ListKinds 的日期列相同，tests 逐项核对桥源码）。
TYPES = {
    "sale_order": "dDate",
    "dispatch": "dDate",
    "sale_return": "dDate",
    "sale_invoice": "dDate",
    "sale_out": "dDate",
    "purchase_in": "dDate",
    "other_in": "dDate",
    "other_out": "dDate",
    "product_in": "dDate",
    "material_out": "dDate",
    "transfer": "dTVDate",
    "ar_receipt": "dVouchDate",
    "ar_bill": "dVouchDate",
    "ar_refund": "dVouchDate",
    # 应付一侧（同表，与应收对称）。
    "purchase_invoice": "dPBVDate",
    "ap_payment": "dVouchDate",
    "ap_bill": "dVouchDate",
    "ap_refund": "dVouchDate",
}


@dataclass(frozen=True)
class MonthRule:
    acc: str
    type: str
    op: str
    mode: str

    def body(self) -> dict:
        return {"acc": self.acc, "type": self.type, "op": self.op, "mode": self.mode}


@dataclass(frozen=True)
class SameMonth:
    """解析后的 sameMonth 段（按文件里的顺序，不含 comment）。"""

    rules: tuple[MonthRule, ...]

    def mode(self, acc: str, type_: str, op: str) -> str:
        best: tuple[int, str] | None = None
        for rule in self.rules:
            if rule.type != type_ or rule.acc not in ("*", acc) or rule.op not in ("*", op):
                continue
            rank = (2 if rule.acc != "*" else 0) + (1 if rule.op != "*" else 0)
            if best is None or rank > best[0]:
                best = (rank, rule.mode)
        return "off" if best is None else best[1]

    def digest(self) -> str:
        """规范 JSON（键排序、无空白）的 SHA-256 十六进制，与桥相同。"""
        text = json.dumps({"rules": [rule.body() for rule in self.rules]}, sort_keys=True, separators=(",", ":"))
        return hashlib.sha256(text.encode("utf-8")).hexdigest()

    def health(self) -> dict:
        return {"hash": self.digest(), "rules": [rule.body() for rule in self.rules]}


def refuse(same: SameMonth | None, info: WriteInfo, payload: dict) -> ApiError | None:
    """请求体 head 的单据日期与登录日期不同月且 block 时 409 cross_month；日期给了但不是日期时（block、warn）400。
    None 表示不在这里拒绝（已有单据存的日期由桥读库判断）。"""
    if same is None or info.type not in TYPES:
        return None
    mode = same.mode(info.acc, info.type, info.op)
    if mode == "off":
        return None
    key, raw = _head_cell(payload.get("head"), TYPES[info.type])
    doc = day_of(raw)
    if doc is None and not _blank(raw):
        return bad_request(BAD_DATE, field=f"head.{key}")
    login = day_of(payload.get("date"))
    if mode != "block" or doc is None or login is None or doc[:7] == login[:7]:
        return None
    error = conflict(MESSAGE, CODE)
    error.detail = {"type": info.type, "op": info.op, "doc_date": doc, "login_date": login}
    return error


def _head_cell(head: object, column: str) -> tuple[str, object]:
    if not isinstance(head, dict):
        return column, None
    wanted = column.lower()
    for key, value in head.items():
        if isinstance(key, str) and key.lower() == wanted:
            return key, value
    return column, None


def _blank(value: object) -> bool:
    return value is None or (isinstance(value, str) and not value.strip())


def day_of(value: object) -> str | None:
    # 与桥 DocMonthDates.Day 相同：去首尾空白后 yyyy-MM-dd 开头的文本取日期部分。
    if not isinstance(value, str) or not _DAY.match(value.strip()):
        return None
    try:
        return datetime.strptime(value.strip()[:10], "%Y-%m-%d").date().isoformat()
    except ValueError:
        return None
