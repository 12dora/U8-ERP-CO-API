"""序列号用例（stock-serials-gen、stock-serials-update）共用的账套准备、备货、核对和步骤执行。

临时打开库存选项「启用序列号管理」和两个仓库的序列号管理，按模板新建序列号管理的存货，跑完写回。
步骤用 _NotApplicable 表示账套没有对应的数据或模块：该步骤略过并写进结果说明，其余步骤照跑。
"""

from __future__ import annotations

import secrets
from collections.abc import Callable
from copy import copy
from datetime import date, timedelta

from co.e2e.account_values import tax_rate
from co.e2e.casespec import stock_serials_gen_sql as q
from co.e2e.casespec.made_inv import Made, made_inventory
from co.e2e.casespec.made_inv_sql import shelf_made_pick_sql
from co.e2e.casespec.stock_more import _with_havepo
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable, _Run
from co.e2e.casespec.stock_serials_sql import sn_states_sql

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_LOAD = "/v1/vouchers/load"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_KINDS = {"purchase_in": "01", "other_in": "08", "other_out": "09", "product_in": "10", "material_out": "11", "transfer": "12", "sale_out": "32"}
_FLAGS = {"bSerial": 1, "bPurchase": 1, "bSelf": 1, "bComsume": 1, "bSale": 1, "bProductBill": 1, "bPropertyCheck": 0,
          "bInvBatch": 0, "bInvQuality": 0}
# 库存选项「审核时改现存量」打开时单据保存后是待入库 / 待出库，关闭时直接在库 / 出库（销售出库为 9）。
_IN, _STOCK, _OUT, _GONE = "12", "2", "349", "49"


def _plain(value: object) -> str:
    """主键等数值列去掉小数部分的 0，其他原样。"""
    text = str(value or "").strip()
    whole, _, tail = text.partition(".")
    return whole if whole.isdigit() and not tail.strip("0") else text


