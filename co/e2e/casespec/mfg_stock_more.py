"""产成品入库无来源新增，材料出库、产成品入库修改时新增来源行，参照生产订单补料。

product-in-nosrc：无来源蓝字 2 个 → 改成 3 个 → 加一行 1 个 → 审核、弃审；再新增无来源红字 1 个 → 全部删除。
product-in-add-line：参照第一张产品检验单入 2 个 → 修改时加第二张检验单的行 1 个 → 两张检验单、两个订单行累计数随之变化，删除后回退。
material-out-add-line：参照第一张生产订单领 2 个 → 修改时加第二张订单的子件 1 个 → 两个子件已领数量随之变化、表头订单号清空，删除后回退。
material-out-supplement：参照子件补料 1 个 → 已领数量、补料数量都加 1，改成 2 个后都加 2，
  修改、删除后回退。
material-out-supplement-apply：临时打开库存选项「生产补料必有补料申请单」（ST / bComplementMustApply），补料应为 409，选项原样恢复，独占。
product-in-merged-add-line：参照合并检验单的第一个来源入 1 个 → 修改时加第二个来源的行（带 source_id，不带被拒）→ 再做红字，同样加行 →
  来源、检验单、订单行累计数随之变化，删除后回退。
product-in-mo-add-line：参照第一张生产订单入 1 个 → 修改时加第二张订单的行 1 个 → 两个订单行合格入库数量随之变化，删除后回退；
  挑不到两条订单行时现建（mo_made）。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.casespec import mfg_sources_sql as sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import with_restore
from co.e2e.casespec.mfg_sources import (
    _CHECK_IN, _CREATE, _DELETE, _GEN, _ORDER_OUT, _UPDATE, _VERIFY, _audit_and_drop, _Doc, _make, _need, _need_checks, _op, _same, _set_qty,
    _shape,
)
from co.e2e.casespec.mo_made import made_orders
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_chain import pick_or_make_checks
from co.e2e.casespec.qm_merged_in_sql import merged_pick_sql, pair_levels_sql, pair_sql
from co.e2e.casespec.srcless_sql import mo_pick_sql, two_mo_lines_sql
from co.e2e.casespec.stock_plus import _Fail, _guard, _Run
from co.e2e.testdata import MATERIAL_OUT_RD, PRODUCT_IN_RD
from co.e2e.testdata import value as td


def _add_line(run: _Run, doc: _Doc, made: int, source_line: str, source: str = "") -> None:
    line = {"op": "add", "source_line_id": int(source_line), "iquantity": 1, **({"source_id": int(source)} if source else {})}
    run.ok(_UPDATE, {"type": doc.kind, "id": made, "lines": [line]}, "新增来源行" + doc.kind)


def _free_in(run: _Run) -> tuple[str, str]:
    wh, inv, dep = _need(run, sql.self_made_sql(), 3, "可入库的自制存货")
    head = {"cwhcode": wh, "cdepcode": dep, "crdcode": td(PRODUCT_IN_RD), "ddate": run.env.today}
    body = {"type": "product_in", "head": head, "lines": [{"cinvcode": inv, "iquantity": 2}]}
    doc = _Doc("product_in", "", "", wh)
    blue = run.made(_CREATE, body, "新增无来源产成品入库")
    run.drop("product_in", blue)
    _set_qty(run, doc, blue, 3)
    run.ok(_UPDATE, {"type": "product_in", "id": blue, "lines": [{"op": "add", "cinvcode": inv, "iquantity": 1}]}, "新增无来源行")
    _shape("蓝字数量合计", doc.shape(run, blue)[4:5], ["4.0000"])
    run.ok(_VERIFY, {"type": "product_in", "id": blue, "action": "verify"}, "审核无来源产成品入库")
    run.unverify("product_in", blue)
    red = run.made(_CREATE, {**body, "head": {**head, "red": True}, "lines": [{"cinvcode": inv, "iquantity": 1}]}, "新增无来源红字产成品入库")
    run.drop("product_in", red)
    _shape("红字数量合计", doc.shape(run, red)[4:5], ["-1.0000"])
    run.settle(3)
    return "PASS", f"无来源产成品入库 {blue}、红字 {red}：新增、修改、审核、弃审、删除"


def _in_add(run: _Run) -> tuple[str, str]:
    ck1, mo1, ck2, mo2, wh = _need_checks(run, "两张可入库到同一仓库的产品检验单")
    doc = _Doc("product_in", "qm_product_check", sql.received_sql((ck1, ck2), (mo1, mo2)), wh)
    base = doc.read(run)
    made = _make(run, doc, ((ck1, ck1, 2),))
    _add_line(run, doc, made, ck2)
    _same("新增行后", doc.read(run), base, (2, 1, 2, 1))
    _audit_and_drop(run, doc, made, base)
    return "PASS", f"产成品入库 {made}：修改时加检验单 {ck2} 的行，累计数同步，删除后回退"


def _in_add_merged(run: _Run) -> tuple[str, str]:
    picked = pick_or_make_checks(run, merged_pick_sql(), 6, True)
    pair = run.pick(pair_sql(picked[0]), 4) if picked else None
    if picked is None or pair is None:
        return "N/A", "测试账套挑不到两个来源的合并检验产品检验单"
    check, wh = picked[0], picked[4]
    src1, mo1, src2, mo2 = pair
    doc = _Doc("product_in", "qm_product_check", pair_levels_sql(check, (src1, src2), (mo1, mo2)), wh)
    base = doc.read(run)
    blue = _make(run, doc, ((check, src1, 1),))
    status, payload = run.send(_UPDATE, {"type": "product_in", "id": blue, "lines": [
        {"op": "add", "source_line_id": int(src2), "iquantity": 1}]})
    if (status, payload.get("field")) != (400, "lines.0.source_id"):
        raise _Fail(f"合并来源不带 source_id 应 400 lines.0.source_id，实际 {status} {payload.get('message')}"[:240])
    _add_line(run, doc, blue, src2, check)
    _same("新增行后", doc.read(run), base, (1, 1, 2, 1, 1))
    red = _make(run, doc, ((check, src1, 1),), True)
    _add_line(run, doc, red, src2, check)
    _same("红字新增行后", doc.read(run), base, (0, 0, 0, 0, 0))
    _shape("红字产成品入库数量合计", doc.shape(run, red)[4:5], ["-2.0000"])
    run.settle(1)
    _audit_and_drop(run, doc, blue, base)
    return "PASS", f"合并检验单 {check}：产成品入库 {blue}、红字 {red} 修改时加第二个来源的行，累计数同步，删除后回退"


def _in_add_mo(run: _Run) -> tuple[str, str]:
    pair = run.pick(two_mo_lines_sql(), 5)
    like = run.pick(mo_pick_sql(False), 4) if pair is None else None
    if like is not None:
        made_orders(run, like[1])
    mo1, line1, mo2, line2, wh = pair or _need(run, two_mo_lines_sql(), 5, "两张可入库到同一仓库、不需检验的生产订单")
    doc = _Doc("product_in", "production_order", sql.qualified_sql((line1, line2)), wh)
    base = doc.read(run)
    made = _make(run, doc, ((mo1, line1, 1),))
    _add_line(run, doc, made, line2)
    _same("新增行后", doc.read(run), base, (1, 1))
    _shape("产成品入库（行数|订单行数|检验单数|订单号|合计|红字）", doc.shape(run, made), ["2", "2", "0", "", "2.0000", "0"])
    _audit_and_drop(run, doc, made, base)
    return "PASS", f"产成品入库 {made}：修改时加订单 {mo2} 的行，合格入库数量同步，删除后回退"


def _out_add(run: _Run) -> tuple[str, str]:
    mo1, al1, mo2, al2, wh = _need(run, sql.two_orders_sql(), 5, "两张可在同一仓库领料的生产订单")
    doc = _Doc("material_out", "production_order", sql.issued_sql((al1, al2)), wh)
    base = doc.read(run)
    made = _make(run, doc, ((mo1, al1, 2),))
    _add_line(run, doc, made, al2)
    _same("新增行后", doc.read(run), base, (2, 1))
    _shape("材料出库（行数|订单数|第一行订单|订单号|合计|红字）", doc.shape(run, made), ["2", "2", "1", "", "3.0000", "0"])
    _audit_and_drop(run, doc, made, base)
    return "PASS", f"材料出库 {made}：修改时加订单 {mo2} 的子件，已领数量同步，删除后回退"


def _supplement(run: _Run) -> tuple[str, str]:
    mo, alloc, wh, _inv, _dep = _need(run, sql.one_alloc_sql(), 5, "可领料的生产订单子件")
    issued = _Doc("material_out", "production_order", sql.issued_sql((alloc,)), wh)
    extra = _Doc("material_out", "production_order", sql.replenished_sql((alloc,)), wh)
    base, more = issued.read(run), extra.read(run)
    body = issued.body(run, ((mo, alloc, 1),))
    body["head"]["biscomplement"] = True
    made = run.made(_GEN, body, "生成补料材料出库")
    run.drop("material_out", made)
    for label, add in (("补料后", 1), ("修改补料后", 2)):
        if add == 2:
            _set_qty(run, issued, made, 2)
        _same(label + "已领", issued.read(run), base, (add,))
        _same(label + "补料", extra.read(run), more, (add,))
    _audit_and_drop(run, issued, made, base)
    _same("删除后补料", extra.read(run), more, (0,))
    return "PASS", f"子件 {alloc} 补料 {made}：已领数量、补料数量同步，删除后回退"


def _apply_body(run: _Run) -> tuple[str, str]:
    mo, alloc, wh, _inv, _dep = _need(run, sql.one_alloc_sql(), 5, "可领料的生产订单子件")
    doc = _Doc("material_out", "production_order", "", wh)
    body = doc.body(run, ((mo, alloc, 1),))
    body["head"]["biscomplement"] = True
    status, payload = run.send(_GEN, body)
    if status == 200:
        run.drop("material_out", int(payload.get("id") or 0))
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail(f"补料必有申请单时应为 409 state_mismatch，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    return "PASS", "409 " + str(payload.get("message"))[:200]


def _restore_option(run: _Run, old: str) -> str:
    run.cell(sql.supplement_option_set_sql(old, "True"))
    got = run.cell(sql.supplement_option_sql())
    return "" if got == "1|" + old else f"选项 bComplementMustApply 应改回 {old or '空'}，实际 {got}"


def _apply_on(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    run = _Run(env, spec)
    opt = run.cell(sql.supplement_option_sql()).split("|")
    if len(opt) != 2 or opt[0] != "1":
        return "N/A", "库存选项 bComplementMustApply 不是恰好一行，不动选项"
    old = opt[1]

    def body() -> tuple[str, str]:
        if old != "True" and run.cell(sql.supplement_option_set_sql("True", old)) != "1":
            return "FAIL", "临时打开 bComplementMustApply 应改 1 行"
        return _guard(env, spec, _apply_body)

    return with_restore(body, (("恢复 bComplementMustApply", lambda: _restore_option(run, old)),))


_CASES: tuple[tuple[str, str, Callable, tuple[str, ...], str], ...] = (
    ("product-in-nosrc", "无来源产成品入库蓝字、红字：新增、修改、审核、弃审、删除", _free_in,
     ("new:product_in", "w:product_in", "stock"), _CREATE),
    ("product-in-add-line", "产成品入库修改时新增另一张产品检验单的行", _in_add, _CHECK_IN, _GEN),
    ("product-in-merged-add-line", "产成品入库（蓝字、红字）修改时新增合并检验单另一个来源的行", _in_add_merged, _CHECK_IN, _GEN),
    ("product-in-mo-add-line", "产成品入库修改时新增另一张生产订单的行", _in_add_mo,
     ("new:product_in", "w:product_in", "w:production_order", "stock"), _GEN),
    ("material-out-add-line", "材料出库修改时新增另一张生产订单的子件行", _out_add, _ORDER_OUT, _GEN),
    ("material-out-supplement", "参照生产订单补料：已领数量与补料数量同步", _supplement,
     (*_ORDER_OUT, "opt:bComplementMustApply"), _GEN),
)

_APPLY = "material-out-supplement-apply"
MFG_STOCK_MORE_OPS = {
    **{row[0].replace("-", "_"): _op(row[2]) for row in _CASES},
    _APPLY.replace("-", "_"): _apply_on,
}


def mfg_stock_more_cases() -> list[CaseSpec]:
    rows = []
    for name, title, _body, tags, route in _CASES:
        rd = MATERIAL_OUT_RD if name.startswith("material-out") else PRODUCT_IN_RD
        step = Step("custom", route, sql_name=name.replace("-", "_"), id_from="none")
        rows.append(CaseSpec(name, title, (), (step,), True, optional=True, data=(rd,), tags=frozenset(tags),
                             routes=(route, _UPDATE, _VERIFY, _DELETE)))
    step = Step("custom", _GEN, sql_name=_APPLY.replace("-", "_"), id_from="none")
    rows.append(CaseSpec(_APPLY, "打开「生产补料必有补料申请单」：参照生产订单补料 409，选项原样恢复", (), (step,), True, optional=True,
                         data=(MATERIAL_OUT_RD,), tags=frozenset((*_ORDER_OUT, "opt:bComplementMustApply")),
                         routes=(_GEN, _DELETE), exclusive=True))
    return rows
