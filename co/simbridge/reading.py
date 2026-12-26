"""单据读取：读取、批量读取、列表、查询，以及预演响应里的单据。"""

from __future__ import annotations

from collections.abc import Callable

from co.simbridge import snapshot
from co.simbridge.errors import SimError, bad, unsupported
from co.simbridge.kinds import Kind, children_of, kind_of
from co.simbridge.store import Account, Call, Doc, Result, as_count, page, text
from co.simbridge.vouchers import done_quantity, find, state_of

_COLUMNS = {"cus_code": "ccuscode", "ven_code": "cvencode", "wh_code": "cwhcode", "dep_code": "cdepcode"}
_COLUMNS["person_code"] = "cpersoncode"
# 查询条件名换成列表条件名。
_SEARCH = {"dept": "dep_code", "person": "person_code", "warehouse": "wh_code"}
_SEARCH.update({key: key for key in ("maker", "inventory", "date_from", "date_to", "verified", "closed")})
_LOAD_MANY_MAX = 20
_START = " 00:00:00.000|"

Test = Callable[[dict, Doc, object], bool]
_TESTS: dict[str, Test] = {
    "code": lambda row, doc, want: row["code"] == want,
    "code_like": lambda row, doc, want: str(want).lower() in row["code"].lower(),
    "code_from": lambda row, doc, want: row["code"] >= str(want),
    "code_to": lambda row, doc, want: row["code"] <= str(want),
    "date_from": lambda row, doc, want: row["doc_date"] >= str(want),
    "date_to": lambda row, doc, want: row["doc_date"] <= str(want),
    "maker": lambda row, doc, want: row["maker"] == want,
    "verified": lambda row, doc, want: row["verified"] is want,
    "closed": lambda row, doc, want: row["closed"] is want,
    "red": lambda row, doc, want: row["red"] is want,
    "inventory": lambda row, doc, want: any(line["cinvcode"] == want for line in doc.lines),
    **{key: (lambda row, doc, want, key=key: row[key] == want) for key in _COLUMNS},
}


def load(call: Call) -> Result:
    kind = kind_of(call.body.get("type"))
    return Result(_loaded(call.account, kind, find(call.account, kind, call.body.get("id"))))


def load_many(call: Call) -> Result:
    kind = kind_of(call.body.get("type"))
    ids = call.body.get("ids")
    if not isinstance(ids, list) or not 1 <= len(ids) <= _LOAD_MANY_MAX:
        raise bad(f"ids 应为 1 到 {_LOAD_MANY_MAX} 个", "ids")
    items = []
    for one in ids:
        try:
            items.append(_loaded(call.account, kind, find(call.account, kind, one)))
        except SimError as exc:
            if exc.status != 404:
                raise
            items.append({"id": one, "error": {"code": exc.code, "message": exc.message}})
    return Result({"ok": True, "type": kind.name, "items": items})


def listing(call: Call) -> Result:
    body = call.body
    kind = kind_of(body.get("type"))
    wanted = body.get("filter") or {}
    if not isinstance(wanted, dict):
        raise bad("filter 必须是对象", "filter")
    after, since = as_count(body.get("after"), "after"), as_count(body.get("changed_since"), "changed_since")
    rows = [row for row in _matched(call.account, kind, wanted) if row["id"] > after and int(row["ufts"]) > since]
    items, more = page(rows, body.get("limit"), 100, 500)
    if body.get("keys_only"):
        items = [{key: row[key] for key in ("id", "code", "ufts")} for row in items]
    out = {"ok": True, "type": kind.name, "items": items, "next": items[-1]["id"] if more else None}
    return Result({**out, "watermark": str(call.account.version)})


