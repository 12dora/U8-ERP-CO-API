"""生产订单子件增删改（vouchers/update 行上带 components，走 U8 生产订单卡片同一套 BF 保存，第二级写入）。

照生产订单新增挑单（moc_*）新建一张按标准 BOM 展开的生产订单，然后：
- mo-components-add-delete（未审核）：预演新增不改单据 → 新增一个子件（另挑的 bBomSub 存货）：原有子件 AllocateId、数量都不变，
  新子件出现、响应带新 AllocateId → 删除它：子件回到新增前（AllocateId 全部相同）；
- mo-components-update-qty（未审核）：第一个子件数量翻倍：AllocateId 不变、数量为新值，其余子件不变；
- mo-components-audited-qty（已审核）：审核后第一个子件（未领料）数量加 1：仍已审核、AllocateId 不变；
- mo-components-delete-issued（已审核）：领一个子件（材料出库）后删除它 409，子件仍在；
- mo-components-update-bad-allocate（未审核）：不存在的 allocate_id 404、核对存货不符 409，子件都不变。
各用例最后删除订单（审核过的先弃审，领了料的先删出库单）。桥没开第二级写入或账套不在测试账套名单里、挑不到存货记 N/A。
步骤 kind 为 "custom"，sql_name 是操作名（MO_COMPS_OPS 并入 ops_run）；中途失败时尽力清理（快照还原兜底）。
"""

from __future__ import annotations

from dataclasses import dataclass, field
from decimal import Decimal

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.mo_create import moc_new
from co.e2e.casespec.mo_edit import MEMO_ISSUE, wh_decode
from co.e2e.casespec.mo_edit_sql import MOE_READBACK
from co.e2e.casespec.mo_subs_replace_sql import subs_pick_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_reject import _brief, _Fail, _send
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.testdata import MATERIAL_OUT_RD
from co.e2e.testdata import value as td

_KIND = "production_order"
CREATE = "/v1/vouchers/create"
UPDATE = "/v1/vouchers/update"
LOAD = "/v1/vouchers/load"
DELETE = "/v1/vouchers/delete"
VERIFY = "/v1/vouchers/verify"
GEN = "/v1/vouchers/generate"
_TIER = ("feature_disabled", "test_account_only")
NAMES = (
    "mo-components-add-delete",
    "mo-components-update-qty",
    "mo-components-audited-qty",
    "mo-components-delete-issued",
    "mo-components-update-bad-allocate",
)


@dataclass
class Run:
    env: Env
    spec: CaseSpec
    mo: int = 0
    verified: bool = False
    out: int = 0
    notes: list[str] = field(default_factory=list)


class _NA(Exception):
    pass


def _allocs(run: Run) -> dict[int, tuple[int, str, Decimal]]:
    """读取订单：AllocateId → (MoDId, 存货, 数量)。"""
    status, payload = _send(run.env, LOAD, {"type": _KIND, "id": run.mo})
    rows = payload.get("allocations")
    if status != 200 or not isinstance(rows, list):
        raise _Fail("读取生产订单应 200 且带 allocations，实际 " + _brief(status, payload))
    return {int(str(r["AllocateId"])): (int(str(r["MoDId"])), str(r["InvCode"]).strip(), Decimal(str(r["Qty"])).normalize())
            for r in rows}


def _create(run: Run) -> dict[int, tuple[int, str, Decimal]]:
    status, payload = _send(run.env, CREATE, moc_new(run.env))
    doc = payload.get("id")
    if status != 200 or type(doc) is not int or doc <= 0:
        raise _Fail("新建生产订单应 200 并返回 id，实际 " + _brief(status, payload))
    run.mo = doc
    allocs = _allocs(run)
    if not allocs:
        raise _NA("新建的生产订单没有展开子件")
    return allocs


def _verify(run: Run, action: str) -> None:
    status, payload = _send(run.env, VERIFY, {"type": _KIND, "id": run.mo, "action": action})
    if status != 200:
        raise _Fail(f"{action} 应 200，实际 " + _brief(status, payload))
    run.verified = action == "verify"


def _body(run: Run, line: int, items: list[dict], dry: bool = False) -> dict:
    body = {"type": _KIND, "id": run.mo, "lines": [{"op": "update", "line_id": line, "components": items}]}
    return dict(body, dry_run=True) if dry else body


