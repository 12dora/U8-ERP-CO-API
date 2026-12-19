"""销售订单表头自定义项写入连带下游（voucher-so-defines 用例里 cascade=true 的一轮，由 so_defines 在普通几轮之后调用）。

数据驱动挑两张已审核、未锁定的订单（挑不到的记在说明里跳过）：
- pure：有发货单和发票、下游（发货单 / 退货单、销售出库单、销售发票）只来自这张订单；
- mixed：至少一张下游单据有外来明细（别的订单或没有来源订单）。
每张先快照订单表头、订单行和三类下游表头的整行，再走 vouchers/so_defines（fields 为 cdefine1 + cdefine2，
empty_values ["无"]，cascade=true）：

- 预演（pure）：200，current 是当前值，cascade 列出全部下游且都是 updated，before 的键是请求的两列、与快照一致；库不变、ufts 不变；
- expect 不符（pure）：409 state_mismatch，detail.current 的键恰好是 cdefine1、cdefine2、值是当前值，库不变；
- 真写：订单两列设成新值，只有订单两列、修改人类列，以及结论为 updated 的下游表头两列变了；
  下游的修改人、审核人等一格不动；有外来明细的下游单据 skipped / mixed_sources 且库里不变；
- 再写同样的值（pure）：changed=false，下游都是 unchanged，库不变（含行版本）。

还原用 SQL 把订单两列和修改人类列、下游表头两列按起始快照写回，整份快照（行版本列除外）与起始一致才算还原。
"""

from __future__ import annotations

import os
from collections.abc import Callable
from dataclasses import dataclass, field

