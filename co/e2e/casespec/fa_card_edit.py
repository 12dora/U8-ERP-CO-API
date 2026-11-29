"""固定资产卡片修改（archives/update fa_card，桥的受控 SQL；U8 的 EAI 不提供卡片修改）的用例。

全部在快照内，只动本用例自建的卡片（同 fa-card-cycle：登录日期取固定资产当前期间的可写日期，新卡片照抄最新一张在役单部门卡片，
用例结束按卡片编号撤销本期新增）。账套没启用固定资产、当前期间已结账或已计提折旧、挑不到参照卡片时 N/A。

fa-card-edit：预演修改 name、spec、location（rollback，之后读回仍是原值）→ 带 expect 修改（响应 fields、previous，previous 是原值）
  → archives/get 读回新值 → 同一个 expect 再改一次 409 state_mismatch（expect 已过期，detail.current 是新名称）→ 把 previous 原样当 fields
  改回（空值是空串，spec、location 清空）→ 读回与最初一致；卡片表最大 sCardID 和这个资产编号的版本数全程不变（不新增版本）。
  拒绝：original_value 400（变动单说明）、不存在的卡片 404、name 为空 400（全部带 dry_run）。
步骤 kind 为 "custom"，sql_name 是操作名（FA_CARD_EDIT_OPS 并入 ops_run）。
"""

from __future__ import annotations

from co.e2e.casespec.dry_judge import Want, preview_problem
from co.e2e.casespec.env import Env
from co.e2e.casespec.fa_eq import CARD, _create_card, _digits, _fa_state, _key, _mark
from co.e2e.casespec.fa_eq_sql import fa_depr_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run

_UPDATE = "/v1/archives/update"
_GET = "/v1/archives/get"
_DELETE = "/v1/archives/delete"
_CREATE = "/v1/archives/create"
_OLD = "E2E回归卡片"
_NEW = "E2E回归卡片改名"
_SPEC = "E2E规格甲"
_SITE = "E2E地点乙"
_NO_CARD = "00000"


def _fields_of(run: _Run, key: dict) -> dict:
    got = run.ok(_GET, key, "读取卡片")
    fields = got.get("fields")
    if not isinstance(fields, dict):
        raise _Fail("读取卡片没有 fields")
    return fields


def _same(fields: dict, want: dict, what: str) -> None:
    got = {tag: fields.get(tag) or "" for tag in want}
    if got != want:
        raise _Fail(f"{what}：卡片字段 {got!r}，应为 {want!r}")


def _dry_update(run: _Run, key: dict, body: dict) -> None:
    status, payload = run.send(_UPDATE, dict(body, dry_run=True))
    if status != 200:
        raise _Fail(f"预演修改卡片：{status} {payload.get('code')} {payload.get('message')}"[:240])
    problem = preview_problem(payload, Want("rollback", "any", CARD, 0, False))
    if problem:
        raise _Fail("预演修改卡片：" + problem)
    _same(_fields_of(run, key), {"name": _OLD, "spec": "", "location": ""}, "预演之后")


def _update(run: _Run, body: dict, what: str) -> dict:
    payload = run.ok(_UPDATE, body, what)
    if not isinstance(payload.get("fields"), dict) or not isinstance(payload.get("previous"), dict):
        raise _Fail(f"{what}：响应缺 fields、previous")
    return payload


def _refusals(run: _Run, key: dict) -> None:
    cases = (
        ("价值字段", dict(key, fields={"original_value": 1}), 400),
        ("名称为空", dict(key, fields={"name": " "}), 400),
        ("不存在的卡片", dict(key, code=_NO_CARD, fields={"name": "x"}), 404),
    )
    for what, body, want in cases:
        status, payload = run.send(_UPDATE, dict(body, dry_run=True))
        if status != want:
            raise _Fail(f"{what}应 {want}，实际 {status} {payload.get('code')}")


def _card_edit(run: _Run) -> tuple[str, str]:
    fa = _fa_state(run)
    if run.cell(fa_depr_sql(_digits(fa.day[:4]), fa.period)) not in ("", "0"):
        raise _NotApplicable(f"固定资产当前期间已计提折旧，不能撤销本用例新增的卡片（{fa.day[:4]} 年第 {fa.period} 期）")
    code, asset = _create_card(run, fa, "95")
    key = _key(code, fa.day)
    before = _mark(run, asset)
    new = {"name": _NEW, "spec": _SPEC, "location": _SITE}
    body = dict(key, fields=new, expect={"name": _OLD, "spec": "", "location": ""})
    _dry_update(run, key, body)
    done = _update(run, body, "修改卡片")
    if done["fields"] != new or done["previous"] != {"name": _OLD, "spec": "", "location": ""}:
        raise _Fail(f"修改响应不对：fields={done['fields']!r} previous={done['previous']!r}")
    _same(_fields_of(run, key), new, "修改之后")
    status, payload = run.send(_UPDATE, body)
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail(f"过期的 expect 应 409 state_mismatch，实际 {status} {payload.get('code')}")
    detail = payload.get("detail")
    current = detail.get("current") if isinstance(detail, dict) else None
    if not isinstance(current, dict) or current.get("name") != _NEW:
        raise _Fail(f"409 的 detail.current 应给出当前名称 {_NEW!r}，实际 {current!r}")
    _update(run, dict(key, fields=done["previous"]), "改回")
    _same(_fields_of(run, key), {"name": _OLD, "spec": "", "location": ""}, "改回之后")
    _refusals(run, key)
    if _mark(run, asset) != before:
        raise _Fail("修改之后最大 sCardID 或这个资产编号的版本数变了：不应新增版本")
    return "PASS", f"卡片 {code}（资产编号 {asset}）：预演、带 expect 修改、读回、过期 expect 409、用 previous 改回，没有新增版本"


def _op(body):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_op


FA_CARD_EDIT_OPS = {"fa_card_edit": _op(_card_edit)}


def fa_card_edit_cases() -> list[CaseSpec]:
    # 同卡片新增、撤销：带 arc:fa_card（同表最大 sCardID 断言，彼此互斥）和 arc:write。
    step = Step("custom", sql_name="fa_card_edit", id_from="none")
    case = CaseSpec(
        "fa-card-edit",
        "固定资产卡片修改（受控 SQL）：预演、改名称 / 规格 / 地点、expect 过期 409、用 previous 改回，不新增版本",
        (),
        (step,),
        True,
        optional=True,
        tags=frozenset(("arc:" + CARD, "arc:write")),
        routes=(_UPDATE, _GET, _CREATE, _DELETE),
    )
    return [case]
