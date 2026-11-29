"""固定资产变动单工作量类型（fa/changes/create：7 改为工作量法、8 工作总量调整）的用例。

全部在快照内，只动本用例挑的卡片；变动单没有撤销（U8 的 EAI 不提供删除），留给快照还原。账套没启用固定资产、当前期间已结账、
折旧方法里没有按工作量计提的方法、挑不到卡片时 N/A。

fa-change-work：挑一张本期之前录入、在计提折旧、当前方法不按工作量计提的卡片 → 7 改为工作量法（work_total 1000、
work_unit 小时、work_done 10）：先预演（版本数、变动单数不变），再做 → 回读多一张 7 的变动单、当前方法是工作量法、工作总量 1000、
单位小时 → 8 工作总量调整为 1001：预演、做 → 回读多一张 8 的变动单、工作总量 1001、单位和方法不变、累计工作量与 8 之前相同
（只改总量）；说明里记下 U8 是否保留了 work_done 10。SQL 在 fa_change_work_sql。
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass
from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.fa_change import _CHANGE, _apply, _dry, _state, _State, _voucher
from co.e2e.casespec.fa_change_work_sql import fa_change_work_pick_sql, fa_change_work_state_sql, fa_work_method_sql
from co.e2e.casespec.fa_eq import _fa_state
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run

_TOTAL = Decimal("1000")
_NEW_TOTAL = Decimal("1001")
_DONE = Decimal("10")
_UNIT = "小时"


@dataclass(frozen=True)
class _Work:
    method: str
    total: Decimal
    unit: str
    done: Decimal


def _work(run: _Run, card: str) -> _Work:
    parts = run.pick(fa_change_work_state_sql(card), 4)
    if parts is None:
        raise _Fail(f"回读卡片 {card} 的工作量信息失败")
    return _Work(parts[0], _dec(parts[1]), parts[2], _dec(parts[3]))


def _grown(before: _State, after: _State, made: dict, what: str) -> None:
    if after.versions <= before.versions or after.vouchers != before.vouchers + 1 or after.opt != made["version"]:
        raise _Fail(f"{what}后版本数、变动单数或当前版本不对：{before} → {after}，响应版本 {made['version']}")


def _change(run: _Run, picked: tuple[str, str], body: dict, what: str) -> None:
    """预演（资产编号定位）→ 做变动单（卡片编号定位）→ 回读版本、变动单。"""
    card, asset = picked
    fa = _fa_state(run)
    body = dict(body, reason=f"E2E回归{what}", date=fa.day)
    before = _state(run, card)
    _dry(run, {"asset_no": asset, **body}, before, card)
    made = _apply(run, {"card": card, **body}, what, (card, body["change_type"], fa.period))
    after = _state(run, card)
    _grown(before, after, made, what)
    _voucher(run, card, made, before, (body["change_type"], fa.period))


def _expect(got: _Work, want: _Work, what: str) -> None:
    if (got.method, got.total, got.unit) != (want.method, want.total, want.unit):
        raise _Fail(f"{what}后卡片的折旧方法、工作总量、单位应为 {want.method}、{want.total}、{want.unit}，"
                    f"实际 {got.method}、{got.total}、{got.unit or '空'}")


def _flow(run: _Run) -> tuple[str, str]:
    _fa_state(run)
    method = run.cell(fa_work_method_sql())
    if not method:
        raise _NotApplicable("账套的折旧方法里没有按工作量计提的方法（fa_Depreciations.bNeedWorkInfo=1）")
    picked = run.pick(fa_change_work_pick_sql(), 2)
    if picked is None:
        raise _NotApplicable("挑不到本期之前录入、在计提折旧且不按工作量计提的卡片")
    card = picked[0]
    to_work = {"change_type": 7, "value": method, "work_total": int(_TOTAL), "work_unit": _UNIT, "work_done": str(_DONE)}
    _change(run, (card, picked[1]), to_work, "改为工作量法")
    first = _work(run, card)
    _expect(first, _Work(method, _TOTAL, _UNIT, first.done), "改为工作量法")
    _change(run, (card, picked[1]), {"change_type": 8, "value": str(_NEW_TOTAL)}, "工作总量调整")
    second = _work(run, card)
    _expect(second, _Work(method, _NEW_TOTAL, _UNIT, first.done), "工作总量调整")
    if second.done != first.done:
        raise _Fail(f"工作总量调整不应改累计工作量：{first.done} → {second.done}")
    kept = "U8 保留了 work_done 10" if first.done == _DONE else f"U8 记的累计工作量是 {first.done}（不是 work_done 10）"
    return "PASS", f"卡片 {card}：改为工作量法 {method}（总量 {_TOTAL} {_UNIT}）、工作总量调整为 {_NEW_TOTAL}，累计工作量不变；{kept}"


def _op(body: Callable[[_Run], tuple[str, str]]):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_op


FA_CHANGE_WORK_OPS = {"fa_change_work": _op(_flow)}


def fa_change_work_cases() -> list[CaseSpec]:
    # 资源标签同 fa_change_types 的写用例。
    write = frozenset(("arc:fa_card", "fa:change"))
    step = Step("custom", sql_name="fa_change_work", id_from="none")
    title = "固定资产变动单：折旧方法改为工作量法、工作总量调整（无撤销，留给快照还原）"
    return [CaseSpec("fa-change-work", title, (), (step,), True, optional=True, tags=write, routes=(_CHANGE,))]
