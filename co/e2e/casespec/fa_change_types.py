"""固定资产变动单改卡片属性和累计折旧、净残值的类型（fa/changes/create，4、5、6、7、9、10）的用例。

全部在快照内，只动本用例挑的卡片；变动单没有撤销（U8 的 EAI 不提供删除），留给快照还原。账套没启用固定资产、当前期间已结账、
所有类型都挑不到卡片时 N/A；只有部分类型挑不到时其余照跑，说明里列出没跑的类型。

fa-change-types：使用状况（4）、使用年限（6）、折旧方法（7）、类别（10）。
fa-change-types-amount：累计折旧（5）、净残值（9）。
每个类型：读固定资产当前期间（每张变动单成功后可写日期会前移）→ 挑卡片和变动后的值（fa_change_types_sql，同一用例里各类型
用不同的卡片）→ 编码类先发不存在的编码 400（dry_run）→ 预演（版本数、变动单数不变）→ 做变动单 → 回读多一张变动单（类型、期间、
变动前版本）、当前版本是响应的版本、卡片对应的列变成请求的值 → 同样的值再给一次应被拒：4、6、7、10 预演即 409 state_mismatch
「变动后内容与变动前相同」；9 由 U8 比较，真发一次应 409 u8_rejected（U8 原文含「相同」）、版本数和变动单数不变；
5 的同样值 U8 照样生成变动单（实测），不再发。
类型 5 的累计折旧不在 fa_Cards 上（dblDecDeprT 不变），按变动单记的变动后内容核对。
类别调整（10）U8 一次生成两个卡片版本，版本数只要求增加。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.fa_change import _CHANGE, _apply, _dry, _state, _State, _voucher
from co.e2e.casespec.fa_change_types_sql import fa_change_column_sql, fa_change_content_sql, fa_change_pick_sql
from co.e2e.casespec.fa_eq import _fa_state
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run

_NAMES = {4: "使用状况调整", 5: "累计折旧调整", 6: "使用年限调整", 7: "折旧方法调整", 9: "净残值调整", 10: "类别调整"}
_CODE_TYPES = (4, 7, 10)
_NOPE = "E2E-NOPE"
_ATTRS = (4, 6, 7, 10)
_AMOUNTS = (5, 9)


def _missing_code(run: _Run, body: dict, what: str) -> None:
    status, payload = run.send(_CHANGE, dict(body, value=_NOPE, dry_run=True))
    if status != 400:
        raise _Fail(f"{what}给不存在的编码应 400，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])


def _unchanged(run: _Run, kind: int, body: dict, after: _State) -> None:
    """同样的值再给一次应被拒。4、6、7、10 桥按卡片现值拒绝（预演即返回）；9 由 U8 比较，预演停在 U8 之前，要真发一次；
    5 的同样值 U8 不拒绝（照样生成变动单），不发。"""
    what = _NAMES[kind]
    if kind == 5:
        return
    by_u8 = kind in _AMOUNTS
    code = "u8_rejected" if by_u8 else "state_mismatch"
    status, payload = run.send(_CHANGE, body if by_u8 else dict(body, dry_run=True))
    if status != 409 or payload.get("code") != code or "相同" not in str(payload.get("message")):
        got = f"{status} {payload.get('code')} {payload.get('message')}"
        raise _Fail(f"{what}再给同样的值应 409 {code}（消息含「相同」），实际 {got}"[:240])
    if by_u8 and _state(run, body["card"]) != after:
        raise _Fail(f"{what}被 U8 拒绝之后卡片的版本或变动单变了")


def _grown(before: _State, after: _State, made: dict, what: str) -> None:
    if after.versions <= before.versions or after.vouchers != before.vouchers + 1 or after.opt != made["version"]:
        raise _Fail(f"{what}后版本数、变动单数或当前版本不对：{before} → {after}，响应版本 {made['version']}")


def _changed(run: _Run, kind: int, card: str, made: dict, value: str) -> None:
    """核对变动结果：5 看变动单记的内容，其余看卡片当前版本的列。"""
    what = _NAMES[kind]
    if kind == 5:
        parts = run.pick(fa_change_content_sql(card, str(made["change_no"])), 2)
        if parts is None or _dec(parts[1]) != Decimal(value) or _dec(parts[0]) == Decimal(value):
            raise _Fail(f"{what}变动单记的前后内容不对：{parts}，变动后应为 {value}")
        return
    got = run.cell(fa_change_column_sql(card, kind))
    same = got == value if kind in _CODE_TYPES else _dec(got) == Decimal(value)
    if not same:
        raise _Fail(f"{what}后卡片 {card} 应为 {value}，实际 {got or '空'}")


def _one(run: _Run, kind: int, picked: list[str]) -> str:
    card, asset, value = picked
    what = _NAMES[kind]
    fa = _fa_state(run)
    before = _state(run, card)
    body = {"change_type": kind, "value": value, "reason": f"E2E回归{what}", "date": fa.day}
    if kind in _CODE_TYPES:
        _missing_code(run, {"card": card, **body}, what)
    _dry(run, {"asset_no": asset, **body}, before, card)
    made = _apply(run, {"card": card, **body}, what, (card, kind, fa.period))
    after = _state(run, card)
    _grown(before, after, made, what)
    _voucher(run, card, made, before, (kind, fa.period))
    _changed(run, kind, card, made, value)
    _unchanged(run, kind, {"card": card, **body}, after)
    return f"{kind} 卡片 {card} → {value}（变动单 {made['change_no']}）"


def _types(kinds: tuple[int, ...]) -> Callable[[_Run], tuple[str, str]]:
    def body(run: _Run) -> tuple[str, str]:
        _fa_state(run)
        done, skipped, used = [], [], []
        for kind in kinds:
            picked = run.pick(fa_change_pick_sql(kind, tuple(used)), 3)
            if picked is None:
                skipped.append(str(kind))
                continue
            used.append(picked[0])
            done.append(_one(run, kind, picked))
        if not done:
            raise _NotApplicable("挑不到可做这些变动的卡片：类型 " + "、".join(skipped))
        note = "；挑不到卡片没跑：类型 " + "、".join(skipped) if skipped else ""
        return "PASS", "；".join(done) + note

    return body


def _op(body: Callable[[_Run], tuple[str, str]]):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_op


FA_CHANGE_TYPE_OPS = {
    "fa_change_types": _op(_types(_ATTRS)),
    "fa_change_types_amount": _op(_types(_AMOUNTS)),
}


def fa_change_types_cases() -> list[CaseSpec]:
    # 资源标签同 fa_change 的写用例。
    write = frozenset(("arc:fa_card", "fa:change"))

    def case(name: str, title: str, op: str) -> CaseSpec:
        step = Step("custom", sql_name=op, id_from="none")
        return CaseSpec(name, title, (), (step,), True, optional=True, tags=write, routes=(_CHANGE,))

    return [
        case("fa-change-types", "固定资产变动单：使用状况、使用年限、折旧方法、类别调整（无撤销，留给快照还原）", "fa_change_types"),
        case("fa-change-types-amount", "固定资产变动单：累计折旧、净残值调整（无撤销，留给快照还原）", "fa_change_types_amount"),
    ]
