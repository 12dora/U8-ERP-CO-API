"""发货单修改表头扩展自定义项 chdefineN（vouchers/update type=dispatch，DispatchList_extradefine），再审核。

dispatch-hdefine-update：按列目录查 DispatchList_extradefine 的 chdefine1–4（账套没有的列跳过，四列都没有记 N/A），
  按列类型各编一个值（文本 DEMO- + 随机 + 列序、截到列宽；整数列和小数位为 0 的数值列 2，其余数值列 1.5；日期今天）→
  挑一个不管货位的仓库里可用量 >= 4 的可销售简单存货，自建 1 行销售订单并审核，参照生成发货单（不审核）→
  生单后这些列都是空 →
  拒绝：账套没有的一列 chdefineN（编号最大的，没有时跳过）→ 400，消息含「扩展自定义项」，列值仍空 →
  预演：dry_run → 200、dry_run=true，docs 的发货单表头读回各列的值，库里仍空 →
  正式（带幂等键）→ 200、同一张发货单；库里 DispatchList_extradefine 和 vouchers/load 的表头读回各列的值 →
  同一幂等键、同一正文重放 → 200、同一张，发货单修改系统时间 dmodifysystime 不变（没有该列时注明未核对）→
  只给空串的一列（空值等于没给，没有别的修改）→ 400，列值不变 →
  审核预演 → 200、dry_run=true，仍未审核 → 正式审核 → 审核人等于响应的 verified_by，列值不变 →
  弃审、删除发货单、弃审删除订单。清理前按订单行对账（生单、审核响应 504 或超时时，未登记的发货单补删、已审核的补弃审），
  清理之后按对账到的每张发货单核对表头行、扩展表行都已没有。
发货单启用了审批流（审核 409 workflow_enabled）时不做审核，说明里写明。
步骤 kind 为 "custom"，sql_name 是操作名（DISPATCH_HDEFINE_OPS 并入 ops_run）。挑不到数据记 N/A。
"""

from __future__ import annotations

import os
from dataclasses import dataclass, field
from decimal import Decimal, InvalidOperation

from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.dispatch_hdefine_update_sql import (
    WANTED,
    absent_col_sql,
    by_line_sql,
    cols_sql,
    gone_sql,
    head_col,
    head_sql,
    mod_col_sql,
    mod_time_sql,
)
from co.e2e.casespec.dispatch_line_bdefine_sql import kind_of
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _SALE_TAGS, _Fail, _NotApplicable, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot, so_line_sql

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_UPDATE = "/v1/vouchers/update"
_LOAD = "/v1/vouchers/load"
_QTY = 2
_INTS = frozenset(("int", "smallint", "tinyint", "bigint"))
_FIXED = frozenset(("decimal", "numeric"))


@dataclass
class _State:
    """清理对账用：用例订单行、已登记删除的发货单、已登记弃审的发货单。"""

    so_line: str = ""
    dls: set[int] = field(default_factory=set)
    unverify: set[int] = field(default_factory=set)


@dataclass
class _Col:
    name: str
    kind: str
    value: str


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _value(index: int, type_name: str, size: tuple[int, int], today: str) -> str:
    """size 是（文本列宽，小数位）。"""
    kind = kind_of(type_name)
    if kind == "number":
        whole = type_name.strip().lower() in _INTS or (type_name.strip().lower() in _FIXED and size[1] == 0)
        return "2" if whole else "1.5"
    if kind == "date":
        return today
    text = "DEMO-" + os.urandom(2).hex().upper() + str(index + 1)
    return text[: size[0]] if size[0] > 0 else text


def _cols(run: _Run) -> list[_Col]:
    """账套有的 chdefine1–4 和各自的值；类型不认识或文本列宽为 0 的跳过。"""
    cols: list[_Col] = []
    for row in run.cells(cols_sql()):
        parts = row.strip().split("|")
        if len(parts) != 4 or not head_col(parts[0]) or not kind_of(parts[1]):
            continue
        width = int(parts[2]) if parts[2].lstrip("-").isdigit() else 0
        scale = int(parts[3]) if parts[3].isdigit() else 0
        if kind_of(parts[1]) == "text" and width == 0:
            continue
        value = _value(len(cols), parts[1], (width, scale), run.env.today)
        cols.append(_Col(head_col(parts[0]), kind_of(parts[1]), value))
    return cols


def _same(kind: str, want: str, got: object) -> bool:
    text = "" if got is None else str(got).strip()
    if not want or not text:
        return want == text
    if kind == "date":
        return text[:10] == want
    if kind == "number":
        try:
            return Decimal(text) == Decimal(want)
        except InvalidOperation:
            return False
    return text.lower() == want.lower()


