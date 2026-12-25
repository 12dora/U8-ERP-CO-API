"""销售发票退货行关联红字销售出库行（sale-invoice-red-out-link，905 演练用例）。

复现并验证生产缺陷修复：U8 客户端「参照原发货单生成退货单」会把原蓝字出库行 AutoID 抄进退货行
DispatchLists.isaleoutid（本桥 SaleReturnLine 会清掉它，因此本用例生成退货单后用 pin_client_out_sql
把该列写回原蓝字出库行，再参照退货单生成红字销售出库），随后逐项核对：
  (a) 蓝红混开销售发票：蓝字行连蓝字出库、退货行连红字出库（非原蓝字出库），红字出库 fSettleQty = -qty，原蓝字出库不变；
  (b) 删除混开发票：蓝字与红字出库 fSettleQty 均回到开票前，原蓝字出库仍不变；
  (c) 独立红字销售发票（source_type=sale_return）：退货行连红字出库、表头 csaleout = 红字出库单号、红字 fSettleQty = -qty、原蓝字出库不变，删除后恢复；
  (e) 旧逻辑错票删除恢复（红字出库仍存在时）：先用新桥开一张混开发票，再用演练账套 SQL 改造成旧逻辑写出的错票状态（退货行指原蓝字出库、cbsaleout NULL、红字 fSettleQty 还原、原蓝字 fSettleQty 扣减），再经桥删除，验证原蓝字出库恢复、红字出库不变、混开蓝字出库归零；
  (d) 删掉红字出库（退货行仍挂着客户端抄来的原蓝字出库行 isaleoutid）后，混开发票与独立红字发票的退货行 isaleoutid / cbsaleout 均为空、不改动原蓝字出库 fSettleQty。
每张发票生单前均回读退货行 DispatchLists.isaleoutid，确认客户端抄来的原蓝字出库行仍在（若被出库生单/删除改动则重钉并记录）。
每张新建销售发票自动经 _Run.send 触发 vouchers/parity（P02）复查。桥未开启 allowMixedReturnInvoices 时记 N/A。
"""

from __future__ import annotations

from dataclasses import dataclass, field
from decimal import Decimal

