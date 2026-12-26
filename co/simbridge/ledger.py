"""总账凭证：新增、修改、作废、审核、删除和读取。只核对科目、借贷平衡和状态。"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal

from co.simbridge import snapshot
from co.simbridge.errors import bad, missing, state, unsupported
from co.simbridge.store import Account, Call, Journal, Result, as_count, as_date, number, page, positive_id

# 分录里原样保存的文字列，与读取响应的键相同。
_TEXTS = ("currency", "dept", "person", "customer", "supplier", "item_class", "item", "settle", "doc_no", "doc_date")
_STATES: dict[str, Callable[[Journal], bool]] = {
    "all": lambda one: True,
    "unaudited": lambda one: not one.checker,
    "audited": lambda one: bool(one.checker),
    "posted": lambda one: False,
    "void": lambda one: one.void,
}


def create(call: Call) -> Result:
    head, lines = _content(call)
    date = as_date(head.get("date") or call.login_date, "head.date")
    year = _year(call)
    if date[:4] != year:
        raise bad("制单日期必须在登录年度内", "head.date")
    period, sign = int(date[5:7]), head["sign"]
    used = (one.no for one in call.account.journals.values() if one.key[:3] == (year, period, sign))
    no = 1 + max(used, default=0)
    entry = Journal(period, sign, no, date, call.operator_name, lines, as_count(head.get("attachments"), "head.attachments"))
    call.account.journals[entry.key] = entry
    return Result(_key_body(entry))


def update(call: Call) -> Result:
    entry = _open(call)
    if entry.checker or entry.void:
        raise state("只能修改未审核、未作废的凭证")
    head, lines = _content(call)
    date = as_date(head.get("date") or entry.date, "head.date")
    if head["sign"] != entry.sign or date[:7] != entry.date[:7]:
        raise bad("修改不能改变凭证类别和会计期间", "head")
    entry.date, entry.lines = date, lines
    entry.attachments = as_count(head.get("attachments", entry.attachments), "head.attachments")
    return Result(_key_body(entry))


def delete(call: Call) -> Result:
    entry = _open(call)
    if not entry.void:
        raise state("只能删除已作废的凭证")
    del call.account.journals[entry.key]
    return Result({**_key_body(entry), "deleted": True})


def verify(call: Call) -> Result:
    entry = _open(call)
    if entry.checker or entry.void:
        raise state("凭证已审核或已作废")
    if call.login_date < entry.date:
        raise state("审核日期必须大于等于制单日期")
    entry.checker, entry.audit_date = call.operator_name, call.login_date
    return _stated(entry)


def unverify(call: Call) -> Result:
    entry = _open(call)
    if not entry.checker:
        raise state("凭证未审核")
    entry.checker = entry.audit_date = ""
    return _stated(entry)


def void(call: Call) -> Result:
    entry = _open(call)
    if entry.checker or entry.void:
        raise state("凭证已审核或已作废")
    entry.void = True
    return _stated(entry)


def unvoid(call: Call) -> Result:
    entry = _open(call)
    if not entry.void:
        raise state("凭证未作废")
    entry.void = False
    return _stated(entry)


def load(call: Call) -> Result:
    entry = _open(call)
    blank = dict.fromkeys(("cashier", "poster", "source_system", "source_sign", "source_no", "out_no", "blue_out_no"), "")
    head = {**_summary(entry), "attachments": entry.attachments, "audit_date": entry.audit_date, "error": False, **blank}
    lines = [{"entry": at, **row} for at, row in enumerate(entry.lines, 1)]
    return Result({"ok": True, "voucher": head, "lines": lines})


def listing(call: Call) -> Result:
    body = call.body
    chosen = _STATES.get(body.get("state") or "all")
    if chosen is None:
        raise bad("state 不正确", "state")
    year = _year(call)
    ordered = (one for key, one in sorted(call.account.journals.items()) if key[0] == year)
    rows = [one for one in ordered if chosen(one) and _in_range(one, body)]
    after = body.get("after")
    if after is not None:
        rows = [one for one in rows if _cursor(one) > str(after)]
    items, more = page(rows, body.get("limit"), 50, 200)
    listed = []
    for one in items:
        total = sum((row["debit"] for row in one.lines), Decimal(0))
        listed.append({**_summary(one), "cashier": "", "debit_total": total, "lines": len(one.lines)})
    return Result({"ok": True, "items": listed, "next": _cursor(items[-1]) if more else None})


def _in_range(one: Journal, body: dict) -> bool:
    if not (body.get("period_from") or 1) <= one.period <= (body.get("period_to") or 12):
        return False
    if not (body.get("date_from") or "") <= one.date <= (body.get("date_to") or "9999"):
        return False
    return all(body.get(key) in (None, getattr(one, key)) for key in ("sign", "maker"))


def _cursor(one: Journal) -> str:
    # 与同一年度内 journals 的键同序：期间、类别、凭证号。
    return f"{one.period:02d}|{one.sign}|{one.no:06d}"


def _summary(one: Journal) -> dict:
    body = {"period": one.period, "sign": one.sign, "no": one.no, "date": one.date, "maker": one.maker}
    return {**body, "checker": one.checker, "posted": False, "void": one.void}


def _key_body(one: Journal) -> dict:
    return {"ok": True, "period": one.period, "sign": one.sign, "no": one.no}


def _stated(one: Journal) -> Result:
    found = {"verified": bool(one.checker), "checker": one.checker, "audit_date": one.audit_date, "signed": False}
    found.update(cashier="", posted=False, void=one.void, error=False)
    return Result({**_key_body(one), "state": found})


def _open(call: Call) -> Journal:
    body = call.body
    period, no = positive_id(body.get("period"), "period"), positive_id(body.get("no"), "no")
    key = _year(call), period, str(body.get("sign")), no
    if key not in call.account.journals:
        raise missing("凭证不存在")
    return call.account.journals[key]


def _year(call: Call) -> str:
    # 会计年度取登录日期的年份；请求的 year 是账套库年度。
    return call.login_date[:4]


def _content(call: Call) -> tuple[dict, list[dict]]:
    spec = snapshot.document()["gl"]
    head = snapshot.clean_fields(call.body.get("head"), {"exact": spec["head"], "spans": []}, "head")
    if call.account.archive_name("voucher_sign", head.get("sign")) is None:
        raise bad("凭证类别不存在", "head.sign")
    rows = call.body.get("lines")
    if not isinstance(rows, list) or not spec["lines_min"] <= len(rows) <= spec["lines_max"]:
        raise bad(f"lines 应为 {spec['lines_min']} 到 {spec['lines_max']} 行", "lines")
    lines = [_line(call.account, spec["line"], row, f"lines.{at}") for at, row in enumerate(rows)]
    if sum(row["debit"] - row["credit"] for row in lines) != 0:
        raise bad("借贷不平衡", "lines")
    return head, lines


def _line(account: Account, allowed: list[str], row: object, where: str) -> dict:
    values = snapshot.clean_fields(row, {"exact": allowed, "spans": []}, where)
    for key in ("rate", "qty", "cash_flow"):
        if values.get(key):
            raise unsupported(f"分录字段 {key}", f"{where}.{key}")
    name = account.archive_name("account", values.get("account"))
    if name is None:
        raise bad("科目不存在", f"{where}.account")
    if not values.get("digest"):
        raise bad("缺少摘要", f"{where}.digest")
    debit, credit = (number(values.get(key) or 0, f"{where}.{key}") for key in ("debit", "credit"))
    if bool(debit) == bool(credit):
        raise bad("debit 和 credit 必须且只能填一个", where)
    zero = dict.fromkeys(("debit_fc", "credit_fc", "qty_debit", "qty_credit"), Decimal(0))
    out = {"account": str(values["account"]), "account_name": name, "digest": values["digest"], "debit": debit}
    out.update(credit=credit, **zero, rate=None, cash_flow=[])
    return {**out, **{key: str(values.get(key) or "") for key in _TEXTS}}