class _Site:
    def __init__(self, run: _Run, wh: str, inv: str, purchase: list[str]) -> None:
        self.run, self.wh, self.inv = run, wh, inv
        self.ven, self.dep, self.ptype = purchase
        parts = run.pick(q.site_sql(wh), 3)
        if parts is None:
            raise _NotApplicable("账套没有末级的入库、出库类别")
        self.wh2, self.rd_in, self.rd_out = parts
        self.prefix = "E2ESG-" + secrets.token_hex(4).upper()
        self.count = 0
        self.stock: list[str] = []
        # 按同一模板再建一个序列号管理的存货：参数是要另改的标志，返回编码（serials_site 填）。
        self.variant: Callable[[dict[str, int]], str]

    def fresh(self, count: int) -> list[str]:
        self.count += count
        return [f"{self.prefix}-{n:03d}" for n in range(self.count - count + 1, self.count + 1)]

    def stock_rows(self) -> list[tuple[list[str], dict]]:
        """备货单的各行：序列号和行上的其他字段。"""
        return [(self.stock, {})]

    def twin(self, flags: dict[str, int]) -> _Site:
        """另一个序列号存货的同一套准备，备货为空。"""
        other = copy(self)
        other.inv, other.stock = self.variant(flags), []
        other.prefix = "E2ESG-" + secrets.token_hex(4).upper()
        return other

    def serial_states(self) -> str:
        """本用例全部序列号的状态，原样文本。"""
        return self.run.cell(sn_states_sql(self.inv, self.prefix))

    def states(self, serials: list[str], allowed: str, what: str) -> None:
        """allowed 为空表示应没有状态行，否则每个序列号的状态是其中一个。"""
        cell = self.serial_states()
        have = dict(part.rsplit(":", 1) for part in cell.split(",") if part)
        got = [have.get(sn, "") for sn in serials]
        if any((one not in allowed or not one) if allowed else one for one in got):
            raise _Fail(f"{what}：序列号状态应为 {list(allowed)}，实为 {got}")

    def saved(self, kind: str, body: dict, serials: list[str], what: str, route: str = _GEN) -> int:
        """新建或生单，核对每件的明细和读取接口返回的 serials。"""
        run = self.run
        doc = run.made(route, {"type": kind, **body}, what)
        run.drop(kind, doc)
        want = ",".join(serials)
        if (got := run.cell(q.detail_sql(_KINDS[kind], doc))) != want:
            raise _Fail(f"{what}：序列号明细应为 {want}，实为 {got}")
        lines = run.ok(_LOAD, {"type": kind, "id": doc}, "读取" + kind).get("lines") or []
        if (read := [item.get("sn") for line in lines for item in line.get("serials") or []]) != serials:
            raise _Fail(f"{what}：读取的 serials 应为 {serials}，实为 {read}")
        return doc

    def by_line(self, kind: str, docs: list[int], *keys: str) -> dict[tuple[str, ...], list[str]]:
        """各单据每行的序列号，按行上的 keys 字段区分。"""
        found: dict[tuple[str, ...], list[str]] = {}
        for doc in docs:
            for line in self.run.ok(_LOAD, {"type": kind, "id": doc}, "读取" + kind).get("lines") or []:
                low = {key.lower(): value for key, value in line.items()}
                found[tuple(_plain(low.get(key)) for key in keys)] = sorted(item["sn"] for item in line.get("serials") or [])
        return found

    def audited(self, kind: str, doc: int) -> None:
        self.run.ok(_VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核" + kind)
        self.run.unverify(kind, doc)

    def undo(self, count: int, serials: list[str], allowed: str, what: str) -> None:
        self.run.settle(count)
        self.states(serials, allowed, what)


def _purchase_order(site: _Site, qty: int) -> int:
    run = site.run
    head = {"cvencode": site.ven, "cdepcode": site.dep, "cptcode": site.ptype, "dpodate": run.env.today, "cmemo": "CO桥序列号回归"}
    line = {"cinvcode": site.inv, "iquantity": qty, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)}
    order = run.made(_CREATE, {"type": "purchase_order", "head": head, "lines": [line]}, "新建采购订单")
    run.drop("purchase_order", order)
    site.audited("purchase_order", order)
    return order


def _order(site: _Site, inv: str, components: list[dict]) -> int:
    """自建并审核一张非标准生产订单；账套没有设工作日历时略过（生产模块没有启用）。"""
    run = site.run
    due = (date.fromisoformat(run.env.today) + timedelta(days=2)).isoformat()
    line = {"mo_class": 2, "inv_code": inv, "qty": 10, "start_date": run.env.today, "due_date": due, "dept_code": site.dep}
    if components:
        line["components"] = components
    status, payload = run.send(_CREATE, {"type": "production_order", "head": {"remark": "CO桥序列号回归"}, "lines": [line]})
    if status == 409 and "工作日历" in str(payload.get("message")):
        raise _NotApplicable("账套没有工作日历，不能建生产订单")
    order = int(payload.get("id") or 0)
    if status != 200 or not order:
        raise _Fail(f"新建生产订单：{status} {payload.get('message')}"[:240])
    run.drop("production_order", order)
    site.audited("production_order", order)
    return order


def _row(line: str, serials: list[str]) -> dict:
    return {"source_line_id": int(line), "quantity": len(serials), "serials": serials}


def customer(run: _Run) -> list[str]:
    """客户、销售类型、部门、业务员。"""
    parts = run.pick(q.customer_sql(), 4)
    if parts is None:
        raise _NotApplicable("账套没有普通销售订单")
    return parts


