"""销售出库单修改表头扩展自定义项 chdefineN（vouchers/update type=sale_out，rdrecord32_extradefine），再审核、弃审。

sale-out-hdefine-update：按列目录查 rdrecord32_extradefine 的 chdefine5–8（账套没有的列跳过，
  四列都没有记 N/A），按列类型各编一个值（数值列 1234.5 / 10 / 2468.5 / 1220，整数列和小数位为 0 的数值列取整；
  文本列同样的数字文本、截到列宽；日期今天）→ 挑一个不管货位的仓库里可用量 >= 4 的可销售简单存货，自建 1 行销售订单
  并审核，参照生成发货单并审核，参照发货单生成销售出库单（不审核）→ 生单后这些列都是空 →
  拒绝：账套没有的一列 chdefineN（编号最大的，没有时跳过）→ 400，消息含「扩展自定义项」，列值仍空 →
  预演：dry_run → 200、dry_run=true，docs 的出库单表头读回各列的值，库里仍空 →
  正式（只给这些列、带幂等键）→ 200、同一张出库单；库里 rdrecord32_extradefine 和 vouchers/load 的表头读回各列的值 →
  同一幂等键重放 → 200、同一张 →
  只给空串的一列（空值等于没给，没有别的修改）→ 400；空串与表头备注一起改 → 200，列值都不变 →
  审核预演 → 200、dry_run=true，仍未审核 → 正式审核 → 审核人等于响应的 verified_by，列值不变 →
  已审核再改 → 409 state_mismatch，列值不变 → 弃审 → 审核人为空，列值不变 →
  删除出库单、弃审删除发货单、弃审删除订单。清理前按发货行对账（生单、审核响应 504 或超时时，未登记的出库单补删、
  已审核的补弃审），清理之后按对账到的每张出库单核对表头行、扩展表行都已没有。
步骤 kind 为 "custom"，sql_name 是操作名（SALE_OUT_HDEFINE_OPS 并入 ops_run）。挑不到数据记 N/A。
"""

from __future__ import annotations

import os
from dataclasses import dataclass, field

from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.dispatch_hdefine_update import _brief, _check_map, _Col, _same
from co.e2e.casespec.dispatch_hdefine_update_sql import head_col
from co.e2e.casespec.dispatch_line_bdefine_sql import kind_of
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_out_hdefine_update_sql import (
    WANTED,
    out_absent_sql,
    out_cols_sql,
    out_gone_sql,
    out_head_sql,
    outs_by_line_sql,
)
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _Fail, _NotApplicable, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_UPDATE = "/v1/vouchers/update"
_LOAD = "/v1/vouchers/load"
_QTY = 2
_INTS = frozenset(("int", "smallint", "tinyint", "bigint"))
_FIXED = frozenset(("decimal", "numeric"))
# 各列的测试值（按列序取）。
_VALUES = ("1234.5", "10", "2468.5", "1220")


@dataclass
class _State:
    """清理对账用：发货行、已登记删除的出库单、已登记弃审的出库单。"""

    dl_line: str = ""
    outs: set[int] = field(default_factory=set)
    unverify: set[int] = field(default_factory=set)


def _value(index: int, type_name: str, size: tuple[int, int], today: str) -> str:
    """size 是（文本列宽，小数位）。"""
    kind = kind_of(type_name)
    sample = _VALUES[index % len(_VALUES)]
    if kind == "number":
        whole = type_name.strip().lower() in _INTS or (type_name.strip().lower() in _FIXED and size[1] == 0)
        return sample.split(".")[0] if whole else sample
    if kind == "date":
        return today
    return sample[: size[0]] if size[0] > 0 else sample


def _cols(run: _Run) -> list[_Col]:
    """账套有的 chdefine5–8 和各自的值；类型不认识或文本列宽为 0 的跳过。"""
    cols: list[_Col] = []
    for row in run.cells(out_cols_sql()):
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


def _stored(run: _Run, out: int, cols: list[_Col], filled: bool) -> str:
    """库里的表头：各列为请求值（filled）或空；返回审核人。"""
    row = run.cell(out_head_sql(str(out), [(col.name, col.kind) for col in cols]))
    parts = row.split("|")
    if len(parts) != 1 + len(cols):
        raise _Fail(f"出库单 {out} 表头读不出：{row or '无'}")
    for col, got in zip(cols, parts[1:]):
        want = col.value if filled else ""
        if not _same(col.kind, want, got):
            raise _Fail(f"库里 {col.name} 应为 {want or '空'}，实际 {got or '空'}")
    return parts[0]


