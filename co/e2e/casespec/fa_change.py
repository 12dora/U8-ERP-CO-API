"""固定资产变动单新增（fa/changes/create，U8 官方 EAI clsFaVouchers.Transact）的用例。

全部在快照内，只动本用例挑的卡片（本期之前录入的在役卡片）或自建的卡片；原值增加用原值减少冲回，计提减值准备没有反向，留给快照还原；
变动单本身 U8 的 EAI 不能删除（710），留给快照还原。账套没启用固定资产、当前期间已结账（除 fa-change-period-closed 外）、
挑不到参照卡片时 N/A。登录日期取固定资产当前期间的可写日期（桥按固定资产当前期间取变动日期，请求的 date 只是登录日期）。

fa-change-cycle：预演（validate，版本数、变动单数不变）→ 原值增加 0.01（响应 card、change_type、period、change_no、version）
  → 回读：卡片多一个版本、多一张变动单（类型 1、期间、变动前版本是原版本）、原值 +0.01 → 同一期间再做原值减少 0.01（同一张卡片同一期间
  允许连续变动）→ 原值回到原来。
fa-change-impairment：计提减值准备 0.01（类型 11）：预演不改卡片 → 做变动单 → 回读多一个版本、多一张变动单（类型 11）。
  没有对应的撤销（转回 12 暂不支持，U8 的 EAI 又不能删），变动单留给快照还原；删除这张减值准备变动单只能在 U8 客户端。
fa-change-unsupported：类型 3、12、13 都 409 state_mismatch（没有开放），消息指向 U8 客户端，带 dry_run，不写账套。
类型 4、5、6、7、9、10 见 fa_change_types，改为工作量法（7）和工作总量调整（8）见 fa_change_work。
fa-change-new-card-refuse：自建一张本期新增的卡片 → 做变动单 409 state_mismatch（本期新增的资产请直接修改卡片）、
  版本数不变 → 撤销新增。当前期间已计提折旧时 N/A（同 fa-card-cycle）。
fa-change-refused：不合法的请求 400（不限错误码）、不存在的卡片 404，全部带 dry_run，不写账套。
fa-change-period-closed：固定资产当前期间已结账时变动单 409 period_closed；账套没有已结账的当前期间 N/A。
步骤 kind 为 "custom"，sql_name 是操作名（FA_CHANGE_OPS 并入 ops_run）；SQL 在 fa_change_sql。
"""

from __future__ import annotations

from dataclasses import dataclass
from decimal import Decimal

from co.e2e.casespec.dry_judge import Want, preview_problem
from co.e2e.casespec.env import Env
from co.e2e.casespec.fa_change_sql import (
    fa_change_ref_sql,
    fa_change_state_sql,
    fa_change_voucher_sql,
)
from co.e2e.casespec.fa_eq import _create_card, _digits, _fa_state
from co.e2e.casespec.fa_eq_sql import fa_depr_sql, fa_state_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run

_CHANGE = "/v1/fa/changes/create"
_STEP = Decimal("0.01")


@dataclass(frozen=True)
class _Card:
    card: str
    asset: str
    opt: int
    value: Decimal
    status: str


@dataclass(frozen=True)
class _State:
    versions: int
    vouchers: int
    opt: int
    value: Decimal
    status: str


def _ref(run: _Run) -> _Card:
    parts = run.pick(fa_change_ref_sql(), 5)
    if parts is None:
        raise _NotApplicable("挑不到本期之前录入的在役卡片")
    return _Card(parts[0], parts[1], _digits(parts[2]), _dec(parts[3]), parts[4])


def _state(run: _Run, card: str) -> _State:
    parts = run.pick(fa_change_state_sql(card), 5)
    if parts is None:
        raise _Fail(f"回读卡片 {card} 的版本失败")
    return _State(_digits(parts[0]), _digits(parts[1]), _digits(parts[2]), _dec(parts[3]), parts[4])


def _key(ref: _Card) -> dict:
    """预演用资产编号定位（挑的卡片资产编号唯一），真做用卡片编号，两种定位都走一遍。"""
    return {"asset_no": ref.asset}


def _dry(run: _Run, body: dict, before: _State, card: str) -> None:
    status, payload = run.send(_CHANGE, dict(body, dry_run=True))
    if status != 200:
        raise _Fail(f"预演变动单：{status} {payload.get('code')} {payload.get('message')}"[:240])
    problem = preview_problem(payload, Want("validate", "any", "fa_change", 0, True))
    if problem:
        raise _Fail("预演变动单：" + problem)
    after = _state(run, card)
    if (after.versions, after.vouchers, after.opt) != (before.versions, before.vouchers, before.opt):
        raise _Fail("预演之后卡片的版本数或变动单数变了")


def _apply(run: _Run, body: dict, what: str, want: tuple[str, int, int]) -> dict:
    """want 是（卡片编号, 变动类型, 期间）。"""
    card, kind, period = want
    made = run.ok(_CHANGE, body, what)
    if made.get("card") != card or made.get("change_type") != kind or made.get("period") != period:
        raise _Fail(f"{what}响应不对：card={made.get('card')!r} change_type={made.get('change_type')!r} period={made.get('period')!r}")
    if not made.get("change_no") or not isinstance(made.get("version"), int) or not isinstance(made.get("asset_no"), str):
        raise _Fail(f"{what}响应缺 change_no、version 或 asset_no：{sorted(made)}")
    return made


