"""库存自由修改、红字采购入库修改、原位换存货、产成品入库修改与来源库存销售出库换仓用例，全程自建自删。

stock-free-and-swap：
  - 无来源材料出库单自由修改（ST.ballowAddnewVouch 关闭时预演+改表头备注/加量/新增行/原位换存货；打开时拒绝 409）；
  - 未审核红字采购入库单修改（预演+改表头备注/加量/改价/新增行/原位换存货，保持 bredvouch=1 且数量全负；超库存 409）；
  - 其他入库单原位换存货（预演+改 cInvCode）、货位行换料 409、19 货位调整单换料 400。
product-in-update-more：
  - 参照生产订单（自建免检 MO）、挑取既有非合并/合并检验 QM04 生成产成品入库，验证预演、加减量、超剩余 409，
    核对全部来源累计数回写并在删除后回退归零；若存在未审核不良品处理单来源入库单，另核对改数量 400。
sale-out-nosrc-wh-flip（独占）：
  - 在快照窗口内临时翻转 SA.dSaleStartDate、ST.bSAcreat 与 ST.bCanModifySaleoutWh，验证无来源销售出库单
    在选项关闭时换仓库 409、打开时预演与换仓库 200，随后删单并原样还原选项。
"""

from __future__ import annotations

import datetime as dt
from decimal import Decimal

from co.e2e.account_values import tax_rate, taxed
from co.e2e.casespec import flip_util as fu
from co.e2e.casespec import qm_merged_in_sql as msq
from co.e2e.casespec import sale_out_nosrc_update_sql as so_sql
from co.e2e.casespec import stock_free_edit_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_settle_manual import _made_verified
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_UPD = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
CASE_STOCK_FREE = "stock-free-and-swap"
CASE_PRODUCT_MORE = "product-in-update-more"
CASE_SO_WH_FLIP = "sale-out-nosrc-wh-flip"


def _expect(ok: bool, msg: str) -> None:
    if not ok:
        raise _Fail(msg)


def _line_id(run: _Run, table: str, doc_id: int) -> int:
    raw = run.cell(q.first_line_sql(table, doc_id))
    _expect(raw.isdigit() and int(raw) > 0, f"读不到 {table}({doc_id}) 首行主键：{raw}")
    return int(raw)


def _refuse(run: _Run, body: dict, want: int, what: str) -> None:
    status, payload = run.send(_UPD, body)
    _expect(status == want, f"{what} 应 {want}，实际 {status} {payload.get('code')} {payload.get('message')}")


def _test_material_out_free(run: _Run, parts: list[str]) -> str:
    wh, _ven, dep, _pt, rd_out, inv1, inv2, mat_opt = parts
    if mat_opt.strip().lower() in ("1", "true"):
        hit = run.pick(q.nosrc_mat_pick_sql(), 2)
        if hit is None:
            return "领料必有订单打开且无未审核无来源材料出库单，跳过领料 409"
        _refuse(run, {"type": "material_out", "id": int(hit[0]), "head": {"cmemo": "ST-MAT-409"}}, 409, "领料必有订单打开改无来源材料出库")
        return f"领料必有订单打开改材料出库 {hit[0]} 409 通过"
    doc = run.made(_CREATE, {
        "type": "material_out",
        "head": {"cwhcode": wh, "crdcode": rd_out, "cdepcode": dep, "ddate": run.env.today, "cmemo": "ST-MAT"},
        "lines": [{"cinvcode": inv1, "iquantity": 1}],
    }, "无来源新建材料出库")
    run.drop("material_out", doc)
    line1 = _line_id(run, "rdrecords11", doc)
    run.ok(_UPD, {"type": "material_out", "id": doc, "dry_run": True, "head": {"cmemo": "ST-MAT-DRY"},
                  "lines": [{"op": "update", "line_id": line1, "cinvcode": inv2, "iquantity": 2}]}, "材料出库预演自由改")
    _expect(run.cell(q.rd11_state_sql(doc)) == f"1|{inv1}|1.00|ST-MAT", "材料出库预演不应落库")
    run.ok(_UPD, {
        "type": "material_out", "id": doc, "head": {"cmemo": "ST-MAT-改"},
        "lines": [
            {"op": "update", "line_id": line1, "cinvcode": inv2, "iquantity": 2, "cbmemo": "换料加量"},
            {"op": "add", "cinvcode": inv1, "iquantity": 1, "cbmemo": "加行"},
        ],
    }, "无来源材料出库自由修改")
    got = run.cell(q.rd11_state_sql(doc))
    want = f"2|{inv2}|2.00|ST-MAT-改"
    _expect(got == want, f"材料出库修改后应为 {want}，实际 {got}")
    run.settle(1)
    return f"材料出库 {doc} 自由改+换料通过"