from co.e2e.casespec.assertutil import first_cell, sql_cells
from co.e2e.casespec.head_fix_bodies import Snap, parse_snap
from co.e2e.casespec.so_defines_bodies import (
    PAIR,
    expect_status,
    hits_of,
    mismatch_problem,
    reply_write,
    send_sod,
    sod_body,
    untouched_problem,
    values_of,
)
from co.e2e.casespec.so_defines_cascade_bodies import (
    Down,
    cascade_problem,
    cascade_write_problem,
    changed_problem,
    down_mismatch_problem,
    downs_of,
    incomplete_problem,
    snapshot_problem,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.so_defines_sql import restore_sql, writable
from co.e2e.casespec.so_defines_cascade_sql import (
    DOWN_TYPES,
    cascade_pick_sql,
    cascade_snapshot_sql,
    down_restore_sql,
    mixed_sql,
    related_so_sql,
)
from co.e2e.casespec.sqlexec import run_guarded

_OK = (200, "")
_ID_MAX = 19
_INT32_MAX = 2147483647
_UFTS_MAX = 20
_KINDS = (
    ("pure", "下游只来自本订单、有发货单和发票的订单"),
    ("mixed", "下游单据有外来明细的订单"),
)
_UPDATED = ("updated", None)
_UNCHANGED = ("unchanged", None)
_MIXED = ("skipped", "mixed_sources")
_ALL = "all_or_nothing"


@dataclass
class CascState:
    env: Env
    spec: CaseSpec
    notes: list[str]
    start: dict[str, Snap] = field(default_factory=dict)
    done: list[str] = field(default_factory=list)
    stamps: set[str] = field(default_factory=set)


@dataclass
class CascTrip:
    state: CascState
    so_id: str
    kind: str
    cur: Snap
    new: dict[str, str]
    aon_new: dict[str, str]
    mixed: set[Down]
    snapshot: str = ""
    related: tuple[str, str] | None = None

    @property
    def now(self) -> dict[str, str | None]:
        return values_of(self.cur, self.so_id, PAIR)

    def want(self, plain: tuple[str, str | None]) -> dict[Down, tuple[str, str | None]]:
        """每张下游单据的期望结论：有外来明细的是 skipped / mixed_sources，其余是 plain。"""
        return {down: _MIXED if down in self.mixed else plain for down in downs_of(self.cur)}


def _snap(state: CascState, so_id: str) -> Snap:
    return parse_snap(sql_cells(run_guarded(state.env, cascade_snapshot_sql(so_id), state.spec.name)))


def _number(tag: str) -> str:
    return tag + os.urandom(3).hex().upper()


def _aon_body(trip: CascTrip, fields: dict, expect: dict, dry: bool = False, snapshot: str = "") -> dict:
    body = sod_body(trip.so_id, fields, expect, cascade=True, dry=dry)
    body["cascade_mode"] = _ALL
    if snapshot:
        body["cascade_snapshot"] = snapshot
    return body


def _post(trip: CascTrip, body: dict, want: tuple[int, str], label: str) -> tuple[str, dict]:
    status, payload = send_sod(trip.state.env, body)
    return expect_status(status, payload, want, label), payload


def _same(trip: CascTrip, label: str) -> str:
    bad = untouched_problem(trip.cur, _snap(trip.state, trip.so_id), label)
    return f"{label}：{bad}"[:200] if bad else ""


def _pick(state: CascState, kind: str, used: tuple[str, ...]) -> str:
    cell = first_cell(run_guarded(state.env, cascade_pick_sql(kind, used), state.spec.name)).strip()
    return cell if cell.isdigit() and 0 < len(cell) <= _ID_MAX and cell[0] != "0" else ""


def _mixed_of(state: CascState, so_id: str) -> set[Down]:
    found: set[Down] = set()
    for cell in sql_cells(run_guarded(state.env, mixed_sql(so_id), state.spec.name)):
        tag, _sep, key = cell.partition("\t")
        if tag in DOWN_TYPES and key.strip().isdigit():
            found.add((tag, key.strip()))
    return found


def _related_of(state: CascState, so_id: str) -> tuple[str, str] | None:
    cell = first_cell(run_guarded(state.env, related_so_sql(so_id), state.spec.name)).strip()
    rel_id, sep, ufts = cell.partition("\t")
    rel_id, ufts = rel_id.strip(), ufts.strip()
    id_ok = bool(sep) and rel_id.isdigit() and 0 < len(rel_id) <= 10 and rel_id[0] != "0" and int(rel_id) <= _INT32_MAX
    ufts_ok = ufts.isdigit() and 1 <= len(ufts) <= _UFTS_MAX
    return (rel_id, ufts) if id_ok and rel_id != so_id and ufts_ok else None


def _related_map(trip: CascTrip, stale: bool = False) -> dict[str, str]:
    if trip.related is None:
        return {}
    rel_id, rel_ufts = trip.related
    return {rel_id: ("1" if rel_ufts != "1" else "2") if stale else rel_ufts}


# ---- 步骤 ----


def _dry(trip: CascTrip) -> str:
    body = sod_body(trip.so_id, trip.new, trip.now, cascade=True, dry=True)
    bad, payload = _post(trip, body, _OK, "连带下游预演")
    if bad:
        return bad
    if payload.get("dry_run") is not True:
        return "连带下游预演应 dry_run=true"
    if "cascade_snapshot" in payload:
        return "连带下游预演（best_effort）不应带 cascade_snapshot"
    wrong = reply_write(payload, True, trip.now) or cascade_problem(payload, trip.cur, trip.want(_UPDATED), PAIR)
    return f"连带下游预演：{wrong}"[:200] if wrong else _same(trip, "连带下游预演")


def _mismatch(trip: CascTrip) -> str:
    wrong = {**trip.now, "cdefine1": _number("NOPE")}
    body = sod_body(trip.so_id, trip.new, wrong, cascade=True)
    bad, payload = _post(trip, body, (409, "state_mismatch"), "连带下游 expect 不符")
    return bad or mismatch_problem(payload, trip.now) or _same(trip, "连带下游 expect 不符")


def _write(trip: CascTrip) -> str:
    bad, payload = _post(trip, sod_body(trip.so_id, trip.new, trip.now, cascade=True), _OK, "连带下游写入")
    if bad:
        return bad
    want = trip.want(_UPDATED)
    wrong = reply_write(payload, True, trip.new) or cascade_problem(payload, trip.cur, want, PAIR)
    if wrong:
        return f"连带下游写入：{wrong}"[:200]
    after = _snap(trip.state, trip.so_id)
    updated = {down for down, result in want.items() if result == _UPDATED}
    problem, stamps = cascade_write_problem(trip.cur, after, trip.so_id, trip.new, updated)
    trip.state.stamps.update(stamps)
    trip.cur = after
    return f"连带下游写入：{problem}"[:200] if problem else ""


def _again(trip: CascTrip) -> str:
    body = sod_body(trip.so_id, trip.new, dict(trip.new), cascade=True)
    bad, payload = _post(trip, body, _OK, "连带下游已是目标")
    if bad:
        return bad
    wrong = reply_write(payload, False, trip.new) or cascade_problem(payload, trip.cur, trip.want(_UNCHANGED), PAIR)
    return f"连带下游已是目标：{wrong}"[:200] if wrong else _same(trip, "连带下游已是目标")


def _aon_dry(trip: CascTrip) -> str:
    body = _aon_body(trip, trip.aon_new, trip.now, dry=True)
    if trip.related is not None:
        body["related_versions"] = _related_map(trip)
    bad, payload = _post(trip, body, _OK, "全量连带预演")
    if bad:
        return bad
    if payload.get("dry_run") is not True:
        return "全量连带预演应 dry_run=true"
    wrong = (
        reply_write(payload, True, trip.now)
        or cascade_problem(payload, trip.cur, trip.want(_UPDATED), PAIR)
        or snapshot_problem(payload)
    )
    if wrong:
        return f"全量连带预演：{wrong}"[:200]
    trip.snapshot = payload["cascade_snapshot"]
    return _same(trip, "全量连带预演")


def _aon_related_stale(trip: CascTrip) -> str:
    """用过期的 related_versions 提交（预演与真写）：应 409 cascade_changed 且库不变。"""
    if trip.related is None:
        return ""
    stale = _related_map(trip, stale=True)
    for dry, label in ((True, "全量连带预演关联订单版本过期"), (False, "全量连带关联订单版本过期")):
        body = _aon_body(trip, trip.aon_new, trip.now, dry=dry)
        body["related_versions"] = dict(stale)
        bad, _payload = _post(trip, body, (409, "cascade_changed"), label)
        problem = bad or _same(trip, label)
        if problem:
            return problem
    return ""


def _aon_write(trip: CascTrip) -> str:
    body = _aon_body(trip, trip.aon_new, trip.now, snapshot=trip.snapshot)
    if trip.related is not None:
        body["related_versions"] = _related_map(trip)
    bad, payload = _post(trip, body, _OK, "全量连带写入")
    if bad:
        return bad
    if "cascade_snapshot" in payload:
        return "全量连带写入不应带 cascade_snapshot"
    want = trip.want(_UPDATED)
    wrong = reply_write(payload, True, trip.aon_new) or cascade_problem(payload, trip.cur, want, PAIR)
    if wrong:
        return f"全量连带写入：{wrong}"[:200]
    after = _snap(trip.state, trip.so_id)
    updated = {down for down, result in want.items() if result == _UPDATED}
    problem, stamps = cascade_write_problem(trip.cur, after, trip.so_id, trip.aon_new, updated)
    trip.state.stamps.update(stamps)
    trip.cur = after
    return f"全量连带写入：{problem}"[:200] if problem else ""


def _aon_stale(trip: CascTrip) -> str:
    """用写入前的旧 cascade_snapshot 再次提交：ufts 已变，应 409 cascade_changed 且库不变。"""
    body = _aon_body(trip, trip.aon_new, dict(trip.aon_new), snapshot=trip.snapshot)
    bad, payload = _post(trip, body, (409, "cascade_changed"), "全量连带过期快照")
    return bad or changed_problem(payload, trip.snapshot) or _same(trip, "全量连带过期快照")


def _aon_again(trip: CascTrip) -> str:
    body = _aon_body(trip, trip.aon_new, dict(trip.aon_new))
    bad, payload = _post(trip, body, _OK, "全量连带已是目标")
    if bad:
        return bad
    wrong = reply_write(payload, False, trip.aon_new) or cascade_problem(payload, trip.cur, trip.want(_UNCHANGED), PAIR)
    return f"全量连带已是目标：{wrong}"[:200] if wrong else _same(trip, "全量连带已是目标")


def _aon_mismatch(trip: CascTrip) -> str:
    """把一张下游单据的 cdefine1 改成独立值，验证 all_or_nothing（预演与真写）均 409 cascade_mismatch 且库不变。"""
    down = downs_of(trip.cur)[0]
    drift = _number("DRF")
    next_new = {"cdefine1": _number("E2N"), "cdefine2": _number("E2M")}
    run_guarded(trip.state.env, down_restore_sql(down[0], down[1], {"cdefine1": drift}), trip.state.spec.name)
    before = _snap(trip.state, trip.so_id)
    want_pair = (drift, trip.now["cdefine1"] or "")
    for dry, label in ((True, "全量连带预演下游不符"), (False, "全量连带下游不符")):
        body = _aon_body(trip, next_new, trip.now, dry=dry)
        bad, payload = _post(trip, body, (409, "cascade_mismatch"), label)
        problem = bad or down_mismatch_problem(payload, down, "cdefine1", want_pair)
        if problem:
            return problem
        touched = untouched_problem(before, _snap(trip.state, trip.so_id), label)
        if touched:
            return f"{label}：{touched}"[:200]
    return ""


def _aon_incomplete(trip: CascTrip) -> str:
    """有外来明细的订单用 all_or_nothing（预演与真写）：409 cascade_incomplete 且库不变。"""
    for dry, label in ((True, "全量连带预演混合来源"), (False, "全量连带混合来源")):
        body = _aon_body(trip, trip.new, trip.now, dry=dry)
        bad, payload = _post(trip, body, (409, "cascade_incomplete"), label)
        problem = bad or incomplete_problem(payload, trip.mixed, "mixed_sources") or _same(trip, label)
        if problem:
            return problem
    return ""


def _plan(kind: str) -> list[Callable[[CascTrip], str]]:
    if kind == "pure":
        return [_dry, _mismatch, _write, _again, _aon_dry, _aon_related_stale, _aon_write, _aon_stale, _aon_again, _aon_mismatch]
    return [_aon_incomplete, _write]


def _trip(state: CascState, so_id: str, kind: str) -> str:
    start = _snap(state, so_id)
    state.start[so_id] = start
    new = {"cdefine1": _number("E2P"), "cdefine2": _number("E2I")}
    aon_new = {"cdefine1": _number("E2A"), "cdefine2": _number("E2B")}
    related = _related_of(state, so_id) if kind == "pure" else None
    if kind == "pure" and related is None:
        state.notes.append("没有另一张销售订单可校验 related_versions")
    trip = CascTrip(state, so_id, kind, start, new, aon_new, _mixed_of(state, so_id), related=related)
    if kind == "mixed" and not trip.mixed:
        return "挑到的订单查不到有外来明细的下游单据"
    state.done.append("cascade-" + kind)
    for run in _plan(kind):
        bad = run(trip)
        if bad:
            return bad
    return ""


def cascade_cycle(state: CascState, used: tuple[str, ...]) -> str:
    """挑单并逐张走一轮；used 是普通几轮用过的订单 id（避开）。挑不到的记进 notes。"""
    for kind, label in _KINDS:
        found = _pick(state, kind, used + tuple(state.start))
        if not found:
            state.notes.append(f"没有{label}（连带下游）")
            continue
        bad = _trip(state, found, kind)
        if bad:
            return f"cascade-{kind}：{bad}"[:200]
    return ""


# ---- 还原 ----


def _repair(state: CascState, so_id: str, before: Snap, now: Snap) -> None:
    by_row: dict[tuple[str, str], dict[str, str]] = {}
    for tag, key, col in hits_of(before, now):
        if col in before.get(tag, {}).get(key, {}):
            by_row.setdefault((tag, key), {})[col] = before[tag][key][col]
    for (tag, key), cols in sorted(by_row.items()):
        if tag == "SO" and key == so_id:
            keep = {col: value for col, value in cols.items() if writable(col)}
            sql = restore_sql(so_id, keep) if keep else ""
        elif tag in DOWN_TYPES and set(PAIR) & set(cols):
            sql = down_restore_sql(tag, key, cols)
        else:
            sql = ""
        if sql:
            run_guarded(state.env, sql, state.spec.name)


def cascade_restore(state: CascState | None) -> str:
    """每张动过的订单：快照与起始一致（行版本列除外）才算还原；不一致先写回，再报仍有差异。"""
    if state is None:
        return ""
    left: list[str] = []
    for so_id, before in state.start.items():
        now = _snap(state, so_id)
        if not hits_of(before, now):
            continue
        _repair(state, so_id, before, now)
        hits = hits_of(before, _snap(state, so_id))
        if hits:
            left.append(f"订单 {so_id} {sorted(hits)[:3]}")
    return "连带下游还原后快照仍有差异 " + "；".join(left) if left else ""