def _update(run: Run, line: int, items: list[dict], dry: bool = False) -> dict:
    status, payload = _send(run.env, UPDATE, _body(run, line, items, dry))
    if status == 403 and payload.get("code") in _TIER:
        raise _NA("桥没开第二级写入或账套不在测试账套名单里：" + str(payload.get("message"))[:80])
    want_ok = payload.get("dry_run") is True if dry else payload.get("ok") is True and payload.get("changed") == 1
    if status != 200 or not want_ok:
        raise _Fail(("预演" if dry else "子件修改") + "应 200，实际 " + _brief(status, payload))
    return payload


def _refused(run: Run, line: int, items: list[dict], want: tuple[int, str]) -> str:
    status, payload = _send(run.env, UPDATE, _body(run, line, items))
    if status == 403 and payload.get("code") in _TIER:
        raise _NA("桥没开第二级写入或账套不在测试账套名单里：" + str(payload.get("message"))[:80])
    if (status, payload.get("code")) != want:
        raise _Fail(f"应 {want[0]} {want[1]}，实际 " + _brief(status, payload))
    return str(status)


def _changed(payload: dict, op: str) -> dict:
    for line in payload.get("details") or []:
        for item in line.get("components") or []:
            if item.get("op") == op:
                return item
    raise _Fail(f"响应 details[].components 里没有 op={op} 的子件")


def _same(got: dict, want: dict, what: str) -> None:
    if got != want:
        raise _Fail(f"{what}：子件应为 {sorted(want.items())}，实际 {sorted(got.items())}"[:220])


def _first(allocs: dict[int, tuple[int, str, Decimal]]) -> int:
    return min(allocs)


def _add_delete(run: Run) -> str:
    before = _create(run)
    aid = _first(before)
    line = before[aid][0]
    picked = first_cell(run_guarded(run.env, subs_pick_sql(run.env.bag["moc_inv"]), run.spec.name)).split("|")[0].strip()
    if not picked:
        raise _NA("挑不到可做子件的存货（允许做 BOM 子件、未停用、不是母件和它的子件）")
    add = {"op": "add", "inv_code": picked, "qty": 2, "remark": "u8co e2e 子件新增"}
    _update(run, line, [add], dry=True)
    _same(_allocs(run), before, "预演后")
    made = _changed(_update(run, line, [add]), "add")
    new_id = made.get("allocate_id")
    now = _allocs(run)
    if type(new_id) is not int or new_id in before or new_id not in now or now[new_id][1].upper() != picked.upper():
        raise _Fail(f"新增子件的 allocate_id {new_id} 不在回读里或不是新主键")
    _same({k: v for k, v in now.items() if k != new_id}, before, "新增后原有子件")
    _update(run, line, [{"op": "delete", "allocate_id": new_id, "inv_code": picked}])
    _same(_allocs(run), before, "删除后")
    return f"新增子件 {picked}（新 AllocateId {new_id}）后删除，原有 {len(before)} 个子件 AllocateId 不变"


def _update_qty(run: Run, audited: bool) -> str:
    before = _create(run)
    if audited:
        _verify(run, "verify")
    aid = _first(before)
    line, inv, qty = before[aid]
    target = qty + 1 if audited else qty * 2
    payload = _update(run, line, [{"op": "update", "allocate_id": aid, "inv_code": inv, "qty": float(target)}])
    if audited and payload.get("state", {}).get("verified") is not True:
        raise _Fail("已审核订单改子件后应仍为已审核")
    want = dict(before)
    want[aid] = (line, inv, target.normalize())
    _same(_allocs(run), want, "改数量后")
    if audited:
        _verify(run, "unverify")
    return f"子件 {inv}（AllocateId {aid}）数量 {qty} → {target}，AllocateId 不变" + ("，仍已审核" if audited else "")


def _delete_issued(run: Run) -> str:
    before = _create(run)
    _verify(run, "verify")
    pick = {key: first_cell(run_guarded(run.env, MOE_READBACK[key](str(run.mo), {}), run.spec.name)).strip()
            for key in ("mou_pick_aid", "mou_pick_qty", "mou_pick_wh")}
    if not pick["mou_pick_aid"].isdigit():
        raise _NA("没有可领料的子件（领用、变动用量、非批次、现存量够）")
    aid = int(pick["mou_pick_aid"])
    head = {"cWhCode": wh_decode(pick["mou_pick_wh"]), "cRdCode": td(MATERIAL_OUT_RD), "dDate": run.env.today,
            "cMemo": MEMO_ISSUE}
    lines = [{"source_line_id": aid, "quantity": float(Decimal(pick["mou_pick_qty"]))}]
    status, payload = _send(run.env, GEN, {"type": "material_out", "id": run.mo, "head": head, "lines": lines})
    if status != 200 or type(payload.get("id")) is not int:
        raise _Fail("生成材料出库单应 200，实际 " + _brief(status, payload))
    run.out = payload["id"]
    got = _refused(run, before[aid][0], [{"op": "delete", "allocate_id": aid}], (409, "state_mismatch"))
    if aid not in _allocs(run):
        raise _Fail("删除被拒后子件不见了")
    _drop_out(run)
    _verify(run, "unverify")
    return f"领料的子件 {before[aid][1]}（AllocateId {aid}）删除 {got}，子件仍在"