def _check_map(where: str, head: dict, cols: list[_Col]) -> None:
    low = {str(key).lower(): value for key, value in head.items()}
    for col in cols:
        if not _same(col.kind, col.value, low.get(col.name)):
            raise _Fail(f"{where} {col.name} 应为 {col.value}，实际 {low.get(col.name)}")


def _stored(run: _Run, dl: int, cols: list[_Col], filled: bool) -> str:
    """库里的表头：各列为请求值（filled）或空；返回审核人。"""
    row = run.cell(head_sql(str(dl), [(col.name, col.kind) for col in cols]))
    parts = row.split("|")
    if len(parts) != 1 + len(cols):
        raise _Fail(f"发货单 {dl} 表头读不出：{row or '无'}")
    for col, got in zip(cols, parts[1:]):
        want = col.value if filled else ""
        if not _same(col.kind, want, got):
            raise _Fail(f"库里 {col.name} 应为 {want or '空'}，实际 {got or '空'}")
    return parts[0]


def _ship(run: _Run, so: int, wh: str, state: _State) -> int:
    state.so_line = run.cell(so_line_sql(str(so)))
    line = {"source_line_id": int(state.so_line or 0), "quantity": _QTY, "cWhCode": wh}
    body = {"type": "dispatch", "id": so, "head": {"cWhCode": wh, "dDate": run.env.today}, "lines": [line]}
    dl = run.made(_GEN, body, "参照订单生成发货单（不审核）")
    run.drop("dispatch", dl)
    state.dls.add(dl)
    return dl


def _refuse(run: _Run, dl: int, cols: list[_Col]) -> str:
    col = head_col(run.cell(absent_col_sql()))
    if not col:
        return "chdefine1–99 都有，未做缺列拒绝"
    status, payload = run.send(_UPDATE, {"type": "dispatch", "id": dl, "head": {col: "DEMO-001"}})
    if status != 400 or "扩展自定义项" not in str(payload.get("message")):
        raise _Fail(f"缺列 {col} 应 400「账套没有扩展自定义项」，实际 {_brief(status, payload)}")
    _stored(run, dl, cols, False)
    return f"缺列 {col} 400"


def _dry(run: _Run, body: dict, cols: list[_Col]) -> None:
    payload = run.ok(_UPDATE, {**body, "dry_run": True}, "预演修改表头扩展自定义项")
    if payload.get("dry_run") is not True:
        raise _Fail("预演响应应带 dry_run=true")
    _stored(run, body["id"], cols, False)
    for doc in payload.get("docs") or []:
        if isinstance(doc, dict) and doc.get("type") == "dispatch" and isinstance(doc.get("head"), dict):
            _check_map("预演 docs 的发货单表头", doc["head"], cols)
            return
    raise _Fail("预演 docs 里没有发货单表头")


def _mod_time(run: _Run, dl: int) -> str | None:
    """修改系统时间；账套没有该列时 None（不核对重放没再写）。"""
    if run.cell(mod_col_sql()) != "1":
        return None
    return run.cell(mod_time_sql(str(dl)))


def _write(run: _Run, keyed: dict, cols: list[_Col]) -> str:
    dl = keyed["id"]
    stamps = []
    for what in ("修改表头扩展自定义项（带幂等键）", "同一幂等键重放"):
        payload = run.ok(_UPDATE, keyed, what)
        if payload.get("id") != dl:
            raise _Fail(f"{what}应返回发货单 {dl}，实际 {payload.get('id')}")
        _stored(run, dl, cols, True)
        stamps.append(_mod_time(run, dl))
    if stamps[0] is not None and stamps[1] != stamps[0]:
        raise _Fail(f"幂等重放不应再保存：修改时间 {stamps[0]} → {stamps[1]}")
    loaded = run.ok(_LOAD, {"type": "dispatch", "id": dl}, "读取发货单")
    _check_map("vouchers/load 的表头", loaded.get("head") or {}, cols)
    return "重放同一张、修改时间不变" if stamps[0] is not None else "重放同一张（账套没有 dmodifysystime，未核对修改时间）"


def _blank(run: _Run, dl: int, cols: list[_Col]) -> None:
    """空串等于没给（同生单）：只给空串、没有别的修改 → 400，列值不变。"""
    status, payload = run.send(_UPDATE, {"type": "dispatch", "id": dl, "head": {cols[0].name: ""}})
    if status != 400:
        raise _Fail(f"只给空串的 {cols[0].name} 应 400「没有要修改的内容」，实际 {_brief(status, payload)}")
    _stored(run, dl, cols, True)