def _make_out(run: _Run, parts: list[str], state: _State) -> int:
    so = _sale_order(run, parts, _QTY)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), _QTY, "")
    state.dl_line = line
    out = _sale_out(run, dl, line, [(_QTY, "", "")])
    state.outs.add(out)
    return out


def _refuse(run: _Run, out: int, cols: list[_Col]) -> str:
    col = head_col(run.cell(out_absent_sql()))
    if not col:
        return "chdefine1–99 都有，未做缺列拒绝"
    status, payload = run.send(_UPDATE, {"type": "sale_out", "id": out, "head": {col: "1"}})
    if status != 400 or "扩展自定义项" not in str(payload.get("message")):
        raise _Fail(f"缺列 {col} 应 400「账套没有扩展自定义项」，实际 {_brief(status, payload)}")
    _stored(run, out, cols, False)
    return f"缺列 {col} 400"


def _dry(run: _Run, body: dict, cols: list[_Col]) -> None:
    payload = run.ok(_UPDATE, {**body, "dry_run": True}, "预演修改出库单表头扩展自定义项")
    if payload.get("dry_run") is not True:
        raise _Fail("预演响应应带 dry_run=true")
    _stored(run, body["id"], cols, False)
    for doc in payload.get("docs") or []:
        if isinstance(doc, dict) and doc.get("type") == "sale_out" and isinstance(doc.get("head"), dict):
            _check_map("预演 docs 的出库单表头", doc["head"], cols)
            return
    raise _Fail("预演 docs 里没有销售出库单表头")


def _write(run: _Run, keyed: dict, cols: list[_Col]) -> None:
    out = keyed["id"]
    for what in ("修改出库单表头扩展自定义项（带幂等键）", "同一幂等键重放"):
        payload = run.ok(_UPDATE, keyed, what)
        if payload.get("id") != out:
            raise _Fail(f"{what}应返回出库单 {out}，实际 {payload.get('id')}")
        _stored(run, out, cols, True)
    loaded = run.ok(_LOAD, {"type": "sale_out", "id": out}, "读取销售出库单")
    _check_map("vouchers/load 的表头", loaded.get("head") or {}, cols)


def _blank(run: _Run, out: int, cols: list[_Col]) -> None:
    """空串等于没给：只给空串、没有别的修改 → 400；与备注一起改 → 200；列值都不变。"""
    status, payload = run.send(_UPDATE, {"type": "sale_out", "id": out, "head": {cols[0].name: ""}})
    if status != 400:
        raise _Fail(f"只给空串的 {cols[0].name} 应 400「没有要修改的内容」，实际 {_brief(status, payload)}")
    run.ok(_UPDATE, {"type": "sale_out", "id": out, "head": {cols[0].name: "", "cmemo": "CO桥回归"}}, "空串与备注一起改")
    _stored(run, out, cols, True)


def _verify(run: _Run, out: int, cols: list[_Col], state: _State) -> str:
    body = {"type": "sale_out", "id": out, "action": "verify"}
    status, payload = run.send(_VERIFY, {**body, "dry_run": True})
    if status != 200 or payload.get("dry_run") is not True:
        raise _Fail(f"审核预演应 200 且 dry_run=true，实际 {_brief(status, payload)}")
    if _stored(run, out, cols, True):
        raise _Fail("审核预演后出库单不应已审核")
    payload = run.ok(_VERIFY, body, "审核销售出库单")
    run.unverify("sale_out", out)
    state.unverify.add(out)
    who = str(payload.get("verified_by") or "").strip()
    stored = _stored(run, out, cols, True)
    if not who or stored != who:
        raise _Fail(f"审核人应为响应的 {who or '空'}，库里 {stored or '空'}")
    status, payload = run.send(_UPDATE, {"type": "sale_out", "id": out, "head": {cols[0].name: cols[0].value}})
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail(f"已审核出库单再改应 409 state_mismatch，实际 {_brief(status, payload)}")
    # 弃审失败时（504、超时）清理前的对账要看到仍已审核、补登记弃审，所以先从已登记里拿掉。
    state.unverify.discard(out)
    run.settle(1)
    if _stored(run, out, cols, True):
        raise _Fail("弃审后出库单仍有审核人")
    return f"审核（{who}）、已审核再改 409、弃审，列值不变"


