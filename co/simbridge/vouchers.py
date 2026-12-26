"""单据写入：新增、修改、审核、弃审、删除、参照生单。只有状态和数量规则，不计算金额。"""

from __future__ import annotations

from decimal import Decimal

from co.simbridge import snapshot
from co.simbridge.errors import SimError, bad, missing, state, unsupported
from co.simbridge.kinds import Kind, children_of, kind_of
from co.simbridge.store import Account, Call, Doc, Result, as_date, number, positive_id

# 往来单位以外、填了就要在档案里存在的字段。
_REFS = {"cinvcode": "inventory", "cwhcode": "warehouse", "cdepcode": "department", "cpersoncode": "person"}


def create(call: Call) -> Result:
    kind = kind_of(call.body.get("type"))
    if call.body.get("overwrite") is not None:
        raise unsupported("字段 overwrite", "overwrite")
    spec = snapshot.writable(kind.name, "create")
    head = _head(call.account, kind, call.body.get("head"), spec)
    if not head.get(kind.partner):
        raise bad(f"缺少 {kind.partner}", f"head.{kind.partner}")
    rows = _rows(call.body.get("lines"), spec, "lines")
    lines = [_new_line(call.account, spec, row, f"lines.{at}") for at, row in enumerate(rows)]
    doc = _add(call, kind, head, lines)
    return Result({**_saved(kind, doc), "lines": len(doc.lines)}, [(kind.name, doc.id)])


def update(call: Call) -> Result:
    kind, doc = _open_doc(call)
    for key in ("dispatch", "reverify", "unverify", "overwrite"):
        if call.body.get(key) is not None:
            raise unsupported(f"字段 {key}", key)
    _editable(call.account, kind, doc)
    spec = snapshot.writable(kind.name, "update")
    head, changes = call.body.get("head") or {}, call.body.get("lines") or []
    if not head and not changes:
        raise bad("没有要修改的内容")
    doc.head.update(_head(call.account, kind, head, spec))
    doc.head = _filled(doc.head)
    if not doc.head.get(kind.partner):
        raise bad(f"{kind.partner} 不能为空", f"head.{kind.partner}")
    doc.date = as_date(doc.head.setdefault(kind.date, doc.date), f"head.{kind.date}")
    _touch_all(call.account, kind, doc)  # 删行之前先记下原来的来源行
    _change_lines(call.account, kind, doc, _rows(changes, {**spec, "lines_min": 0}, "lines"))
    _touch_all(call.account, kind, doc)
    return Result({**_saved(kind, doc), "lines": len(doc.lines)}, [(kind.name, doc.id)])


def verify(call: Call) -> Result:
    kind, doc = _open_doc(call)
    action = call.body.get("action")
    if action not in ("verify", "unverify"):
        raise unsupported(f"操作 {action}", "action")
    if (action == "verify") == bool(doc.verifier):
        raise state("单据已审核" if doc.verifier else "单据未审核")
    if action == "unverify":
        _no_downstream(call.account, kind, doc)
    doc.verifier = call.operator_name if action == "verify" else ""
    doc.verified_at = call.login_date if action == "verify" else ""
    call.account.touch(doc)
    body = {"ok": True, "acc": call.account.acc, "type": kind.name, "id": doc.id, "action": action}
    body.update(verified_by=doc.verifier, verified_at=doc.verified_at)
    return Result(body, [(kind.name, doc.id)])


def verify_as(kind: str):
    """两条专用审核路由：类型由路由决定。"""

    def run(call: Call) -> Result:
        call.body["type"] = kind
        return verify(call)

    return run


def delete(call: Call) -> Result:
    kind, doc = _open_doc(call)
    _editable(call.account, kind, doc)
    _touch_all(call.account, kind, doc)
    del call.account.docs[kind.name, doc.id]
    return Result({"ok": True, "type": kind.name, "id": doc.id, "deleted": True}, [(kind.name, doc.id)])


def generate(call: Call) -> Result:
    kind = kind_of(call.body.get("type"))
    source = call.body.get("source_type") or kind.source
    if not kind.source or source != kind.source:
        raise unsupported(f"参照 {source or '其他单据'} 生成 {kind.name}", "source_type")
    for key in ("source_ids", "merge_rules", "code_to_head"):
        if call.body.get(key) is not None:
            raise unsupported(f"字段 {key}", key)
    spec = snapshot.writable(kind.name, "generate", source)
    lines: list[dict] = []
    origins: list[Doc] = []
    for where, item in _sources(call.body):
        origin = _origin(call.account, source, item.get("id"), where)
        origins.append(origin)
        lines += _pulled(call.account, (kind, spec), origin, (item.get("lines"), where))
    partners = {origin.head[kind.partner] for origin in origins}
    if len(partners) > 1:
        raise SimError(409, "u8_rejected", "来源单据的往来单位不同")
    head = {kind.partner: partners.pop(), **_head(call.account, kind, call.body.get("head") or {}, spec["head"])}
    doc = _add(call, kind, head, lines)
    _touch_all(call.account, kind, doc)
    ids = [origin.id for origin in origins]
    body = {**_saved(kind, doc), "source_type": source, "source_id": ids[0], "lines": len(lines)}
    if call.body.get("sources") is not None:
        body["source_ids"] = ids
    return Result(body, [(source, one) for one in ids] + [(kind.name, doc.id)], source)