def _test_red_pur_in(run: _Run, parts: list[str]) -> str:
    wh, ven, dep, pt, _rd_out, inv1, inv2, _mat_opt = parts
    avail2 = int(_dec(run.cell(q.stock_avail_sql(wh, inv2))))
    doc = run.made(_CREATE, {
        "type": "purchase_in",
        "head": {"red": True, "cwhcode": wh, "cvencode": ven, "cdepcode": dep, "cptcode": pt,
                 "ddate": run.env.today, "cmemo": "ST-REDPIN"},
        "lines": [{"cinvcode": inv1, "iquantity": 1, "ioritaxcost": float(taxed(run.env.bag, 10)), "itaxrate": tax_rate(run.env.bag)}],
    }, "无来源新建红字采购入库")
    run.drop("purchase_in", doc)
    line1 = _line_id(run, "rdrecords01", doc)
    run.ok(_UPD, {"type": "purchase_in", "id": doc, "dry_run": True, "head": {"cmemo": "ST-REDPIN-DRY"},
                  "lines": [{"op": "update", "line_id": line1, "iquantity": 2}]}, "红字入库预演修改")
    _expect(run.cell(q.rd01_red_state_sql(doc)) == f"1|1|{inv1}|-1.00|{taxed(run.env.bag, 10)}|ST-REDPIN", "红字入库预演不应落库")
    run.ok(_UPD, {
        "type": "purchase_in", "id": doc, "head": {"cmemo": "ST-REDPIN-改"},
        "lines": [
            {"op": "update", "line_id": line1, "cinvcode": inv2, "iquantity": 2, "ioritaxcost": float(taxed(run.env.bag, 20)), "itaxrate": tax_rate(run.env.bag)},
            {"op": "add", "cinvcode": inv1, "iquantity": 1, "ioricost": 10, "itaxrate": tax_rate(run.env.bag)},
        ],
    }, "红字采购入库修改")
    got = run.cell(q.rd01_red_state_sql(doc))
    want = f"1|2|{inv2}|-2.00|{taxed(run.env.bag, 20)}|ST-REDPIN-改"
    _expect(got == want, f"红字采购入库修改后应为 {want}，实际 {got}")
    _refuse(run, {"type": "purchase_in", "id": doc,
                  "lines": [{"op": "update", "line_id": line1, "iquantity": avail2 + 50}]}, 409, "红字入库超库存加量")
    run.settle(1)
    return f"红字入库 {doc} 修改与超库存 409 通过"


def _test_other_in_swap(run: _Run, parts: list[str]) -> str:
    wh, _ven, _dep, _pt, _rd_out, inv1, inv2, _mat_opt = parts
    doc = run.made(_CREATE, {
        "type": "other_in",
        "head": {"cwhcode": wh, "ddate": run.env.today, "cmemo": "ST-SWAP"},
        "lines": [{"cinvcode": inv1, "iquantity": 2}],
    }, "新建其他入库单")
    run.drop("other_in", doc)
    line1 = _line_id(run, "rdrecords08", doc)
    run.ok(_UPD, {"type": "other_in", "id": doc, "dry_run": True,
                  "lines": [{"op": "update", "line_id": line1, "cinvcode": inv2, "iquantity": 3}]}, "其他入库预演换存货")
    _expect(run.cell(q.rd08_state_sql(doc)) == f"{line1}|{inv1}|2.00", "其他入库预演不应落库")
    run.ok(_UPD, {
        "type": "other_in", "id": doc,
        "lines": [{"op": "update", "line_id": line1, "cinvcode": inv2, "iquantity": 3}],
    }, "其他入库原位换存货")
    got = run.cell(q.rd08_state_sql(doc))
    want = f"{line1}|{inv2}|3.00"
    _expect(got == want, f"其他入库换存货后应为 {want}，实际 {got}")
    run.settle(1)
    return f"其他入库 {doc} 换料通过"