def _verify(run: _Run, dl: int, cols: list[_Col], state: _State) -> str:
    body = {"type": "dispatch", "id": dl, "action": "verify"}
    status, payload = run.send(_VERIFY, {**body, "dry_run": True})
    if status == 409 and payload.get("code") == "workflow_enabled":
        return "发货单启用了审批流，未做审核"
    if status != 200 or payload.get("dry_run") is not True:
        raise _Fail(f"审核预演应 200 且 dry_run=true，实际 {_brief(status, payload)}")
    if _stored(run, dl, cols, True):
        raise _Fail("审核预演后发货单不应已审核")
    payload = run.ok(_VERIFY, body, "审核发货单")
    run.unverify("dispatch", dl)
    state.unverify.add(dl)
    who = str(payload.get("verified_by") or "").strip()
    stored = _stored(run, dl, cols, True)
    if not who or stored != who:
        raise _Fail(f"审核人应为响应的 {who or '空'}，库里 {stored or '空'}")
    return f"审核（{who}）后列值不变"


def _run_body(run: _Run, state: _State) -> tuple[str, str]:
    cols = _cols(run)
    if not cols:
        raise _NotApplicable("账套的 DispatchList_extradefine 没有可写的 chdefine1–4")
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货")
    so = _sale_order(run, parts, _QTY)
    dl = _ship(run, so, safe_lot(parts[5]), state)
    if _stored(run, dl, cols, False):
        raise _Fail("新生成的发货单不应已审核")
    refused = _refuse(run, dl, cols)
    body = {"type": "dispatch", "id": dl, "head": {col.name: col.value for col in cols}}
    _dry(run, body, cols)
    replayed = _write(run, {**body, "idempotency_key": "e2e-dlhd-" + os.urandom(8).hex()}, cols)
    _blank(run, dl, cols)
    verified = _verify(run, dl, cols, state)
    used = [col.name for col in cols]
    skipped = [name for name in WANTED if name not in used]
    tail = f"；账套没有 {'、'.join(skipped)}，未测" if skipped else ""
    return "PASS", (
        f"订单 {so} 生成发货单 {dl}，改了 {'、'.join(used)}（预演 docs、库、load 读回，{replayed}）{tail}；"
        f"{refused}；空串 400；{verified}"
    )


def dispatch_hdefine_update(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    run = _Run(env, spec)
    state = _State()
    try:
        result = _run_body(run, state)
    except _NotApplicable as exc:
        result = ("N/A", str(exc)[:240])
    except (_Fail, KeyError, RuntimeError, ValueError) as exc:
        result = ("FAIL", str(exc)[:240])
    problems = [_reconcile(run, state), run.cleanup()]
    problems.extend(_gone(run, dl) for dl in sorted(state.dls))
    bad = "；".join(item for item in problems if item)
    if not bad:
        return result
    head = result[1] + "；" if result[0] == "FAIL" else ""
    return "FAIL", (head + "清理：" + bad)[:240]


def _reconcile(run: _Run, state: _State) -> str:
    """清理前按订单行找发货单（生单、审核响应 504 或超时时）：没登记删除的补登记删除，已审核而没登记弃审的补登记弃审
    （后进先出，弃审先于删除，都先于订单的弃审、删除）。"""
    if not state.so_line:
        return ""
    try:
        rows = [row.split("|") for row in run.cells(by_line_sql(state.so_line))]
    except (RuntimeError, ValueError) as exc:
        return "按订单行对账失败：" + str(exc)[:120]
    found = []
    for row in rows:
        if len(row) != 2 or not row[0].isdigit():
            continue
        dl = int(row[0])
        if dl not in state.dls:
            state.dls.add(dl)
            run.drop("dispatch", dl)
            found.append(f"未登记的发货单 {dl}")
        if row[1] and dl not in state.unverify:
            state.unverify.add(dl)
            run.unverify("dispatch", dl)
            found.append(f"已审核未登记弃审的发货单 {dl}")
    return ("对账找出" + "、".join(found)) if found else ""


def _gone(run: _Run, dl: int) -> str:
    try:
        got = run.cell(gone_sql(str(dl)))
    except (RuntimeError, ValueError) as exc:
        return "清理核对失败：" + str(exc)[:120]
    return "" if got == "0|0" else f"清理后发货单 {dl} 仍有残留（表头行|扩展表行）{got}"


DISPATCH_HDEFINE_OPS = {"dispatch_hdefine_update": dispatch_hdefine_update}
_ROUTES = (_CREATE, _VERIFY, _GEN, _UPDATE, _LOAD, _DELETE)


def dispatch_hdefine_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="dispatch_hdefine_update", id_from="none")
    title = (
        "未审核发货单修改表头扩展自定义项 chdefine1–4：缺列 400、预演不落库且 docs 带值，正式写入 DispatchList_extradefine "
        "并在库和 vouchers/load 读回，幂等重放同一张，空串等于没给；再审核（预演不审核、审核人为操作员、列值不变），清理后无残留"
    )
    return [CaseSpec("dispatch-hdefine-update", title, (), (step,), True, tags=_SALE_TAGS, routes=_ROUTES)]