def stock_in(site: _Site, wh: str, rows: list[tuple[list[str], dict]]) -> int:
    """其他入库并审核：每行一批序列号和行上的其他字段。"""
    run = site.run
    head = {"cWhCode": wh, "cRdCode": site.rd_in, "cDepCode": site.dep, "dDate": run.env.today}
    lines = [{"cInvCode": site.inv, "iQuantity": len(sns), "iUnitCost": 1, "serials": sns, **more} for sns, more in rows]
    doc = run.made(_CREATE, {"type": "other_in", "head": head, "lines": lines}, "其他入库备货")
    run.drop("other_in", doc)
    site.audited("other_in", doc)
    return doc


Steps = tuple[tuple[str, Callable[[_Site], None]], ...]


def run_steps(site: _Site, steps: Steps) -> tuple[str, str]:
    """备货 3 件后逐步执行，每步之后清掉该步的单据并核对备货仍在库。说明先写略过了哪些步骤。"""
    run = site.run
    site.stock = site.fresh(3)
    stock_in(site, site.wh, site.stock_rows())
    base = len(run.undo)
    done, skipped = [], []
    for label, step in steps:
        try:
            step(site)
            done.append(label)
        except _NotApplicable as exc:
            skipped.append(f"{label}（{str(exc)[:40]}）")
        run.settle(len(run.undo) - base)
        site.states(site.stock, _STOCK, "清理后（" + label + "）")
    run.settle(base)
    return "PASS", f"略过 {len(skipped)} 步{'：' if skipped else ''}{'、'.join(skipped)}；已做 {len(done)} 步：{'、'.join(done)}"


def _put_back(run: _Run, restore: list[tuple[str, str]]) -> list[str]:
    """先删掉单据，再逐项写回选项；一项写不回不影响其余各项。返回失败说明。"""
    failed = []
    try:
        if left := run.cleanup():
            failed.append("清理失败：" + left)
    except Exception as exc:
        failed.append("清理失败：" + str(exc))
    for what, query in restore:
        try:
            wrote = run.cell(query) == "1"
        except Exception:
            wrote = False
        if not wrote:
            failed.append(what + "没能写回原值")
    return failed


def _with_serials(run: _Run, whs: list[str], body: Callable[[], tuple[str, str]]) -> tuple[str, str]:
    """临时打开序列号管理的账套选项和仓库标志，跑完写回（写回失败记 FAIL，留给快照还原）。"""
    option = run.cell(q.sn_option_sql())
    if not option:
        raise _NotApplicable("账套没有库存选项「启用序列号管理」")
    # 写回用的 SQL 在改动之前生成：原值不认识时 ValueError，什么也不改。
    restore = [(f"仓库 {wh} 的序列号管理", q.set_wh_flag_sql(wh, run.cell(q.wh_flag_sql(wh)))) for wh in whs]
    restore.append(("库存选项「启用序列号管理」", q.set_sn_option_sql(option)))
    result, failed = ("FAIL", ""), []
    try:
        for query in (q.set_sn_option_sql("True"), *(q.set_wh_flag_sql(wh, "1") for wh in whs)):
            if run.cell(query) != "1":
                raise _Fail("没能打开序列号管理的选项")
        result = body()
    except (_Fail, KeyError, RuntimeError, ValueError) as exc:
        failed.append(str(exc))
    finally:
        failed += _put_back(run, restore)
    if failed:
        raise _Fail("；".join(failed))
    return result


def serials_site(run: _Run, made: Made, steps: Steps) -> tuple[str, str]:
    """建好存货、打开选项后执行 steps，跑完写回。"""
    parts = run.pick(shelf_made_pick_sql(), 5)
    if parts is None:
        return "N/A", "账套挑不到外购简单存货作模板"
    wh, template, *purchase = parts

    def variant(flags: dict[str, int]) -> str:
        return made_inventory(run, made, template, "9198", {**_FLAGS, **flags})

    site = _Site(run, wh, variant({}), purchase)
    site.variant = variant
    whs = [wh] + ([site.wh2] if site.wh2 else [])
    return _with_havepo(run, lambda: _with_serials(run, whs, lambda: run_steps(site, steps)))