def _test_swap_refusals(run: _Run) -> str:
    """货位行换料 409，以及 19 货位调整单换料 400。"""
    notes: list[str] = []
    bp = run.pick(q.binned_pick_sql(), 5)
    if bp is not None:
        bwh, pos1, _pos2, binv1, binv2 = (safe_lot(x) for x in bp)
        bdoc = run.made(_CREATE, {"type": "other_in", "head": {"cwhcode": bwh, "ddate": run.env.today, "cmemo": "ST-BIN"},
                                  "lines": [{"cinvcode": binv1, "iquantity": 1, "cposition": pos1}]}, "新建货位其他入库")
        run.drop("other_in", bdoc)
        bl1 = _line_id(run, "rdrecords08", bdoc)
        _refuse(run, {"type": "other_in", "id": bdoc, "lines": [{"op": "update", "line_id": bl1, "cinvcode": binv2}]},
                409, "货位行原位换存货")
        run.settle(1)
        notes.append("货位行换料 409")
    ps = run.pick(q.pos_stock_pick_sql(), 5)
    if ps is not None:
        pwh, p1, p2, pi1, pi2 = (safe_lot(x) for x in ps)
        pdoc = run.made(_CREATE, {"type": "position_adjust", "head": {"cwhcode": pwh, "ddate": run.env.today, "cmemo": "ST-19"},
                                  "lines": [{"cinvcode": pi1, "cbposcode": p1, "caposcode": p2, "iquantity": 1}]}, "新建货位调整单")
        run.drop("position_adjust", pdoc)
        pl1 = _line_id(run, "AdjustPVouchs", pdoc)
        _refuse(run, {"type": "position_adjust", "id": pdoc, "lines": [{"op": "update", "line_id": pl1, "cinvcode": pi2}]},
                400, "货位调整单(19)原位换存货")
        run.settle(1)
        notes.append("19 货位调整换料 400")
    return "、".join(notes) if notes else "无货位仓跳过货位/19拒绝"


def _stock_free_body(run: _Run) -> tuple[str, str]:
    raw = run.pick(q.stock_free_pick_sql(), 8)
    if raw is None:
        raise _NotApplicable("账套挑不到同一非货位仓内可用量 >= 5 的两个普通外购存货")
    parts = [safe_lot(p) for p in raw[:7]] + [raw[7]]
    n1 = _test_material_out_free(run, parts)
    n2 = _test_red_pur_in(run, parts)
    n3 = _test_other_in_swap(run, parts)
    n4 = _test_swap_refusals(run)
    return "PASS", f"{n1}；{n2}；{n3}；{n4}"


def _levels(run: _Run, check_id: int, autoid: int, modid: int) -> tuple[str, str, str]:
    parts = run.cell(msq.levels_sql(str(check_id), str(autoid), str(modid))).split("|")
    _expect(len(parts) == 3, f"回读三处累计数格式异常：{parts}")
    return tuple(str(_dec(p).normalize()) for p in parts)


def _refuse_over(run: _Run, body: dict, what: str) -> None:
    """超过来源剩余：选项 bOverMPIn 关闭时 409；打开时由 U8 判断（用例 product-in-over-receipt）。"""
    if run.cell(q.over_receipt_sql()) == "0":
        _refuse(run, body, 409, what)


def _plain_levels(run: _Run, check_id: int, modid: int) -> tuple[str, str]:
    parts = run.cell(q.qm04_levels_sql(check_id, modid)).split("|")
    _expect(len(parts) == 2, f"回读检验单/订单行累计数异常：{parts}")
    return str(_dec(parts[0]).normalize()), str(_dec(parts[1]).normalize())