def _voucher(run: _Run, card: str, made: dict, before: _State, want: tuple[int, int]) -> None:
    """want 是（变动类型, 期间）。"""
    kind, period = want
    parts = run.pick(fa_change_voucher_sql(card, str(made["change_no"])), 4)
    if parts is None:
        raise _Fail(f"读不到变动单 {made['change_no']}")
    want = (kind, period, made["version"], before.opt)
    if tuple(_digits(part) for part in parts) != want:
        raise _Fail(f"变动单 {made['change_no']} 的类型、期间、版本不对：{parts}，应为 {want}")


def _cycle(run: _Run) -> tuple[str, str]:
    fa = _fa_state(run)
    ref = _ref(run)
    before = _state(run, ref.card)
    base = {"change_type": 1, "value": str(_STEP), "reason": "E2E回归原值增加", "date": fa.day}
    _dry(run, {**_key(ref), **base}, before, ref.card)
    made = _apply(run, {"card": ref.card, **base}, "原值增加", (ref.card, 1, fa.period))
    after = _state(run, ref.card)
    if after.versions != before.versions + 1 or after.vouchers != before.vouchers + 1 or after.opt != made["version"]:
        raise _Fail(f"原值增加后版本数、变动单数或当前版本不对：{before} → {after}，响应版本 {made['version']}")
    if after.value != before.value + _STEP:
        raise _Fail(f"原值应为 {before.value + _STEP}，实际 {after.value}")
    _voucher(run, ref.card, made, before, (1, fa.period))
    back = {"card": ref.card, "change_type": 2, "value": str(_STEP), "reason": "E2E回归原值减少", "date": fa.day}
    _apply(run, back, "原值减少", (ref.card, 2, fa.period))
    last = _state(run, ref.card)
    if last.value != before.value or last.versions != before.versions + 2 or last.vouchers != before.vouchers + 2:
        raise _Fail(f"原值减少后应回到 {before.value}、多两个版本和两张变动单：{last}")
    return "PASS", f"卡片 {ref.card}：预演、原值增加 0.01（变动单 {made['change_no']}，版本 {made['version']}）、读回、再减少 0.01 回到原值"


def _impair(run: _Run) -> tuple[str, str]:
    """计提减值准备（类型 11）：没有对应的撤销（转回 12 暂不支持），变动单留给快照还原，只在测试账套的快照里跑。"""
    fa = _fa_state(run)
    ref = _ref(run)
    before = _state(run, ref.card)
    body = {"change_type": 11, "value": str(_STEP), "reason": "E2E回归计提减值准备", "date": fa.day}
    _dry(run, {**_key(ref), **body}, before, ref.card)
    made = _apply(run, {"card": ref.card, **body}, "计提减值准备", (ref.card, 11, fa.period))
    after = _state(run, ref.card)
    if after.versions != before.versions + 1 or after.vouchers != before.vouchers + 1 or after.opt != made["version"]:
        raise _Fail(f"计提减值准备后版本数、变动单数或当前版本不对：{before} → {after}，响应版本 {made['version']}")
    _voucher(run, ref.card, made, before, (11, fa.period))
    return "PASS", f"卡片 {ref.card}：预演、计提减值准备 0.01（变动单 {made['change_no']}，版本 {made['version']}）、读回；留给快照还原"


_UNSUPPORTED = (3, 12, 13)


def _unsupported(run: _Run) -> tuple[str, str]:
    """没有开放的类型 409 state_mismatch（先于登录，卡片编号不必存在），带 dry_run 不写账套。"""
    bad = []
    for kind in _UNSUPPORTED:
        body = {"card": "E2E-NOPE", "change_type": kind, "reason": "r", "dry_run": True}
        status, payload = run.send(_CHANGE, body)
        if status != 409 or payload.get("code") != "state_mismatch" or "客户端" not in str(payload.get("message")):
            bad.append(f"类型 {kind}：{status} {payload.get('code')}")
    if bad:
        raise _Fail("应 409 state_mismatch「请在 U8 客户端操作」：" + "；".join(bad))
    return "PASS", f"{len(_UNSUPPORTED)} 个暂不支持的变动类型都 409 state_mismatch"


