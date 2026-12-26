"""一个账套的内存数据，以及每次调用的上下文。"""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import date
from decimal import Decimal, InvalidOperation

from co.simbridge.errors import bad

FIRST_ID = 1000001


@dataclass
class Doc:
    kind: str
    id: int
    code: str
    date: str
    maker: str
    head: dict
    lines: list[dict]
    verifier: str = ""
    verified_at: str = ""
    ufts: int = 0


@dataclass
class Journal:
    period: int
    sign: str
    no: int
    date: str
    maker: str
    lines: list[dict]
    attachments: int = 0
    checker: str = ""
    audit_date: str = ""
    void: bool = False

    @property
    def key(self) -> tuple[str, int, str, int]:
        # 首项是会计年度（制单日期的年份），凭证号按年度分开编。
        return self.date[:4], self.period, self.sign, self.no


@dataclass
class Account:
    acc: str
    name: str
    archives: dict[str, dict[str, dict]]
    docs: dict[tuple[str, int], Doc] = field(default_factory=dict)
    journals: dict[tuple[str, int, str, int], Journal] = field(default_factory=dict)
    next_id: int = FIRST_ID
    version: int = 1000

    def new_id(self) -> int:
        self.next_id += 1
        return self.next_id - 1

    def touch(self, doc: Doc) -> None:
        self.version += 1
        doc.ufts = self.version

    def of_kind(self, kind: str) -> list[Doc]:
        return [doc for doc in self.docs.values() if doc.kind == kind]

    def archive_name(self, archive: str, code: object) -> str | None:
        row = self.archives[archive].get(str(code))
        return None if row is None else row["fields"]["name"]


@dataclass(frozen=True)
class Call:
    """一次调用：账套（写路由是工作副本）、请求体、登录操作员。"""

    account: Account
    body: dict
    operator: str
    operator_name: str

    @property
    def login_date(self) -> str:
        return self.body["date"]


@dataclass
class Result:
    """处理结果。docs 是预演要给出的单据（(类型, 主键)，按顺序）。"""

    body: dict
    docs: list[tuple[str, int]] = field(default_factory=list)
    source: str = ""


def number(value: object, name: str) -> Decimal:
    try:
        if isinstance(value, bool):
            raise InvalidOperation
        got = Decimal(str(value).strip())
    except InvalidOperation as exc:
        raise bad(f"{name} 必须是数字", name) from exc
    if not got.is_finite():
        raise bad(f"{name} 必须是数字", name)
    return got


def as_date(value: object, name: str) -> str:
    try:
        if not isinstance(value, str) or len(value) != 10:
            raise ValueError
        date.fromisoformat(value)
    except ValueError as exc:
        raise bad(f"{name} 必须是 yyyy-MM-dd", name) from exc
    return value


def as_count(value: object, name: str) -> int:
    """游标、行版本等非负整数，可写成数字字符串；没给时为 0。"""
    if value is None:
        return 0
    if isinstance(value, bool) or not str(value).isdecimal():
        raise bad(f"{name} 必须是非负整数", name)
    return int(str(value))


def text(value: object) -> str:
    """与真实桥的读取一致：值都写成字符串。"""
    if isinstance(value, bool):
        return "1" if value else "0"
    if isinstance(value, Decimal):
        plain = format(value, "f")
        return (plain.rstrip("0").rstrip(".") or "0") if "." in plain else plain
    return str(value)


def positive_id(value: object, name: str) -> int:
    if isinstance(value, bool) or not isinstance(value, int) or value <= 0:
        raise bad(f"{name} 必须是正整数", name)
    return value


def page(rows: list, limit: object, default: int, top: int) -> tuple[list, bool]:
    """取一页，并说明后面还有没有。"""
    size = default if limit is None else positive_id(limit, "limit")
    if size > top:
        raise bad(f"limit 最大 {top}", "limit")
    return rows[:size], len(rows) > size