def _test_plain_qm04(run: _Run, raw: list[str]) -> str:
    chk, modid, cap, wh, rd_in = int(raw[0]), int(raw[1]), _dec(raw[2]), safe_lot(raw[3]), safe_lot(raw[4])
    base = _plain_levels(run, chk, modid)
    pin = run.made(_GEN, {
        "type": "product_in", "id": chk, "source_type": "qm_product_check",
        "head": {"cwhcode": wh, "crdcode": rd_in, "ddate": run.env.today, "cmemo": "ST-PIN"},
        "lines": [{"source_line_id": chk, "quantity": 2}],
    }, "非合并检验单生成产成品入库 2")
    run.drop("product_in", pin)
    line1 = _line_id(run, "rdrecords10", pin)
    run.ok(_UPD, {"type": "product_in", "id": pin, "dry_run": True,
                  "lines": [{"op": "update", "line_id": line1, "iquantity": 4}]}, "非合并入库预演加量")
    _expect(_plain_levels(run, chk, modid) == tuple(str(_dec(b) + 2) for b in base), "非合并入库预演不应改累计数")
    run.ok(_UPD, {"type": "product_in", "id": pin, "lines": [{"op": "update", "line_id": line1, "iquantity": 4}]}, "产成品入库加量 2→4")
    after_up = _plain_levels(run, chk, modid)
    _refuse_over(run, {"type": "product_in", "id": pin, "lines": [{"op": "update", "line_id": line1, "iquantity": int(cap) + 5}]}, "产成品入库超检验单剩余")
    run.settle(1)
    back = _plain_levels(run, chk, modid)
    for idx, name in enumerate(("检验单 FsumQuantity", "订单行 QualifiedInQty")):
        b = _dec(base[idx])
        _expect(_dec(after_up[idx]) == b + 4, f"加量后{name}应为 {b + 4}，实际 {after_up[idx]}")
        _expect(_dec(back[idx]) == b, f"删除后{name}应回退到 {b}，实际 {back[idx]}")
    return f"非合并检验 {chk} → 入库 {pin}（2→4 回写与超量 409）"


def _test_merged_qm04(run: _Run, raw: list[str]) -> str:
    chk, autoid, modid, cap = int(raw[0]), int(raw[1]), int(raw[2]), _dec(raw[3])
    wh, rd_in = safe_lot(raw[4]), safe_lot(raw[5])
    base = _levels(run, chk, autoid, modid)
    pin = run.made(_GEN, {
        "type": "product_in", "id": chk, "source_type": "qm_product_check",
        "head": {"cwhcode": wh, "crdcode": rd_in, "ddate": run.env.today, "cmemo": "ST-PINM"},
        "lines": [{"source_line_id": autoid, "quantity": 2}],
    }, "合并检验生成产成品入库 2")
    run.drop("product_in", pin)
    line1 = _line_id(run, "rdrecords10", pin)
    run.ok(_UPD, {"type": "product_in", "id": pin, "dry_run": True,
                  "lines": [{"op": "update", "line_id": line1, "iquantity": 3}]}, "合并入库预演加量")
    _expect(_levels(run, chk, autoid, modid) == tuple(str(_dec(b) + 2) for b in base), "合并入库预演不应改累计数")
    run.ok(_UPD, {"type": "product_in", "id": pin, "lines": [{"op": "update", "line_id": line1, "iquantity": 1}]}, "合并入库减量")
    after_down = _levels(run, chk, autoid, modid)
    run.ok(_UPD, {"type": "product_in", "id": pin, "lines": [{"op": "update", "line_id": line1, "iquantity": 3}]}, "合并入库加量")
    after_up = _levels(run, chk, autoid, modid)
    _refuse_over(run, {"type": "product_in", "id": pin, "lines": [{"op": "update", "line_id": line1, "iquantity": int(cap) + 5}]}, "合并入库超量")
    run.settle(1)
    back = _levels(run, chk, autoid, modid)
    for idx, name in enumerate(("来源 FSUMQUANTITY", "检验单 FsumQuantity", "订单行 QualifiedInQty")):
        b = _dec(base[idx])
        _expect(_dec(after_down[idx]) == b + 1, f"减量后{name}应为 {b + 1}，实际 {after_down[idx]}")
        _expect(_dec(after_up[idx]) == b + 3, f"加量后{name}应为 {b + 3}，实际 {after_up[idx]}")
        _expect(_dec(back[idx]) == b, f"删除后{name}应回退到 {b}，实际 {back[idx]}")
    return f"合并检验 {chk} 来源 {autoid} → 入库 {pin}（2→1→3 三处回写与删除归零）"