def find(account: Account, kind: Kind, doc_id: object) -> Doc:
    doc = account.docs.get((kind.name, positive_id(doc_id, "id")))
    if doc is None:
        raise missing()
    return doc


def done_quantity(account: Account, child: Kind, line_id: object, skip: dict | None = None) -> Decimal:
    """来源行已被下游单据使用的数量。"""
    rows = (row for doc in account.of_kind(child.name) for row in doc.lines)
    return sum((row["iquantity"] for row in rows if row is not skip and row.get(child.link) == line_id), Decimal(0))


def state_of(kind: Kind, doc: Doc) -> dict:
    out = {"verified": bool(doc.verifier), "verifier": doc.verifier, "verified_at": doc.verified_at}
    if kind.closable:
        out["closed"] = False
    return out


def _saved(kind: Kind, doc: Doc) -> dict:
    return {"ok": True, "type": kind.name, "id": doc.id, "code": doc.code, "state": state_of(kind, doc)}


def _open_doc(call: Call) -> tuple[Kind, Doc]:
    kind = kind_of(call.body.get("type"))
    return kind, find(call.account, kind, call.body.get("id"))


def _editable(account: Account, kind: Kind, doc: Doc) -> None:
    if doc.verifier:
        raise state("单据已审核，请先弃审")
    _no_downstream(account, kind, doc)


def _no_downstream(account: Account, kind: Kind, doc: Doc) -> None:
    for child in children_of(kind.name):
        if any(done_quantity(account, child, row[kind.line_id]) for row in doc.lines):
            raise state(f"单据已有下游单据（{child.name}）")


def _add(call: Call, kind: Kind, head: dict, lines: list[dict]) -> Doc:
    account = call.account
    head = _filled(head)
    date = as_date(head.setdefault(kind.date, call.login_date), f"head.{kind.date}")
    doc_id = account.new_id()
    for row in lines:
        row[kind.line_id] = account.new_id()
    doc = Doc(kind.name, doc_id, f"{doc_id - 1000000:010d}", date, call.operator_name, head, lines)
    account.docs[kind.name, doc_id] = doc
    account.touch(doc)
    return doc


def _touch_all(account: Account, kind: Kind, doc: Doc) -> None:
    """本单和来源单据的行版本都要变：来源行的累计数量随本单改变。"""
    account.touch(doc)
    links = {row.get(kind.link) for row in doc.lines} if kind.source else set()
    for origin in account.of_kind(kind.source) if links else ():
        if any(row[kind_of(kind.source).line_id] in links for row in origin.lines):
            account.touch(origin)


def _head(account: Account, kind: Kind, values: object, spec: dict) -> dict:
    head = snapshot.clean_fields(values, spec.get("head", spec), "head")
    if head.get("red") not in (None, False, 0):
        raise unsupported("红字单据", "head.red")
    _check_refs(account, {kind.partner: kind.archive, **_REFS}, head, "head")
    return head


def _check_refs(account: Account, refs: dict[str, str], values: dict, where: str) -> None:
    for name, archive in refs.items():
        code = values.get(name)
        if code not in (None, "") and account.archive_name(archive, code) is None:
            raise bad(f"{name} 不存在：{code}", f"{where}.{name}")


def _rows(rows: object, spec: dict, where: str) -> list[dict]:
    if not isinstance(rows, list) or not all(isinstance(row, dict) for row in rows):
        raise bad(f"{where} 必须是对象数组", where)
    if not max(spec["lines_min"], 0) <= len(rows) <= spec["lines_max"]:
        raise bad(f"{where} 应为 {spec['lines_min']} 到 {spec['lines_max']} 行", where)
    return rows


def _line_values(account: Account, spec: dict, row: dict, where: str) -> dict:
    values = snapshot.clean_fields(row, spec["lines"], where)
    for key in ("serials", "positions"):
        if key in values:
            raise unsupported(f"字段 {key}", f"{where}.{key}")
    if values.get("cinvcode") == "":
        raise bad("cinvcode 不能为空", f"{where}.cinvcode")
    if "iquantity" in values:
        values["iquantity"] = _quantity(values["iquantity"], f"{where}.iquantity")
    _check_refs(account, _REFS, values, where)
    return values


def _quantity(value: object, where: str) -> Decimal:
    got = number(value, where)
    if got <= 0:
        raise unsupported("小于等于 0 的数量", where)
    return got


def _new_line(account: Account, spec: dict, row: dict, where: str) -> dict:
    values = _line_values(account, spec, row, where)
    for name in ("cinvcode", "iquantity"):
        if not values.get(name):
            raise bad(f"缺少 {name}", f"{where}.{name}")
    return _filled(values)


