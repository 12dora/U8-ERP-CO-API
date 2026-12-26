"""档案只读：读取、批量读取、列表，以及账套清单。"""

from __future__ import annotations

from calendar import monthrange

from co.simbridge.errors import bad, missing, unsupported
from co.simbridge.store import Account, Call, Result, as_count, page

_GET_MANY_MAX = 100
_LIST_KEYS = frozenset(("archive", "code_prefix", "name_like", "changed_since", "after", "limit", "keys_only"))
_COMMON = frozenset(("acc", "year", "operator", "password_enc", "date"))


def get(call: Call) -> Result:
    return Result(_one(call, call.body.get("code")))


def get_many(call: Call) -> Result:
    codes = call.body.get("codes")
    if not isinstance(codes, list) or not all(isinstance(code, str) for code in codes) or not 1 <= len(codes) <= _GET_MANY_MAX:
        raise bad(f"codes 应为 1 到 {_GET_MANY_MAX} 个编码", "codes")
    rows = _rows(call)
    items = [_one(call, code) if code in rows else _absent(code) for code in codes]
    return Result({"ok": True, "archive": call.body["archive"], "items": items})


def listing(call: Call) -> Result:
    body = call.body
    for key in body:
        if key not in _LIST_KEYS | _COMMON and body[key] is not None:
            raise unsupported(f"筛选条件 {key}", key)
    after, prefix = body.get("after") or "", body.get("code_prefix") or ""
    like, since = (body.get("name_like") or "").lower(), as_count(body.get("changed_since"), "changed_since")
    rows = []
    for code, row in sorted(_rows(call).items()):
        if code > after and code.startswith(prefix) and like in row["fields"]["name"].lower() and row["ufts"] > since:
            rows.append({"code": code, "name": row["fields"]["name"], "ufts": str(row["ufts"])})
            if row.get("class_code"):
                rows[-1]["class_code"] = row["class_code"]
    items, more = page(rows, body.get("limit"), 100, 500)
    if body.get("keys_only"):
        items = [{"code": row["code"], "ufts": row["ufts"]} for row in items]
    out = {"ok": True, "archive": body["archive"], "items": items, "next": items[-1]["code"] if more else None}
    return Result({**out, "watermark": str(call.account.version)})


def account_sets(accounts: dict[str, Account], body: dict, year: int) -> dict:
    asked = body.get("accounts")
    if not isinstance(asked, list) or not all(isinstance(acc, str) for acc in asked):
        raise bad("accounts 必须是字符串数组", "accounts")
    out = []
    for acc in sorted(set(asked) & set(accounts)):
        years = [{"year": one, "periods": _periods(one)} for one in (year - 1, year)]
        item = {"acc": acc, "name": accounts[acc].name, "first_year": year - 1, "currency": "人民币"}
        out.append({**item, "read_only": False, "years": years})
    return {"ok": True, "accounts": out}


def _periods(year: int) -> list[dict]:
    months = ((month, f"{year}-{month:02d}-") for month in range(1, 13))
    return [
        {"period": month, "begin": f"{day}01", "end": f"{day}{monthrange(year, month)[1]:02d}"} for month, day in months
    ]


def _rows(call: Call) -> dict[str, dict]:
    archive = call.body.get("archive")
    if not isinstance(archive, str) or archive not in call.account.archives:
        raise unsupported(f"档案 {archive}", "archive")
    return call.account.archives[archive]


def _one(call: Call, code: object) -> dict:
    row = _rows(call).get(code) if isinstance(code, str) else None
    if row is None:
        raise missing("档案不存在")
    return {"ok": True, "archive": call.body["archive"], "code": code, "fields": dict(row["fields"])}


def _absent(code: object) -> dict:
    return {"code": code, "error": {"code": "not_found", "message": "档案不存在"}}