def _test_mo_product_in(run: _Run, raw: list[str]) -> str:
    """自建临时 BOM 与免检生产订单 → 参照生产订单生单 → 预演、加量、超限 409 与删除归零。"""
    inv, sub, excess = safe_lot(raw[0]), safe_lot(raw[1]), _dec(raw[2])
    mt, dep, wh, rd_in = safe_lot(raw[3]), safe_lot(raw[4]), safe_lot(raw[5]), safe_lot(raw[6])
    over_mp = raw[7].strip().lower() in ("1", "true")
    _made_verified(run, _CREATE, {
        "type": "bom", "head": {"inv_code": inv, "version_desc": "ST-BOM"},
        "lines": [{"inv_code": sub, "base_qty_n": 1, "base_qty_d": 1, "sort_seq": 10}],
    }, "新建临时物料清单")
    due = (dt.date.fromisoformat(run.env.today) + dt.timedelta(days=2)).isoformat()
    mo = _made_verified(run, _CREATE, {
        "type": "production_order", "head": {"remark": "ST-MO"},
        "lines": [{"inv_code": inv, "qty": 10, "start_date": run.env.today, "due_date": due, "mo_type": mt, "dept_code": dep}],
    }, "新建免检生产订单 10")
    mp = run.cell(q.mo_detail_sql(mo)).split("|")
    _expect(len(mp) == 2 and mp[0].isdigit(), f"读不到生产订单 {mo} 行：{mp}")
    modid = int(mp[0])
    pin = run.made(_GEN, {
        "type": "product_in", "id": mo, "source_type": "production_order",
        "head": {"cwhcode": wh, "crdcode": rd_in, "ddate": run.env.today, "cmemo": "ST-MOPIN"},
        "lines": [{"source_line_id": modid, "quantity": 2}],
    }, "参照生产订单生成产成品入库 2")
    run.drop("product_in", pin)
    line1 = _line_id(run, "rdrecords10", pin)
    run.ok(_UPD, {"type": "product_in", "id": pin, "dry_run": True,
                  "lines": [{"op": "update", "line_id": line1, "iquantity": 4}]}, "MO 产成品入库预演加量")
    _expect(_dec(run.cell(q.mo_detail_sql(mo)).split("|")[1]) == Decimal(2), "MO 产成品入库预演不应改 QualifiedInQty")
    run.ok(_UPD, {"type": "product_in", "id": pin,
                  "lines": [{"op": "update", "line_id": line1, "iquantity": 4}]}, "MO 产成品入库加量 2→4")
    _expect(_dec(run.cell(q.mo_detail_sql(mo)).split("|")[1]) == Decimal(4), "MO 产成品入库加量后 QualifiedInQty 应为 4")
    over = int(Decimal(10) * (Decimal(1) + excess)) + 5 if over_mp else 12
    _refuse(run, {"type": "product_in", "id": pin, "lines": [{"op": "update", "line_id": line1, "iquantity": over}]},
            409, f"MO 产成品入库超限({over})")
    run.settle(1)
    _expect(_dec(run.cell(q.mo_detail_sql(mo)).split("|")[1]) == Decimal(0), "删 MO 产成品入库后 QualifiedInQty 应归零")
    run.settle(4)  # 弃审删 MO、弃审删临时 BOM
    return f"MO {mo} → 入库 {pin}（2→4 回写、超限 {over} 409 与归零）"