from co.client.u8co_client import U8CoError
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.invoice_out_link_sql import inv_link_sql, out_settled_sql
from co.e2e.casespec.invoice_red_out_link_sql import (
    disp_out_id_sql,
    out_line_sql,
    out_settled_raw_sql,
    pin_client_out_sql,
    sim_old_inv_row_sql,
    sim_old_orig_out_sql,
    sim_old_red_out_sql,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_blue_red_sql import inv_gone_sql
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dec, _dispatch, _Fail, _guard, _NotApplicable, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import disp_line_sql, safe_lot

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_META = "/v1/meta"
_ORDER = 4
_BLUE_QTY = 2
_RET_QTY = 1


@dataclass(frozen=True)
class _OutRow:
    auto_id: str
    head: int
    code: str
    settled: Decimal
    qty: Decimal


@dataclass
class _Fixture:
    dl_blue: int
    line_blue: str
    blue_out: _OutRow
    ret_dl: int
    ret_line: str
    orig_out: _OutRow
    repinned: list[str] = field(default_factory=list)


def _require_mixed_enabled(env: Env) -> None:
    try:
        meta = env.client.meta()
    except U8CoError as exc:
        raise _Fail(f"读取 meta 失败：{exc.status} {exc.code}") from exc
    features = meta.get("features") if isinstance(meta, dict) else None
    if not isinstance(features, dict) or features.get("sale_invoice_mixed_return") is not True:
        raise _NotApplicable("桥未开启 allowMixedReturnInvoices，跳过红字出库关联混开演练")


def _read_out(run: _Run, dl_line: str, red: bool, label: str) -> _OutRow:
    parts = run.pick(out_line_sql(dl_line, red), 5)
    if parts is None:
        raise _Fail(f"{label}：未查到发货/退货行 {dl_line} 对应的出库行")
    return _OutRow(parts[0], int(parts[1]), parts[2], _dec(parts[3]), _dec(parts[4]))


def _gen_out(run: _Run, dl: int, source_type: str, label: str) -> int:
    body: dict = {"type": "sale_out", "id": dl}
    if source_type:
        body["source_type"] = source_type
    payload = run.ok(_GEN, body, label)
    ids = payload.get("ids") or [payload.get("id")]
    for doc in ids:
        if type(doc) is int and doc > 0:
            run.drop("sale_out", doc)
    doc = payload.get("id")
    if len(ids) != 1 or type(doc) is not int or doc <= 0:
        raise _Fail(f"{label}：期望生成 1 张出库单，实际 {ids}")
    return doc


def _settled(run: _Run, out: _OutRow) -> Decimal:
    return _dec(run.cell(out_settled_sql(out.auto_id)))


def _assert_settled(run: _Run, out: _OutRow, want: Decimal, label: str) -> None:
    got = _settled(run, out)
    if got != want:
        raise _Fail(f"{label}：出库行 {out.auto_id}({out.code}) fSettleQty 应为 {want}，实际 {got}")


def _assert_one_row(run: _Run, query: str, label: str) -> None:
    got = run.cell(query)
    if got != "1":
        raise _Fail(f"{label} 未命中 1 行（实际 {got or '空'}）")


def _ensure_client_out(run: _Run, fx: _Fixture, label: str) -> None:
    got = run.cell(disp_out_id_sql(fx.ret_line))
    if got == fx.orig_out.auto_id:
        return
    msg = f"{label} 前退货行 {fx.ret_line} isaleoutid 变为 {got or 'NULL'}，已重新钉回原蓝字出库行 {fx.orig_out.auto_id}"
    _assert_one_row(run, pin_client_out_sql(fx.ret_line, fx.orig_out.auto_id), f"{label} 重钉退货行 isaleoutid")
    fx.repinned.append(msg)
    add_step = getattr(getattr(run.env, "ctx", None), "add_step", None)
    if callable(add_step):
        add_step(run.spec.name + "-repin", True, msg)
    again = run.cell(disp_out_id_sql(fx.ret_line))
    if again != fx.orig_out.auto_id:
        raise _Fail(f"{label}：重钉后退货行 {fx.ret_line} isaleoutid 仍为 {again or 'NULL'}，期望 {fx.orig_out.auto_id}")


def _assert_row_link(run: _Run, inv: int, dl_line: str, want: tuple[str, str, str, str]) -> None:
    got = run.cell(inv_link_sql(str(inv), dl_line)).split("|")
    if len(got) != 5:
        raise _Fail(f"发票 {inv} 行 {dl_line} 关联回读异常：{got}")
    actual = (got[0], got[1], got[2], got[4])
    if actual != want:
        raise _Fail(f"发票 {inv} 行 {dl_line} 期望 isaleoutid|cbsaleout|csaleout|qty={want}，实际 {actual}")


def _mixed_body(fx: _Fixture) -> dict:
    return {
        "type": "sale_invoice",
        "source_type": "dispatch",
        "sources": [
            {"id": fx.dl_blue, "lines": [{"source_line_id": int(fx.line_blue), "quantity": _BLUE_QTY}]},
            {"id": fx.ret_dl, "lines": [{"source_line_id": int(fx.ret_line), "quantity": -_RET_QTY}]},
        ],
    }


def _red_body(fx: _Fixture) -> dict:
    return {
        "type": "sale_invoice",
        "id": fx.ret_dl,
        "source_type": "sale_return",
        "lines": [{"source_line_id": int(fx.ret_line), "quantity": _RET_QTY}],
    }


def _setup(run: _Run, parts: list[str]) -> tuple[_Fixture, _OutRow]:
    wh = safe_lot(parts[5])
    so = _sale_order(run, parts, _ORDER)
    dl_orig, line_orig = _dispatch(run, so, wh, _BLUE_QTY, "")
    _gen_out(run, dl_orig, "", "生成原蓝字出库单")
    orig_out = _read_out(run, line_orig, False, "读取原蓝字出库行")
    inv_orig = run.made(
        _GEN,
        {"type": "sale_invoice", "id": dl_orig, "lines": [{"source_line_id": int(line_orig), "quantity": _BLUE_QTY}]},
        "生成原蓝字发票",
    )
    run.drop("sale_invoice", inv_orig)
    _assert_settled(run, orig_out, Decimal(_BLUE_QTY), "原蓝字发票开票后")
    dl_blue, line_blue = _dispatch(run, so, wh, _BLUE_QTY, "")
    _gen_out(run, dl_blue, "", "生成新蓝字出库单")
    blue_out = _read_out(run, line_blue, False, "读取新蓝字出库行")
    ret_body = {
        "type": "sale_return",
        "id": dl_orig,
        "head": {"invoiced": True},
        "lines": [{"source_line_id": int(line_orig), "quantity": _RET_QTY}],
    }
    ret_dl = run.made(_GEN, ret_body, "生成已开票退货单")
    run.drop("sale_return", ret_dl)
    run.ok(_VERIFY, {"type": "sale_return", "id": ret_dl, "action": "verify"}, "审核退货单")
    run.unverify("sale_return", ret_dl)
    ret_line = run.cell(disp_line_sql(str(ret_dl)))
    _assert_one_row(run, pin_client_out_sql(ret_line, orig_out.auto_id), f"模拟客户端写退货行 {ret_line} isaleoutid={orig_out.auto_id}")
    _gen_out(run, ret_dl, "sale_return", "生成红字销售出库单")
    red_out = _read_out(run, ret_line, True, "读取红字销售出库行")
    return _Fixture(dl_blue, line_blue, blue_out, ret_dl, ret_line, orig_out), red_out


def _dry_mixed(run: _Run, fx: _Fixture) -> None:
    """预演混开发票：来源映像按单据的实际类型给出（发货单、退货单各一份）。"""
    payload = run.ok(_GEN, {**_mixed_body(fx), "dry_run": True}, "(a) 预演蓝红混开发票")
    docs = [(doc.get("type"), doc.get("id")) for doc in payload.get("docs") or []]
    if docs.count(("dispatch", fx.dl_blue)) != 1 or docs.count(("sale_return", fx.ret_dl)) != 1 or ("dispatch", fx.ret_dl) in docs:
        raise _Fail(f"预演 docs 应有发货单和退货单各一份，实际 {docs}")


def _check_mixed_and_delete(run: _Run, fx: _Fixture, red_out: _OutRow) -> int:
    _ensure_client_out(run, fx, "(a)")
    _dry_mixed(run, fx)
    inv = run.made(_GEN, _mixed_body(fx), "(a) 生成蓝红混开发票")
    run.drop("sale_invoice", inv)
    _assert_row_link(run, inv, fx.line_blue, (fx.blue_out.auto_id, fx.blue_out.code, fx.blue_out.code, f"{_BLUE_QTY:.4f}"))
    _assert_row_link(run, inv, fx.ret_line, (red_out.auto_id, red_out.code, fx.blue_out.code, f"{-_RET_QTY:.4f}"))
    _assert_settled(run, fx.blue_out, Decimal(_BLUE_QTY), "(a) 混开蓝字出库")
    _assert_settled(run, red_out, Decimal(-_RET_QTY), "(a) 混开红字出库")
    _assert_settled(run, fx.orig_out, Decimal(_BLUE_QTY), "(a) 混开原蓝字出库不变")
    run.settle(1)
    if run.cell(inv_gone_sql(str(inv))) != "0":
        raise _Fail(f"(b) 删除混开发票 {inv} 后仍存在")
    _assert_settled(run, fx.blue_out, Decimal(0), "(b) 删混开后蓝字出库恢复")
    _assert_settled(run, red_out, Decimal(0), "(b) 删混开后红字出库恢复")
    _assert_settled(run, fx.orig_out, Decimal(_BLUE_QTY), "(b) 删混开后原蓝字出库不变")
    return inv


def _check_separate_red(run: _Run, fx: _Fixture, red_out: _OutRow) -> int:
    _ensure_client_out(run, fx, "(c)")
    inv = run.made(_GEN, _red_body(fx), "(c) 生成独立红字发票")
    run.drop("sale_invoice", inv)
    _assert_row_link(run, inv, fx.ret_line, (red_out.auto_id, red_out.code, red_out.code, f"{-_RET_QTY:.4f}"))
    _assert_settled(run, red_out, Decimal(-_RET_QTY), "(c) 独立红票红字出库")
    _assert_settled(run, fx.orig_out, Decimal(_BLUE_QTY), "(c) 独立红票原蓝字出库不变")
    run.settle(1)
    if run.cell(inv_gone_sql(str(inv))) != "0":
        raise _Fail(f"(c) 删除独立红字发票 {inv} 后仍存在")
    _assert_settled(run, red_out, Decimal(0), "(c) 删独立红票后红字出库恢复")
    _assert_settled(run, fx.orig_out, Decimal(_BLUE_QTY), "(c) 删独立红票后原蓝字出库不变")
    return inv


def _check_old_logic_repair(run: _Run, fx: _Fixture, red_out: _OutRow) -> int:
    pre_red_raw = run.cell(out_settled_raw_sql(red_out.auto_id))
    pre_red = Decimal(0) if pre_red_raw == "" else _dec(pre_red_raw)
    _ensure_client_out(run, fx, "(e)")
    inv = run.made(_GEN, _mixed_body(fx), "(e) 生成混开发票（待改造成旧逻辑错票）")
    run.drop("sale_invoice", inv)
    _assert_one_row(run, sim_old_inv_row_sql(str(inv), fx.ret_line, fx.orig_out.auto_id), "(e) 模拟错票退货行指原蓝字出库")
    _assert_one_row(run, sim_old_red_out_sql(red_out.auto_id, pre_red_raw), "(e) 模拟错票还原红字出库 fSettleQty")
    _assert_one_row(run, sim_old_orig_out_sql(fx.orig_out.auto_id, str(_RET_QTY)), "(e) 模拟错票扣减原蓝字出库 fSettleQty")
    _assert_row_link(run, inv, fx.ret_line, (fx.orig_out.auto_id, "", fx.blue_out.code, f"{-_RET_QTY:.4f}"))
    _assert_settled(run, red_out, pre_red, "(e) 模拟旧逻辑后红字出库")
    _assert_settled(run, fx.orig_out, Decimal(_BLUE_QTY - _RET_QTY), "(e) 模拟旧逻辑后原蓝字出库")
    run.settle(1)
    if run.cell(inv_gone_sql(str(inv))) != "0":
        raise _Fail(f"(e) 删除旧逻辑错票 {inv} 后仍存在")
    _assert_settled(run, fx.orig_out, Decimal(_BLUE_QTY), "(e) 删旧逻辑错票后原蓝字出库恢复")
    _assert_settled(run, red_out, pre_red, "(e) 删旧逻辑错票后红字出库不变")
    _assert_settled(run, fx.blue_out, Decimal(0), "(e) 删旧逻辑错票后蓝字出库恢复")
    return inv


def _check_without_red_out(run: _Run, fx: _Fixture) -> tuple[int, int]:
    # 删掉红字出库单：退货行仍带着客户端抄来的 orig_out.auto_id，但已无红字出库行。
    run.settle(1)
    _ensure_client_out(run, fx, "(d1)")
    inv_mix = run.made(_GEN, _mixed_body(fx), "(d1) 无红字出库生成混开发票")
    run.drop("sale_invoice", inv_mix)
    _assert_row_link(run, inv_mix, fx.ret_line, ("", "", fx.blue_out.code, f"{-_RET_QTY:.4f}"))
    _assert_settled(run, fx.blue_out, Decimal(_BLUE_QTY), "(d1) 无红字出库混开蓝字出库")
    _assert_settled(run, fx.orig_out, Decimal(_BLUE_QTY), "(d1) 无红字出库混开原蓝字出库不变")
    run.settle(1)
    _assert_settled(run, fx.blue_out, Decimal(0), "(d1) 删混开后蓝字出库恢复")
    _ensure_client_out(run, fx, "(d2)")
    inv_red = run.made(_GEN, _red_body(fx), "(d2) 无红字出库生成独立红字发票")
    run.drop("sale_invoice", inv_red)
    _assert_row_link(run, inv_red, fx.ret_line, ("", "", "", f"{-_RET_QTY:.4f}"))
    _assert_settled(run, fx.orig_out, Decimal(_BLUE_QTY), "(d2) 无红字出库独立红票原蓝字出库不变")
    run.settle(1)
    return inv_mix, inv_red


def _run_body(run: _Run) -> tuple[str, str]:
    _require_mixed_enabled(run.env)
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", "账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货"
    fx, red_out = _setup(run, parts)
    inv_mix = _check_mixed_and_delete(run, fx, red_out)
    inv_red = _check_separate_red(run, fx, red_out)
    inv_old = _check_old_logic_repair(run, fx, red_out)
    no_mix, no_red = _check_without_red_out(run, fx)
    repin = f"；重钉 {len(fx.repinned)} 次（{'；'.join(fx.repinned)}）" if fx.repinned else ""
    return "PASS", (
        f"退货单 {fx.ret_dl}(isaleoutid←原出库 {fx.orig_out.auto_id}) + 红字出库 {red_out.code}："
        f"(a)(b)混开 {inv_mix} 连红字出库并删后恢复；(c)独立红票 {inv_red} 连红字出库并删后恢复；"
        f"(e)旧逻辑错票 {inv_old} 删后原出库 {fx.orig_out.code} 恢复为 {_BLUE_QTY}；"
        f"(d)无红字出库混开 {no_mix}/红票 {no_red} 均清空 isaleoutid 且原出库 fSettleQty 恒为 {_BLUE_QTY}{repin}"
    )


def sale_invoice_red_out_link(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _run_body)


INVOICE_RED_OUT_LINK_OPS = {"sale_invoice_red_out_link": sale_invoice_red_out_link}
_TAGS = _SALE_TAGS | frozenset(("new:sale_return", "new:sale_out", "new:sale_invoice", "w:sale_return", "w:sale_out", "w:sale_invoice", "stock"))
_ROUTES = (_META, _CREATE, _VERIFY, _GEN, _DELETE)


def invoice_red_out_link_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_invoice_red_out_link", id_from="none")
    title = (
        "退货行销售发票关联红字销售出库（模拟客户端退货单抄原蓝字 isaleoutid）："
        "混开发票与独立红票均连红字出库、原出库不变、删除双恢复，旧逻辑错票删后恢复原出库，无红字出库时清空关联"
    )
    return [CaseSpec("sale-invoice-red-out-link", title, (), (step,), True, optional=True, tags=_TAGS, routes=_ROUTES)]