def _run_body(run: _Run, state: _State) -> tuple[str, str]:
    cols = _cols(run)
    if not cols:
        raise _NotApplicable("账套的 rdrecord32_extradefine 没有可写的 chdefine5–8")
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货")
    out = _make_out(run, parts, state)
    if _stored(run, out, cols, False):
        raise _Fail("新生成的出库单不应已审核")
    refused = _refuse(run, out, cols)
    body = {"type": "sale_out", "id": out, "head": {col.name: col.value for col in cols}}
    _dry(run, body, cols)
    _write(run, {**body, "idempotency_key": "e2e-sohd-" + os.urandom(8).hex()}, cols)
    _blank(run, out, cols)
    verified = _verify(run, out, cols, state)
    used = [f"{col.name}={col.value}" for col in cols]
    skipped = [name for name in WANTED if name not in {col.name for col in cols}]
    tail = f"；账套没有 {'、'.join(skipped)}，未测" if skipped else ""
    return "PASS", (
        f"出库单 {out} 改了 {'、'.join(used)}（预演 docs、库、load 读回，幂等重放同一张）{tail}；"
        f"{refused}；空串 400 / 与备注同改不清空；{verified}"
    )


def sale_out_hdefine_update(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    run = _Run(env, spec)
    state = _State()
    try:
        result = _run_body(run, state)
    except _NotApplicable as exc:
        result = ("N/A", str(exc)[:240])
    except (_Fail, KeyError, RuntimeError, ValueError) as exc:
        result = ("FAIL", str(exc)[:240])
    problems = [_reconcile(run, state), run.cleanup()]
    problems.extend(_gone(run, out) for out in sorted(state.outs))
    bad = "；".join(item for item in problems if item)
    if not bad:
        return result
    head = result[1] + "；" if result[0] == "FAIL" else ""
    return "FAIL", (head + "清理：" + bad)[:240]


def _reconcile(run: _Run, state: _State) -> str:
    """清理前按发货行找出库单（生单、审核响应 504 或超时时）：没登记删除的补登记删除，已审核而没登记弃审的补登记弃审
    （后进先出，都先于发货单、订单的弃审、删除）。"""
    if not state.dl_line:
        return ""
    try:
        rows = [row.split("|") for row in run.cells(outs_by_line_sql(state.dl_line))]
    except (RuntimeError, ValueError) as exc:
        return "按发货行对账失败：" + str(exc)[:120]
    found = []
    for row in rows:
        if len(row) != 2 or not row[0].isdigit():
            continue
        out = int(row[0])
        if out not in state.outs:
            state.outs.add(out)
            run.drop("sale_out", out)
            found.append(f"未登记的出库单 {out}")
        if row[1] and out not in state.unverify:
            state.unverify.add(out)
            run.unverify("sale_out", out)
            found.append(f"已审核未登记弃审的出库单 {out}")
    return ("对账找出" + "、".join(found)) if found else ""


def _gone(run: _Run, out: int) -> str:
    try:
        got = run.cell(out_gone_sql(str(out)))
    except (RuntimeError, ValueError) as exc:
        return "清理核对失败：" + str(exc)[:120]
    return "" if got == "0|0" else f"清理后出库单 {out} 仍有残留（表头行|扩展表行）{got}"


SALE_OUT_HDEFINE_OPS = {"sale_out_hdefine_update": sale_out_hdefine_update}
_ROUTES = (_CREATE, _VERIFY, _GEN, _UPDATE, _LOAD, _DELETE)


def sale_out_hdefine_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_out_hdefine_update", id_from="none")
    title = (
        "未审核销售出库单（参照发货单）修改表头扩展自定义项 chdefine5–8：缺列 400、预演不落库且 docs 带值，"
        "正式写入 rdrecord32_extradefine 并在库和 vouchers/load 读回，幂等重放同一张，空串等于没给；再审核（预演不审核、"
        "审核人为操作员、已审核再改 409）、弃审，列值不变，清理后无残留"
    )
    return [CaseSpec("sale-out-hdefine-update", title, (), (step,), True, tags=_SALE_TAGS, routes=_ROUTES)]