def _test_rej_pin_refuse(run: _Run) -> str | None:
    hit = run.pick(q.rej_pin_pick_sql(), 3)
    if hit is None:
        return None
    doc, lid, qty = int(hit[0]), int(hit[1]), _dec(hit[2])
    _refuse(run, {"type": "product_in", "id": doc, "lines": [{"op": "update", "line_id": lid, "iquantity": float(qty + 1)}]},
            400, "不良品处理单来源产成品入库改数量")
    return f"不良品来源入库 {doc} 改量 400"


def _product_more_body(run: _Run) -> tuple[str, str]:
    notes: list[str] = []
    mo_raw = run.pick(q.mo_nonqc_pick_sql(), 8)
    if mo_raw is not None:
        notes.append(_test_mo_product_in(run, mo_raw))
    plain = run.pick(q.qm04_plain_pick_sql(), 5)
    if plain is not None:
        notes.append(_test_plain_qm04(run, plain))
    merged = run.pick(q.qm04_merged_pick_sql(), 6)
    if merged is not None:
        notes.append(_test_merged_qm04(run, merged))
    rej = _test_rej_pin_refuse(run)
    if rej:
        notes.append(rej)
    if not notes:
        raise _NotApplicable("账套挑不到可用的免检自制存货或 QM04 产品检验单")
    return "PASS", "；".join(notes)


def _set_opt(env: Env, spec: CaseSpec, sys_id: str, name: str, value: str) -> None:
    if fu.rowcount(env, spec, q.acc_opt_set_sql(sys_id, name, value)) != 1:
        raise fu.Fail(f"翻转 {sys_id}.{name} 为 {value!r} 未命中 1 行")


def _restore_opt(env: Env, spec: CaseSpec, sys_id: str, name: str, old: str) -> fu.Undo:
    def _undo() -> str:
        n = fu.rowcount(env, spec, q.acc_opt_set_sql(sys_id, name, old))
        return "" if n == 1 else f"还原 {sys_id}.{name}={old!r} 影响 {n} 行"
    return _undo


def _so_head(env: Env, parts: list[str]) -> dict:
    wh, _inv, cus, dep, rd, st = parts[:6]
    head = {"cwhcode": wh, "ccuscode": cus, "cdepcode": dep, "ddate": env.today, "cmemo": "ST-SO-WH"}
    if rd:
        head["crdcode"] = rd
    if st:
        head["cstcode"] = st
    return head


def _so_wh_steps(env: Env, spec: CaseSpec, parts: list[str], made: list[int]) -> tuple[str, str]:
    wh, inv, other = parts[0], parts[1], parts[6]
    res = fu.ok(env, _CREATE, {"type": "sale_out", "head": _so_head(env, parts),
                               "lines": [{"cinvcode": inv, "iquantity": 2}]}, "建无来源销售出库")
    doc = int(res.get("id") or 0)
    if doc <= 0:
        raise fu.Fail("无来源销售出库未返回 id")
    made.append(doc)
    fu.refused(env, _UPD, {"type": "sale_out", "id": doc, "head": {"cWhCode": other}},
               (409, "state_mismatch", "不能修改销售出库单的仓库"), "选项关闭换仓库")
    _set_opt(env, spec, "ST", "bCanModifySaleoutWh", "true")
    fu.ok(env, _UPD, {"type": "sale_out", "id": doc, "dry_run": True, "head": {"cWhCode": other}}, "选项打开预演换仓库")
    fu.ok(env, _UPD, {"type": "sale_out", "id": doc, "head": {"cWhCode": other}}, "选项打开换仓库")
    got = fu.row(env, spec, so_sql.head_sql(str(doc)))
    if len(got) != 5 or got[4].lower() != other.lower():
        raise fu.Fail(f"换仓库后 cWhCode 应为 {other}，实际 {got}")
    fu.ok(env, _DELETE, {"type": "sale_out", "id": doc}, "删无来源销售出库")
    made.clear()
    return "PASS", f"无来源销售出库 {doc}（{wh}→{other}）：bCanModifySaleoutWh 关闭 409、打开预演与 200 通过，选项已还原"