def _new_card(run: _Run) -> tuple[str, str]:
    fa = _fa_state(run)
    if run.cell(fa_depr_sql(_digits(fa.day[:4]), fa.period)) not in ("", "0"):
        raise _NotApplicable(f"固定资产当前期间已计提折旧，不能演示撤销新增（{fa.day[:4]} 年第 {fa.period} 期）")
    code, _asset = _create_card(run, fa, "95")
    before = _state(run, code)
    body = {"card": code, "change_type": 1, "value": str(_STEP), "reason": "E2E回归本期新增", "date": fa.day}
    status, payload = run.send(_CHANGE, body)
    if status == 200:
        raise _Fail("本期新增的卡片做变动单应 409，实际 200")
    if status != 409 or payload.get("code") != "state_mismatch" or "本期新增" not in str(payload.get("message")):
        raise _Fail(f"本期新增的卡片做变动单应 409 state_mismatch「本期新增…」，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    if _state(run, code) != before:
        raise _Fail("被拒之后卡片的版本或变动单变了")
    run.settle(1)  # 撤销本期新增
    return "PASS", f"本期新增的卡片 {code} 做变动单 409 state_mismatch，版本不变，随后撤销新增"


_BAD = (
    ("card 与 asset_no 都给", {"card": "00001", "asset_no": "A1", "change_type": 1, "value": "1", "reason": "r"}),
    ("变动类型 14", {"card": "00001", "change_type": 14, "value": "1", "reason": "r"}),
    ("金额 0", {"card": "00001", "change_type": 1, "value": "0", "reason": "r"}),
    ("缺变动原因", {"card": "00001", "change_type": 1, "value": "1"}),
    ("非部门转移给 depts", {"card": "00001", "change_type": 1, "value": "1", "reason": "r", "depts": [{"dept": "D901", "scale": 1}]}),
    ("使用状况编码含非法字符", {"card": "00001", "change_type": 4, "value": "1<2", "reason": "r"}),
    ("使用年限 0", {"card": "00001", "change_type": 6, "value": "0", "reason": "r"}),
    ("净残值负数", {"card": "00001", "change_type": 9, "value": "-1", "reason": "r"}),
)


def _refused(run: _Run) -> tuple[str, str]:
    bad = []
    for what, body in _BAD:
        status, payload = run.send(_CHANGE, dict(body, dry_run=True))
        if status != 400:
            bad.append(f"{what} {status} {payload.get('code')}")
    if bad:
        raise _Fail("应 400：" + "；".join(bad))
    parts = run.pick(fa_state_sql(), 4)
    if parts is None or parts[2] != "0":
        return "PASS", f"{len(_BAD)} 个不合法的请求都 400（固定资产当前期间已结账或未启用，不查 404）"
    status, payload = run.send(_CHANGE, {"card": "E2E-NOPE", "change_type": 1, "value": "1", "reason": "r", "dry_run": True})
    if status != 404:
        raise _Fail(f"不存在的卡片应 404，实际 {status} {payload.get('code')}")
    return "PASS", f"{len(_BAD)} 个不合法的请求都 400，不存在的卡片 404"


def _closed(run: _Run) -> tuple[str, str]:
    parts = run.pick(fa_state_sql(), 4)
    if parts is None or not parts[0]:
        raise _NotApplicable("账套没有启用固定资产")
    if parts[2] != "1":
        raise _NotApplicable("固定资产当前期间没有结账")
    status, payload = run.send(_CHANGE, {"card": "E2E-NOPE", "change_type": 1, "value": "1", "reason": "r", "dry_run": True})
    if status != 409 or payload.get("code") != "period_closed":
        raise _Fail(f"固定资产当前期间已结账，变动单应 409 period_closed，实际 {status} {payload.get('code')}")
    return "PASS", f"固定资产第 {parts[0]} 期已结账：变动单 409 period_closed"


def _op(body):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_op


FA_CHANGE_OPS = {
    "fa_change_cycle": _op(_cycle),
    "fa_change_impair": _op(_impair),
    "fa_change_unsupported": _op(_unsupported),
    "fa_change_new_card": _op(_new_card),
    "fa_change_refused": _op(_refused),
    "fa_change_closed": _op(_closed),
}


def fa_change_cases() -> list[CaseSpec]:
    # 变动单写都带 arc:fa_card（与卡片新增、撤销互斥：它们断言卡片表最大 sCardID 不变）和 fa:change（报表 report-fa-changes 避开）。
    write = ("arc:fa_card", "fa:change")

    def case(name: str, title: str, op: str, tags: tuple[str, ...]) -> CaseSpec:
        step = Step("custom", sql_name=op, id_from="none")
        return CaseSpec(name, title, (), (step,), True, optional=True, tags=frozenset(tags), routes=(_CHANGE,))

    return [
        case("fa-change-cycle", "固定资产变动单：预演、原值增加、读回、原值减少回到原值", "fa_change_cycle", write),
        case("fa-change-impairment", "固定资产变动单：计提减值准备（无撤销，留给快照还原）", "fa_change_impair", write),
        case("fa-change-unsupported", "固定资产变动单：暂不支持的变动类型 409，不写账套", "fa_change_unsupported", ("probe",)),
        case("fa-change-new-card-refuse", "固定资产变动单：本期新增的卡片 409，随后撤销新增", "fa_change_new_card", write),
        case("fa-change-refused", "固定资产变动单：不合法的请求 400、不存在的卡片 404", "fa_change_refused", ("probe",)),
        case("fa-change-period-closed", "固定资产变动单：当前期间已结账 409 period_closed（没有已结账期间 N/A）", "fa_change_closed", ("probe",)),
    ]