def _bad_allocate(run: Run) -> str:
    before = _create(run)
    aid = _first(before)
    line, inv = before[aid][0], before[aid][1]
    missing = _refused(run, line, [{"op": "update", "allocate_id": max(before) + 1000000, "qty": 1}], (404, "not_found"))
    other = inv + "-X" if len(inv) < 58 else "U8CO-NO-INV"
    mismatch = _refused(run, line, [{"op": "update", "allocate_id": aid, "inv_code": other, "qty": 1}], (409, "state_mismatch"))
    _same(_allocs(run), before, "被拒后")
    return f"不存在的 allocate_id {missing}、存货不符 {mismatch}，子件不变"


def _drop_out(run: Run) -> None:
    if run.out:
        status, payload = _send(run.env, DELETE, {"type": "material_out", "id": run.out})
        if status != 200:
            raise _Fail("删除材料出库单应 200，实际 " + _brief(status, payload))
        run.out = 0


def _finish(run: Run) -> None:
    status, payload = _send(run.env, DELETE, {"type": _KIND, "id": run.mo})
    if status != 200 or payload.get("deleted") is not True:
        raise _Fail("删除生产订单应 200 deleted=true，实际 " + _brief(status, payload))
    run.mo = 0


def _cleanup(run: Run) -> str:
    # 尽力而为：删出库单、弃审、删订单；快照还原兜底。
    notes = []
    for route, body in (
        (DELETE, {"type": "material_out", "id": run.out} if run.out else None),
        (VERIFY, {"type": _KIND, "id": run.mo, "action": "unverify"} if run.mo and run.verified else None),
        (DELETE, {"type": _KIND, "id": run.mo} if run.mo else None),
    ):
        if body is None:
            continue
        try:
            status, _payload = _send(run.env, route, body)
            notes.append(f"补偿 {route} {body['id']} 返回 {status}")
        except Exception as exc:  # 尽力而为
            notes.append(f"补偿 {route} {body['id']} 出错：{str(exc)[:60]}")
    return "；".join(notes)


_FLOWS = {
    NAMES[0]: _add_delete,
    NAMES[1]: lambda run: _update_qty(run, False),
    NAMES[2]: lambda run: _update_qty(run, True),
    NAMES[3]: _delete_issued,
    NAMES[4]: _bad_allocate,
}


def mo_comps(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    run = Run(env, spec)
    try:
        detail = _FLOWS[spec.name](run)
        _finish(run)
        return "PASS", detail
    except _NA as exc:
        tail = _cleanup(run)
        return "N/A", (str(exc) + ("；" + tail if tail else ""))[:240]
    except Exception as exc:
        # 断言失败、读取失败、中断、网络超时等任何异常，都先尽力清理再记 FAIL。
        tail = _cleanup(run)
        return "FAIL", (str(exc) + ("；" + tail if tail else ""))[:240]


MO_COMPS_OPS = {"mo_comps": mo_comps}

_TITLES = (
    "生产订单子件新增、删除（未审核）：预演不改单据，原有子件 AllocateId 不变",
    "生产订单子件改数量（未审核）：AllocateId 不变、其余子件不变",
    "已审核生产订单子件改数量：仍已审核、AllocateId 不变",
    "已领料的生产订单子件删除 409，子件仍在",
    "生产订单子件修改拒绝：不存在的 allocate_id 404、存货不符 409",
)


def mo_comps_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="mo_comps", id_from="none")
    cases = []
    for name, title in zip(NAMES, _TITLES, strict=True):
        issued = name == NAMES[3]
        tags = ("bom", "new:material_out", "w:material_out", "stock") if issued else ("bom",)
        cases.append(
            CaseSpec(
                name,
                title,
                ("moc_inv", "moc_dept", "moc_type"),
                (step,),
                True,
                optional=True,
                tags=frozenset(tags),
                routes=(CREATE, UPDATE, LOAD, DELETE, VERIFY) + ((GEN,) if issued else ()),
                data=(MATERIAL_OUT_RD,) if issued else (),
            )
        )
    return cases