def _change_lines(account: Account, kind: Kind, doc: Doc, rows: list[dict]) -> None:
    spec = snapshot.writable(kind.name, "update")
    seen: set[int] = set()
    for at, row in enumerate(rows):
        where = f"lines.{at}"
        op = row.get("op")
        fields = {key: value for key, value in row.items() if key not in ("op", "line_id")}
        if op == "add":
            _reject_add(row, doc, kind, where)
            doc.lines.append({**_new_line(account, spec, fields, where), kind.line_id: account.new_id()})
            continue
        if op not in ("update", "delete"):
            raise bad("op 只能是 add、update 或 delete", f"{where}.op")
        line = _own_line(doc, kind, row.get("line_id"), where)
        if line[kind.line_id] in seen:
            raise bad("明细行重复", f"{where}.line_id")
        seen.add(line[kind.line_id])
        if bool(fields) != (op == "update"):
            raise bad("update 至少改一个字段，delete 只能有 op 和 line_id", where)
        if op == "delete":
            doc.lines.remove(line)
        else:
            _change_line(account, kind, line, (_line_values(account, spec, fields, where), where))
    if not doc.lines:
        raise bad("不能删除全部明细", "lines")


def _reject_add(row: dict, doc: Doc, kind: Kind, where: str) -> None:
    if "line_id" in row:
        raise bad("add 不能带 line_id", f"{where}.line_id")
    if kind.link and any(kind.link in line for line in doc.lines):
        raise unsupported("给参照生成的单据增加行", f"{where}.op")


def _own_line(doc: Doc, kind: Kind, line_id: object, where: str) -> dict:
    wanted = positive_id(line_id, f"{where}.line_id")
    for line in doc.lines:
        if line[kind.line_id] == wanted:
            return line
    raise bad("明细行不存在", f"{where}.line_id")


def _change_line(account: Account, kind: Kind, line: dict, change: tuple[dict, str]) -> None:
    values, where = change
    if kind.link in line:
        if "cinvcode" in values:
            raise bad("参照生成的行不能改存货", f"{where}.cinvcode")
        if "iquantity" in values:
            origin = _source_line(account, kind, line[kind.link])
            _enough(account, kind, origin, (values["iquantity"], line))
    line.update(values)
    kept = _filled(line)
    line.clear()
    line.update(kept)


def _source_line(account: Account, kind: Kind, line_id: int) -> dict:
    key = kind_of(kind.source).line_id
    return next(row for doc in account.of_kind(kind.source) for row in doc.lines if row[key] == line_id)


def _enough(account: Account, kind: Kind, origin: dict, wanted: tuple[Decimal, dict | None]) -> None:
    quantity, skip = wanted
    used = done_quantity(account, kind, origin[kind_of(kind.source).line_id], skip)
    if used + quantity > origin["iquantity"]:
        raise state("超过可生单数量")


def _sources(body: dict) -> list[tuple[str, dict]]:
    sources = body.get("sources")
    if sources is None:
        return [("", {"id": body.get("id"), "lines": body.get("lines")})]
    if body.get("id") is not None or body.get("lines") is not None:
        raise bad("sources 不能与 id、lines 同时给", "sources")
    if not isinstance(sources, list) or not sources or not all(isinstance(item, dict) for item in sources):
        raise bad("sources 必须是对象数组", "sources")
    if len({item.get("id") for item in sources}) != len(sources):
        raise bad("来源单据重复", "sources")
    return [(f"sources.{at}.", item) for at, item in enumerate(sources)]


def _origin(account: Account, source: str, doc_id: object, where: str) -> Doc:
    doc = account.docs.get((source, positive_id(doc_id, f"{where}id")))
    if doc is None:
        raise missing("来源单据不存在")
    if not doc.verifier:
        raise state("来源单据未审核")
    return doc


def _pulled(account: Account, target: tuple[Kind, dict], origin: Doc, asked: tuple[object, str]) -> list[dict]:
    """从一张来源单据取行，数量不超过来源行的剩余数量。"""
    kind, spec = target
    rows, prefix = asked
    key = kind_of(kind.source).line_id
    out: list[dict] = []
    for at, row in enumerate(_rows(rows, spec, f"{prefix}lines")):
        where = f"{prefix}lines.{at}"
        line = _own_line(origin, kind_of(kind.source), row.get("source_line_id"), where)
        if any(done[kind.link] == line[key] for done in out):
            raise bad("来源明细重复", f"{where}.source_line_id")
        quantity = _quantity(row.get("quantity"), f"{where}.quantity")
        _enough(account, kind, line, (quantity, None))
        fields = {name: value for name, value in row.items() if name not in ("source_line_id", "quantity")}
        values = _line_values(account, spec, fields, where)
        base = {"cinvcode": line["cinvcode"], "iquantity": quantity, kind.link: line[key]}
        out.append(_filled({**base, **values}))
    return out


def _filled(values: dict) -> dict:
    return {key: value for key, value in values.items() if value != ""}