def sale_out_nosrc_wh_flip(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    """在快照窗口内临时翻转选项，验证来源库存销售出库单换仓库在 ST.bCanModifySaleoutWh 关(409)/开(200)两种状态。"""
    gate = fu.row(env, spec, so_sql.gate_sql())
    if len(gate) < 3:
        return "N/A", f"读不到销售/库存选项：{gate}"
    raw = fu.row(env, spec, so_sql.pick_sql())
    if len(raw) < 7 or not raw[6]:
        return "N/A", "账套缺少两个不管货位的仓库或可用量 >= 3 的普通可销售存货"
    parts = [safe_lot(p) if p else "" for p in raw[:7]]
    old_sa, old_creat, old_wh = gate[0], gate[1], gate[2]
    made: list[int] = []

    def _drop_doc() -> str:
        if not made:
            return ""
        status, payload = fu.send(env, _DELETE, {"type": "sale_out", "id": made[0]})
        return "" if status in (200, 404) else "删除销售出库单失败：" + fu.brief(status, payload)

    undos: list[tuple[str, fu.Undo]] = [("删无来源销售出库", _drop_doc)]
    undos.append(("还原 ST.bCanModifySaleoutWh", _restore_opt(env, spec, "ST", "bCanModifySaleoutWh", old_wh)))
    if old_creat.lower() in ("1", "true"):
        undos.append(("还原 ST.bSAcreat", _restore_opt(env, spec, "ST", "bSAcreat", old_creat)))
    if old_sa:
        undos.append(("还原 SA.dSaleStartDate", _restore_opt(env, spec, "SA", "dSaleStartDate", old_sa)))

    def _body() -> tuple[str, str]:
        if old_sa:
            _set_opt(env, spec, "SA", "dSaleStartDate", "")
        if old_creat.lower() in ("1", "true"):
            _set_opt(env, spec, "ST", "bSAcreat", "False")
        _set_opt(env, spec, "ST", "bCanModifySaleoutWh", "false")
        return _so_wh_steps(env, spec, parts, made)

    return fu.with_restore(_body, tuple(undos))


def stock_free_and_swap(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _stock_free_body)


def product_in_update_more(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _product_more_body)


STOCK_FREE_EDIT_OPS = {
    "stock_free_and_swap": stock_free_and_swap,
    "product_in_update_more": product_in_update_more,
    "sale_out_nosrc_wh_flip": sale_out_nosrc_wh_flip,
}


def stock_free_edit_cases() -> list[CaseSpec]:
    return [
        CaseSpec(
            CASE_STOCK_FREE,
            "库存修改扩展：无来源材料出库自由修改、未审核红字采购入库修改、其他入库原位换存货与拒绝项",
            (), (Step("custom", sql_name="stock_free_and_swap", id_from="none"),),
            True, optional=True,
            tags=frozenset(("new:material_out", "w:material_out", "new:purchase_in", "w:purchase_in",
                            "new:other_in", "w:other_in", "new:position_adjust", "w:position_adjust", "stock")),
            routes=(_CREATE, _UPD, _DELETE),
        ),
        CaseSpec(
            CASE_PRODUCT_MORE,
            "产成品入库修改扩展：生产订单与检验单/合并检验预演、加量、超限 409，核对累计数回写与删除归零",
            (), (Step("custom", sql_name="product_in_update_more", id_from="none"),),
            True, optional=True,
            tags=frozenset(("new:bom", "w:bom", "new:production_order", "w:production_order", "w:qm_product_check",
                            "new:product_in", "w:product_in", "stock")),
            routes=(_CREATE, _GEN, _UPD, _VERIFY, _DELETE),
        ),
        CaseSpec(
            CASE_SO_WH_FLIP,
            "来源库存销售出库单换仓库选项翻转：bCanModifySaleoutWh 关闭 409、打开预演与 200，还原选项",
            (), (Step("custom", sql_name="sale_out_nosrc_wh_flip", id_from="none"),),
            True, optional=True, exclusive=True,
            tags=frozenset(("new:sale_out", "w:sale_out", "stock")),
            routes=(_CREATE, _UPD, _DELETE),
        ),
    ]
