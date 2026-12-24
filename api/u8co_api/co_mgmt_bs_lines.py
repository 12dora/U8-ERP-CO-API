"""经营管理资产负债表的行定义（U8CO_MGMT_BS_LINES_FILE，可选）：每一行由哪些科目前缀组成、属于哪一类。

没配置文件时用内置的通用定义：按 2007 新会计准则科目表的一级科目。备抵科目（坏账准备、累计折旧、减值准备、累计摊销）
放在它所抵减的资产行里；成本类科目中生产成本、制造费用、劳务成本、工程施工归存货，研发支出归开发支出。
未分配利润行含本年利润、利润分配和全部损益科目（前缀 "6"），期末尚未结转的本年损益也在其中，结转前报表照样平衡。
现场的明细科目对照只写在现场的配置文件里，不进代码库。文件有任何问题进程都起不来（同 U8CO_MGMT_LINES_FILE）。

文件格式：{"version": 1, "lines": [...], "first_level": 4, "unclassified": {...}}，后两项可省略，不认识的键一律无效，
文件整体替换内置定义。first_level 见 co_mgmt_lines。
- lines[]：{"id", "name", "group", "codes": {"*": ["1122"], "801": ["112201"]}, "sign": "debit" | "credit"}。
  group 是 current_asset、noncurrent_asset、current_liability、noncurrent_liability、equity 之一；
  资产类 sign 为 debit（借减贷），负债和所有者权益类为 credit（贷减借）。
  codes 的键是 "*"（缺省）或账套号；账套有自己的列表时整个替换缺省列表。科目按前缀匹配，同一账套里不同行的前缀不能重叠。
必须有的行（比率按 id 取数）见 REQUIRED，公司没有这类科目时前缀列表写 []。
合计行（current_assets 等）按 group 算，不在文件里。

行定义之外、有余额的科目按科目编码首位归入未归类行（UNCLASSIFIED，见 BsLines.unclassified_for），报表照样平衡；
这几个 id 也保留，文件里不能用。
- unclassified：科目编码首位（一位数字）→ asset、liability、equity 或 common（按余额方向归资产或负债）。
  缺省为新会计准则科目表（DEFAULT_UNCLASSIFIED），写了就整个替换；没列出的首位不归类。
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass, field
from typing import Any

from u8co_api.co_mgmt_lines import FIRST_LEVEL_DEFAULT, first_level_of, has_sub_level_codes

DEBIT = "debit"
CREDIT = "credit"
DEFAULT_KEY = "*"
CURRENT_ASSET = "current_asset"
NONCURRENT_ASSET = "noncurrent_asset"
CURRENT_LIABILITY = "current_liability"
NONCURRENT_LIABILITY = "noncurrent_liability"
EQUITY = "equity"
GROUP_SIGN = {
    CURRENT_ASSET: DEBIT,
    NONCURRENT_ASSET: DEBIT,
    CURRENT_LIABILITY: CREDIT,
    NONCURRENT_LIABILITY: CREDIT,
    EQUITY: CREDIT,
}
# 比率依赖的行（id → 所属类）。
REQUIRED = {
    "cash": CURRENT_ASSET,
    "notes_receivable": CURRENT_ASSET,
    "accounts_receivable": CURRENT_ASSET,
    "prepayments": CURRENT_ASSET,
    "other_receivables": CURRENT_ASSET,
    "inventory": CURRENT_ASSET,
    "notes_payable": CURRENT_LIABILITY,
    "accounts_payable": CURRENT_LIABILITY,
    "advances_from_customers": CURRENT_LIABILITY,
    "retained": EQUITY,
}
# 未归类科目的类别；common 是共同类，按余额方向归资产或负债。
COMMON = "common"
UNCLASSIFIED_KINDS = ("asset", "liability", "equity", COMMON)
# 科目编码首位 → 类别（新会计准则科目表的结构）。
DEFAULT_UNCLASSIFIED = {"1": "asset", "2": "liability", "3": COMMON, "4": "equity", "5": "asset"}
# 合计行：id → （名称, 加总的类或合计）。按顺序算。
TOTALS = (
    ("current_assets", "流动资产合计", (CURRENT_ASSET,)),
    ("noncurrent_assets", "非流动资产合计", (NONCURRENT_ASSET,)),
    ("total_assets", "资产总计", (CURRENT_ASSET, NONCURRENT_ASSET)),
    ("current_liabilities", "流动负债合计", (CURRENT_LIABILITY,)),
    ("noncurrent_liabilities", "非流动负债合计", (NONCURRENT_LIABILITY,)),
    ("total_liabilities", "负债合计", (CURRENT_LIABILITY, NONCURRENT_LIABILITY)),
    ("total_equity", "所有者权益合计", (EQUITY,)),
    ("total_liabilities_equity", "负债和所有者权益总计", (CURRENT_LIABILITY, NONCURRENT_LIABILITY, EQUITY)),
)
TOTAL_IDS = frozenset(item[0] for item in TOTALS)
_RESERVED = TOTAL_IDS | {"unclassified_assets", "unclassified_liabilities", "unclassified_equity"}
_LIMIT = 65536
_MAX_LINES = 80
_ID = re.compile(r"^[a-z][a-z0-9_]{0,39}\Z")
_ACC = re.compile(r"^[0-9]{3}\Z")
_SUBJECT = re.compile(r"^[0-9]{1,20}\Z")
_NAME = re.compile(r"^[^\x00-\x1f\x7f]{1,40}\Z")
_TOP_REQUIRED = frozenset(("version", "lines"))
_TOP_KEYS = _TOP_REQUIRED | {"first_level", "unclassified"}
_HEAD = re.compile(r"^[0-9]\Z")
_LINE_KEYS = frozenset(("id", "name", "group", "codes", "sign"))


@dataclass(frozen=True, eq=False)
class BsLine:
    id: str
    name: str
    group: str
    codes: dict[str, tuple[str, ...]]
    sign: str

    def codes_for(self, acc: str) -> tuple[str, ...]:
        """该账套用的科目前缀：账套自己的列表，没有时用缺省（"*"）列表。"""
        return self.codes.get(acc, self.codes.get(DEFAULT_KEY, ()))


@dataclass(frozen=True, eq=False)
class BsLines:
    lines: tuple[BsLine, ...]
    # default 内置通用定义，file 现场配置文件。
    source: str = "default"
    first_level: int = FIRST_LEVEL_DEFAULT
    unclassified: dict[str, str] = field(default_factory=lambda: dict(DEFAULT_UNCLASSIFIED))

    def needs_leaf(self, acc: str) -> bool:
        """该账套有超过一级科目长度的前缀时按末级科目取数，否则只取一级科目。"""
        return has_sub_level_codes(self.lines, acc, self.first_level)

    def line_for(self, acc: str, code: str) -> BsLine | None:
        for line in self.lines:
            if any(code.startswith(prefix) for prefix in line.codes_for(acc)):
                return line
        return None

    def unclassified_for(self, code: str, opening: Any, closing: Any) -> BsLine | None:
        """行定义之外的科目归入哪个未归类行（按科目编码首位，见 unclassified）。common 看自己的期末余额（借减贷，
        期末为 0 或被遮蔽时看期初）：借方归资产、贷方归负债，期初跟期末同一行。没有类别的首位返回 None
        （只列在 unmapped，差额见 difference）。资产归非流动、负债归流动，偿债比率从严。"""
        kind = self.unclassified.get(code[:1], "")
        if kind != COMMON:
            return _KIND_LINES.get(kind)
        basis = closing if closing else opening
        return UNCLASSIFIED_LIABILITIES if basis is not None and basis < 0 else UNCLASSIFIED_ASSETS


UNCLASSIFIED_ASSETS = BsLine("unclassified_assets", "其他资产（未归类）", NONCURRENT_ASSET, {}, DEBIT)
UNCLASSIFIED_LIABILITIES = BsLine("unclassified_liabilities", "其他负债（未归类）", CURRENT_LIABILITY, {}, CREDIT)
UNCLASSIFIED_EQUITY = BsLine("unclassified_equity", "其他权益（未归类）", EQUITY, {}, CREDIT)
UNCLASSIFIED = (UNCLASSIFIED_ASSETS, UNCLASSIFIED_LIABILITIES, UNCLASSIFIED_EQUITY)
_KIND_LINES = {"asset": UNCLASSIFIED_ASSETS, "liability": UNCLASSIFIED_LIABILITIES, "equity": UNCLASSIFIED_EQUITY}


def _line(line_id: str, name: str, group: str, codes: tuple[str, ...]) -> BsLine:
    return BsLine(line_id, name, group, {DEFAULT_KEY: codes}, GROUP_SIGN[group])


_INVENTORY = ("1401", "1402", "1403", "1404", "1405", "1406", "1407", "1408", "1411", "1421", "1471")
_INVENTORY_COST = ("5001", "5101", "5201", "5401", "5402", "5403")

DEFAULT_BS_LINES = BsLines(
    lines=(
        _line("cash", "货币资金", CURRENT_ASSET, ("1001", "1002", "1012")),
        _line("trading_assets", "交易性金融资产", CURRENT_ASSET, ("1101",)),
        _line("notes_receivable", "应收票据", CURRENT_ASSET, ("1121",)),
        _line("accounts_receivable", "应收账款", CURRENT_ASSET, ("1122", "1231")),
        _line("prepayments", "预付款项", CURRENT_ASSET, ("1123",)),
        _line("other_receivables", "其他应收款", CURRENT_ASSET, ("1221", "1131", "1132")),
        _line("inventory", "存货", CURRENT_ASSET, _INVENTORY + _INVENTORY_COST),
        _line("other_current_assets", "其他流动资产", CURRENT_ASSET, ("1901",)),
        _line("held_to_maturity", "持有至到期投资", NONCURRENT_ASSET, ("1501", "1502")),
        _line("available_for_sale", "可供出售金融资产", NONCURRENT_ASSET, ("1503",)),
        _line("long_term_receivables", "长期应收款", NONCURRENT_ASSET, ("1531", "1532")),
        _line("long_term_equity_investment", "长期股权投资", NONCURRENT_ASSET, ("1511", "1512")),
        _line("investment_property", "投资性房地产", NONCURRENT_ASSET, ("1521",)),
        _line("fixed_assets", "固定资产", NONCURRENT_ASSET, ("1601", "1602", "1603", "1606")),
        _line("construction_in_progress", "在建工程", NONCURRENT_ASSET, ("1604", "1605")),
        _line("biological_assets", "生产性生物资产", NONCURRENT_ASSET, ("1621", "1622")),
        _line("intangible_assets", "无形资产", NONCURRENT_ASSET, ("1701", "1702", "1703")),
        _line("development", "开发支出", NONCURRENT_ASSET, ("5301",)),
        _line("goodwill", "商誉", NONCURRENT_ASSET, ("1711",)),
        _line("long_term_prepaid", "长期待摊费用", NONCURRENT_ASSET, ("1801",)),
        _line("deferred_tax_assets", "递延所得税资产", NONCURRENT_ASSET, ("1811",)),
        _line("short_term_loans", "短期借款", CURRENT_LIABILITY, ("2001",)),
        _line("trading_liabilities", "交易性金融负债", CURRENT_LIABILITY, ("2101",)),
        _line("notes_payable", "应付票据", CURRENT_LIABILITY, ("2201",)),
        _line("accounts_payable", "应付账款", CURRENT_LIABILITY, ("2202",)),
        _line("advances_from_customers", "预收款项", CURRENT_LIABILITY, ("2203",)),
        _line("payroll_payable", "应付职工薪酬", CURRENT_LIABILITY, ("2211",)),
        _line("taxes_payable", "应交税费", CURRENT_LIABILITY, ("2221",)),
        _line("other_payables", "其他应付款", CURRENT_LIABILITY, ("2241", "2231", "2232")),
        _line("long_term_loans", "长期借款", NONCURRENT_LIABILITY, ("2501",)),
        _line("bonds_payable", "应付债券", NONCURRENT_LIABILITY, ("2502",)),
        _line("long_term_payables", "长期应付款", NONCURRENT_LIABILITY, ("2701", "2702", "2711")),
        _line("provisions", "预计负债", NONCURRENT_LIABILITY, ("2801",)),
        _line("deferred_income", "递延收益", NONCURRENT_LIABILITY, ("2401",)),
        _line("deferred_tax_liabilities", "递延所得税负债", NONCURRENT_LIABILITY, ("2901",)),
        _line("paid_in_capital", "实收资本（或股本）", EQUITY, ("4001",)),
        _line("capital_reserve", "资本公积", EQUITY, ("4002",)),
        _line("treasury_stock", "库存股", EQUITY, ("4201",)),
        _line("surplus_reserve", "盈余公积", EQUITY, ("4101", "4102")),
        _line("retained", "未分配利润", EQUITY, ("4103", "4104", "6")),
    ),
)


def _fail(message: str) -> SystemExit:
    return SystemExit(f"U8CO_MGMT_BS_LINES_FILE: {message}")


def load_bs_lines(path: str) -> BsLines:
    """没设路径时用内置定义；设了就严格校验，任何问题都让进程起不来。"""
    if not path:
        return DEFAULT_BS_LINES
    return parse_bs_lines(_json(path))


def _json(path: str) -> Any:
    try:
        with open(path, encoding="utf-8") as handle:
            text = handle.read(_LIMIT + 1)
    except (OSError, UnicodeDecodeError) as exc:
        raise _fail("文件读不到") from exc
    if len(text) > _LIMIT:
        raise _fail("文件超过 64 KiB")
    try:
        return json.loads(text)
    except json.JSONDecodeError as exc:
        raise _fail(f"不是合法的 JSON（第 {exc.lineno} 行）") from exc


def parse_bs_lines(data: object) -> BsLines:
    """校验已解析的 JSON（load_bs_lines 和测试共用）。"""
    top = _keys("顶层", data, _TOP_REQUIRED, _TOP_KEYS)
    if top["version"] != 1 or isinstance(top["version"], bool):
        raise _fail("version 只能是 1")
    raw = top["lines"]
    if not isinstance(raw, list) or not raw or len(raw) > _MAX_LINES:
        raise _fail(f"lines 必须是 1 到 {_MAX_LINES} 项的列表")
    lines = tuple(_parse_line(f"lines[{index}]", item) for index, item in enumerate(raw))
    seen = [line.id for line in lines]
    if len(set(seen)) != len(seen):
        raise _fail("lines 的 id 有重复")
    for line_id, group in REQUIRED.items():
        found = next((line for line in lines if line.id == line_id), None)
        if found is None:
            raise _fail(f"lines 必须有 id 为 {line_id} 的行")
        if found.group != group:
            raise _fail(f"lines 里 {line_id} 的 group 必须是 {group}")
    _no_overlap(lines)
    return BsLines(lines, "file", first_level_of(top, _fail), _unclassified(top))


def _unclassified(top: dict) -> dict[str, str]:
    if "unclassified" not in top:
        return dict(DEFAULT_UNCLASSIFIED)
    raw = top["unclassified"]
    if not isinstance(raw, dict):
        raise _fail("unclassified 必须是对象（科目编码首位 → 类别）")
    for head, kind in raw.items():
        if _HEAD.fullmatch(head) is None:
            raise _fail(f"unclassified 的键只能是一位数字: {head!r}")
        if not isinstance(kind, str) or kind not in UNCLASSIFIED_KINDS:
            raise _fail(f"unclassified.{head} 只能是 {'、'.join(UNCLASSIFIED_KINDS)} 之一")
    return dict(raw)


def _keys(where: str, raw: object, required: frozenset[str], allowed: frozenset[str]) -> dict:
    if not isinstance(raw, dict):
        raise _fail(f"{where} 必须是对象")
    unknown = sorted(set(raw) - allowed)
    if unknown:
        raise _fail(f"{where} 有不认识的键: {', '.join(unknown)}")
    absent = sorted(required - set(raw))
    if absent:
        raise _fail(f"{where} 缺少: {', '.join(absent)}")
    return raw


def _text(where: str, raw: object, pattern: re.Pattern[str], what: str) -> str:
    if not isinstance(raw, str) or pattern.fullmatch(raw) is None:
        raise _fail(f"{where} {what}")
    return raw


def _parse_line(where: str, raw: object) -> BsLine:
    data = _keys(where, raw, _LINE_KEYS, _LINE_KEYS)
    line_id = _text(f"{where}.id", data["id"], _ID, "必须是小写字母开头的 1 到 40 个小写字母、数字或下划线")
    if line_id in _RESERVED:
        raise _fail(f"{where}.id {line_id} 是合计行或未归类行的 id，不能用作行 id")
    name = _text(f"{where}.name", data["name"], _NAME, "必须是 1 到 40 个字符、不含控制字符")
    group = data["group"]
    if not isinstance(group, str) or group not in GROUP_SIGN:
        raise _fail(f"{where}.group 只能是 {'、'.join(GROUP_SIGN)} 之一")
    if data["sign"] != GROUP_SIGN[group]:
        raise _fail(f"{where}.sign 与 group 不符：{group} 只能是 {GROUP_SIGN[group]}")
    codes = _codes(f"{where}.codes", data["codes"], may_be_empty=line_id in REQUIRED)
    return BsLine(line_id, name, group, codes, data["sign"])


def _codes(where: str, raw: object, *, may_be_empty: bool) -> dict[str, tuple[str, ...]]:
    if not isinstance(raw, dict) or not raw:
        raise _fail(f"{where} 必须是非空对象（\"*\" 或账套号 → 科目前缀列表）")
    found: dict[str, tuple[str, ...]] = {}
    for key, codes in raw.items():
        if key != DEFAULT_KEY and _ACC.fullmatch(key) is None:
            raise _fail(f"{where} 的键只能是 \"*\" 或三位数字的账套号: {key!r}")
        if not isinstance(codes, list) or not (codes or may_be_empty):
            raise _fail(f"{where}.{key} 必须是{'' if may_be_empty else '非空'}的科目前缀列表")
        items = tuple(_text(f"{where}.{key}", code, _SUBJECT, "里的科目前缀必须是 1 到 20 位数字") for code in codes)
        if len(set(items)) != len(items):
            raise _fail(f"{where}.{key} 有重复的科目前缀")
        found[key] = items
    return found


def _no_overlap(lines: tuple[BsLine, ...]) -> None:
    """同一账套（含缺省）里，不同行的科目前缀不能互为前缀：一个科目只能落在一行，否则重复计数、报表不平。"""
    keys = {key for line in lines for key in line.codes} | {DEFAULT_KEY}
    for key in sorted(keys):
        owner = [(code, line.id) for line in lines for code in line.codes_for(key)]
        for code, line_id in owner:
            clash = next((item for item in owner if item[1] != line_id and item[0].startswith(code)), None)
            if clash is not None:
                raise _fail(f"账套 {key} 的科目前缀 {code}（{line_id}）与 {clash[0]}（{clash[1]}）重叠")