def search(call: Call) -> Result:
    body = call.body
    kind = kind_of(body.get("type"))
    wanted = {name: body[key] for key, name in _SEARCH.items() if body.get(key) is not None}
    for key in ("source_type", "source_id", "source_code", "settled", "defines"):
        if body.get(key) is not None:
            raise unsupported(f"查询条件 {key}", key)
    if body.get("code_like") is not None:
        wanted["code_like"] = body["code_like"]
    if body.get("partner") is not None:
        wanted["cus_code" if kind.archive == "customer" else "ven_code"] = body["partner"]
    order = body.get("order") or "asc"
    if order not in ("asc", "desc"):
        raise bad("order 只能是 asc 或 desc", "order")
    rows = _matched(call.account, kind, wanted)
    rows = _newest_first(rows, body.get("after")) if order == "desc" else _oldest_first(rows, body.get("after"))
    items, more = page(rows, body.get("limit"), 50, 200)
    for row in items:
        row["partner_name"] = call.account.archive_name(kind.archive, row["cus_code"] or row["ven_code"])
    last = items[-1] if more else None
    out: dict = {"ok": True, "type": kind.name, "items": items, "next": last and last["id"]}
    if order == "desc":
        out.update(order="desc", next=last and f"{last['doc_date']}{_START}{last['id']}")
    if body.get("order") is not None:
        out["order_applied"] = True
    return Result(out)


def dry_docs(account: Account, keys: list[tuple[str, int]]) -> list[dict]:
    """预演响应的 docs：数字写成 JSON 数字；事务里已删除的只有 state。"""
    out = []
    for name, doc_id in keys[:10]:
        doc = account.docs.get((name, doc_id))
        if doc is None:
            out.append({"type": name, "id": doc_id, "state": "deleted"})
            continue
        head, lines = _view(account, kind_of(name), doc)
        out.append({"type": name, "id": doc_id, "code": doc.code, "state": "exists", "head": head, "lines": lines})
        out[-1]["lines_total"] = len(lines)
    return out


def _loaded(account: Account, kind: Kind, doc: Doc) -> dict:
    head, lines = _view(account, kind, doc)
    body = {"ok": True, "type": kind.name, "id": doc.id, "code": doc.code, "head": _texts(head)}
    return {**body, "lines": [_texts(row) for row in lines], "state": state_of(kind, doc)}


def _view(account: Account, kind: Kind, doc: Doc) -> tuple[dict, list[dict]]:
    columns = snapshot.kinds()[kind.name]["tables"]
    head = {columns["id"].lower(): doc.id, columns["code"].lower(): doc.code, "cmaker": doc.maker, **doc.head}
    if doc.verifier:
        head[columns["verifier"].lower()] = doc.verifier
        head[columns["verify_date"].lower()] = doc.verified_at
    lines = []
    for row in doc.lines:
        used = {child.done: done_quantity(account, child, row[kind.line_id]) for child in children_of(kind.name)}
        lines.append({**row, **{key: value for key, value in used.items() if value}})
    return head, lines


def _texts(values: dict) -> dict[str, str]:
    return {key: text(value) for key, value in values.items()}


def _row(kind: Kind, doc: Doc) -> dict:
    row = {"id": doc.id, "code": doc.code, "doc_date": doc.date}
    row.update({key: doc.head.get(column) for key, column in _COLUMNS.items()})
    row.update(maker=doc.maker, verifier=doc.verifier or None, verified_at=doc.verified_at or None, closer=None)
    closed = False if kind.closable else None
    return {**row, "verified": bool(doc.verifier), "closed": closed, "red": False, "ufts": str(doc.ufts)}


def _matched(account: Account, kind: Kind, wanted: dict) -> list[dict]:
    """按主键升序、满足全部条件的表头。"""
    for key in wanted:
        if key not in _TESTS:
            raise unsupported(f"筛选条件 {key}", f"filter.{key}")
    out = []
    for doc in sorted(account.of_kind(kind.name), key=lambda one: one.id):
        row = _row(kind, doc)
        if all(want is None or _TESTS[key](row, doc, want) for key, want in wanted.items()):
            out.append(row)
    return out


def _oldest_first(rows: list[dict], after: object) -> list[dict]:
    start = as_count(after, "after")
    return [row for row in rows if row["id"] > start]


def _newest_first(rows: list[dict], after: object) -> list[dict]:
    rows = sorted(rows, key=lambda row: (row["doc_date"], row["id"]), reverse=True)
    if after is None:
        return rows
    date, mark, last = after.partition(_START) if isinstance(after, str) else ("", "", "")
    if not mark or not last.isdecimal():
        raise bad("after 不是 desc 的游标", "after")
    return [row for row in rows if (row["doc_date"], row["id"]) < (date, int(last))]


