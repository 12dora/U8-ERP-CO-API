"""采购手工结算的外币用例（vouchers/create，type=purchase_settle）。全程自建自删，只在可造数的通道跑。

同一组入库行、发票行先由 U8 自动结算（vouchers/generate，对照样本），删除后手工结算，逐列比对结算单、结算行、入库单、
发票、存货、ST_RdRecords_bak（主键、单号、时间戳除外）。一次结清和分两次结清都比；删除结算单后两种方式留下的结果相同。
purchase-settle-manual-foreign：按乘法折算的外币，发票汇率与入库汇率相同、不同，普通发票。
purchase-settle-manual-foreign-divide：按除法折算（bcal=0）的外币：现建币种，单据按乘法建好后改成除法口径，结算完改回，币种删除。
purchase-settle-manual-foreign-booked：入库行已记账（测试账套上直接写 cbAccounter），结算不改入库金额，差额留在结算行。
purchase-settle-offset-foreign：红蓝入库对冲、红蓝发票对冲、入库与发票配对，两边汇率不同或币种不同（同 U8 自动结算，只按
供应商和存货匹配），删除后还原。要「普通业务必有订单」打开（外币入库参照订单生成），否则记 N/A。
步骤 kind 为 "custom"，sql_name 是操作名（PU_SETTLE_FX_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable
from contextlib import contextmanager
from dataclasses import dataclass
from decimal import ROUND_HALF_UP, Decimal

from co.e2e.account_values import tax_rate
from co.e2e.casespec import pu_settle_foreign_sql as fq
from co.e2e.casespec import pu_settle_manual_sql as q
from co.e2e.casespec.arc_gl_sql import currency_free
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_receipt_edit_sql import foreign_currency_sql
from co.e2e.casespec.pu_settle_manual import (
    KIND,
    _expect,
    _gen_body,
    _invoice_doc,
    _line_id,
    _order,
    _pair_ins,
    _seed,
    _Seed,
    _settle,
)
from co.e2e.casespec.stock_plus import _dec, _guard, _NotApplicable, _Run

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_ARC_CREATE = "/v1/archives/create"
_ARC_DELETE = "/v1/archives/delete"
_QTY = 3
# 主键、单号和时间戳：两次结算之间本来就不同。
_SKIP = {("sv", "psvid"), ("sv", "csvcode"), ("svs", "id"), ("svs", "psvid")}
_STAMPS = ("ufts", "pubufts", "psufts", "psdufts", "rowufts")
# 分两次结清时按合计比对的结算行列。
# 尾差时两种结算方式可能不同的入库行列。
_CENT_COLUMNS = ("iunitcost", "isum", "itaxprice", "iorimoney", "iorisum", "ioritaxprice", "ioricost", "ioritaxcost")
_SUMS = ("isvquantity", "isvnum", "isvprice", "isvaprice", "itax", "isum")
_DOCS = ("rd", "rdh", "bs", "bh", "bak")
# 结算改写、删除结算单应当还原的列。U8 的删除另在 ST_RdRecords_bak 留一行备份，并把几个空列写成 0。
_RESTORED = {
    "rd": ("isquantity", "dsdate", "imoney", "iprice", "iunitcost", "iaprice", "facost", "isum", "itaxprice",
           "ioricost", "ioritaxcost", "iorimoney", "iorisum", "ioritaxprice"),
    "bs": ("dsdate",),
    "bh": ("dsdate",),
}


@dataclass(frozen=True)
class _Variant:
    label: str
    rate: float
    inv_rate: float
    bill_type: str = "01"
    booked: bool = False
    divide: bool = False
    price: float = 100  # 原币无税单价；缺省值使发票行的本币单价整除


Snap = dict[tuple[str, str, str], str]


def _snap(run: _Run, ids: dict, psvids: list[int] | None = None) -> Snap:
    found: Snap = {}
    for cell in run.cells(fq.snapshot_sql(ids, psvids or [])):
        tag, row, column, value = cell.split("|", 3)
        column = column.lower()
        if column in _STAMPS or (tag, column) in _SKIP:
            continue
        # 整行结清时 U8 手工结算的回写过程把没有材料费的行写成空，自动结算写 0。
        if column == "ismaterialfee" and _dec(value) == 0:
            continue
        found[(tag, row, column)] = value
    _expect(any(key[0] == "rd" for key in found), "快照里没有入库行")
    return found


def _diff(want: Snap, got: Snap, tags: tuple[str, ...] = ()) -> str:
    keys = sorted(key for key in want.keys() | got.keys() if not tags or key[0] in tags)
    bad = [f"{t}[{r}].{c} {want.get((t, r, c))} != {got.get((t, r, c))}" for t, r, c in keys
           if want.get((t, r, c)) != got.get((t, r, c))]
    return "；".join(bad[:6])


def _same(want: Snap, got: Snap, what: str, tags: tuple[str, ...] = ()) -> None:
    bad = _diff(want, got, tags)
    _expect(not bad, f"{what}：{bad}"[:240])


def _restored(before: Snap, after: Snap, what: str) -> None:
    """删除结算单后数量、金额、结算日期回到结算前（空与 0 同义）。"""
    keys = {key for key in before.keys() | after.keys() if key[2] in _RESTORED.get(key[0], ())}
    bad = [f"{t}[{r}].{c} {before.get((t, r, c))} != {after.get((t, r, c))}" for t, r, c in sorted(keys)
           if before.get((t, r, c), "0") != after.get((t, r, c), "0") and not _zero(before, after, (t, r, c))]
    _expect(not bad, f"{what}删除后没有还原：{'；'.join(bad[:6])}"[:240])


def _zero(before: Snap, after: Snap, key: tuple[str, str, str]) -> bool:
    values = (before.get(key, "0"), after.get(key, "0"))
    return all(not key[2].startswith("d") and _dec(value) == 0 for value in values)


def _total(snap: Snap, column: str) -> Decimal:
    return sum((_dec(value) for (tag, _row, name), value in snap.items() if tag == "svs" and name == column), Decimal(0))


# ---- 自建单据 ----


def _chain(run: _Run, seed: _Seed, currency: str, one: _Variant) -> dict:
    """外币订单 → 审核 → 参照生成采购入库 → 审核 → 参照生成发票（汇率可改）→ 采购复核。"""
    tax = tax_rate(run.env.bag)
    head = {"cexch_name": currency, "nflat": one.rate}
    po, po_line = _order(run, seed, _QTY, head, {"iUnitPrice": one.price, "iPerTaxRate": tax})
    pin = run.made(_GEN, _gen_body("purchase_in", po, po_line, _QTY, {"cWhCode": seed.wh}), "参照外币订单生成采购入库")
    run.drop("purchase_in", pin)
    run.ok(_VERIFY, {"type": "purchase_in", "id": pin, "action": "verify"}, "审核采购入库单")
    run.unverify("purchase_in", pin)
    rd = _line_id(run.cell(q.rd_line_sql(pin)), "入库行")
    bill = {"cPBVBillType": one.bill_type, "cexchrate": one.inv_rate}
    pbv, bs = _invoice_doc(run, pin, rd, _QTY, bill)
    return {"pin": pin, "rd": rd, "pbv": pbv, "bs": bs}


@contextmanager
def _divided(run: _Run, ids: dict, currency: str, one: _Variant):
    """接口不新建按除法折算的单据：测试账套上把建好的乘法单据改成除法口径（汇率取倒数，金额不变），结束时改回。"""
    if not one.divide:
        yield
        return
    run.cell(fq.divide_sql(ids, currency, (1 / one.rate, 1 / one.inv_rate), False))
    try:
        yield
    finally:
        run.cell(fq.divide_sql(ids, currency, (one.rate, one.inv_rate), True))


@contextmanager
def _booked(run: _Run, line: int, on: bool):
    if on:
        _expect(run.cell(fq.booked_sql(line, True)) == "1", "入库行标记记账失败")
    try:
        yield
    finally:
        if on:
            run.cell(fq.booked_sql(line, False))


# ---- 与自动结算比对 ----


def _auto(run: _Run, ids: dict) -> tuple[Snap, Snap]:
    """U8 自动结算的结果和删除之后的结果。"""
    body = {"type": KIND, "source_type": "purchase_invoice", "id": ids["pbv"], "head": {"settle_date": run.env.today}}
    psvid = run.made(_GEN, body, "自动结算")
    run.drop(KIND, psvid)
    done = _snap(run, ids, [psvid])
    run.settle(1)
    return done, _snap(run, ids)


def _manual(run: _Run, ids: dict, parts: tuple[int, ...]) -> tuple[Snap, Snap]:
    """按 parts 的数量依次手工结算，返回结清时和全部删除之后的结果。"""
    psvids = [_settle(run, [{"in_line_id": ids["rd"], "invoice_line_id": ids["bs"], "quantity": qty}]) for qty in parts]
    done = _snap(run, ids, psvids)
    run.settle(len(psvids))
    return done, _snap(run, ids)


def _compare(run: _Run, ids: dict, label: str) -> Snap:
    fresh = _snap(run, ids)
    _auto(run, ids)  # U8 删除结算后把几个空列写成 0：先走一轮，对照和手工结算从同样的起点开始
    base = _snap(run, ids)
    auto, auto_left = _auto(run, ids)
    whole, whole_left = _manual(run, ids, (_QTY,))
    _same(auto, whole, label + " 一次结清与自动结算不同")
    _same(auto_left, whole_left, label + " 删除后与自动结算删除后不同")
    _same(base, whole_left, label + " 删除后没有还原", _DOCS)
    _restored(fresh, whole_left, label)
    split, split_left = _manual(run, ids, (1, _QTY - 1))
    _same(auto, split, label + " 分两次结清与自动结算不同", _DOCS)
    for column in _SUMS:
        want, got = _total(auto, column), _total(split, column)
        _expect(want == got, f"{label} 分两次结清的结算行合计 {column} {got} != {want}")
    _same(auto_left, split_left, label + " 分两次结清删除后不同", _DOCS)
    return auto


def _variants(run: _Run, seed: _Seed, currency: str, variants: tuple[_Variant, ...]) -> str:
    notes = []
    for one in variants:
        mark = len(run.undo)
        ids = _chain(run, seed, currency, one)
        with _divided(run, ids, currency, one), _booked(run, ids["rd"], one.booked):
            before = _snap(run, ids)
            auto = _compare(run, ids, one.label)
        if one.booked:
            _expect_booked(before, auto, one)
        notes.append(f"{one.label}（结算额 {_total(auto, 'isvprice'):f}）")
        run.settle(len(run.undo) - mark)
    return "、".join(notes)


def _expect_booked(before: Snap, auto: Snap, one: _Variant) -> None:
    for column in ("iprice", "iunitcost", "iaprice", "facost", "iorimoney", "iorisum", "ioricost"):
        key = ("rd", "1", column)
        _expect(before.get(key) == auto.get(key), f"已记账入库行的 {column} 被改写：{before.get(key)} → {auto.get(key)}")
    _expect(one.rate == one.inv_rate or _total(auto, "isvprice") != _total(auto, "isvaprice"), "结算行没有记下差额")


def _unit_price(run: _Run, amount: Decimal, qty: int) -> Decimal:
    """amount / qty 按账套存货单价小数位舍入；选项没有或不在 0 到 10 之间按 6 位。"""
    text = run.cell(fq.price_digits_sql())
    digits = int(text) if text.isdigit() and int(text) <= 10 else 6
    return (amount / qty).quantize(Decimal(1).scaleb(-digits), ROUND_HALF_UP)


def _cents(run: _Run, seed: _Seed, currency: str) -> None:
    """发票行金额除以数量不等于发票单价时：自动结算把发票单价写进入库行，U8 手工结算界面写平均单价（金额 / 数量），
    外币入库行的税额、价税合计随单价重算。差异只在入库行的这几列。"""
    ids = _chain(run, seed, currency, _Variant("尾差", 6.7069, 6.7069, price=1.01))
    _auto(run, ids)
    auto, auto_left = _auto(run, ids)
    whole, whole_left = _manual(run, ids, (_QTY,))
    moved = {(tag, column) for tag, row, column in auto.keys() | whole.keys()
             if auto.get((tag, row, column)) != whole.get((tag, row, column))}
    extra = sorted(moved - {("rd", column) for column in _CENT_COLUMNS})
    _expect(not extra, f"尾差：手工结算与自动结算在这些列上也不同：{extra}"[:240])
    price, unit = _dec(whole[("rd", "1", "iprice")]), _dec(whole[("rd", "1", "iunitcost")])
    want = _unit_price(run, price, _QTY)
    _expect(unit == want, f"尾差：入库单价 {unit} 应为金额 {price} 的平均单价 {want}")
    _same(auto_left, whole_left, "尾差：删除后与自动结算删除后不同")


def _foreign(run: _Run) -> tuple[_Seed, str]:
    seed = _seed(run)
    currency = run.cell(foreign_currency_sql())
    if not currency:
        raise _NotApplicable("账套里没有按乘法折算的外币")
    return seed, currency


def _multiply_body(run: _Run) -> tuple[str, str]:
    seed, currency = _foreign(run)
    variants = (_Variant("同汇率", 6.7069, 6.7069), _Variant("异汇率", 6.7069, 7.2113),
                _Variant("普通发票", 6.7069, 6.75, "02"))
    note = _variants(run, seed, currency, variants)
    _cents(run, seed, currency)
    return "PASS", f"与自动结算逐列一致：{note}；尾差只改入库行单价和税额"


def _divide_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    picked = run.pick(currency_free(), 2)
    if picked is None:
        raise _NotApplicable("测试账套里挑不到空闲的币种名称和符号")
    name, symbol = picked
    fields = {"code": symbol, "caltype": 1, "precision": 2}
    run.ok(_ARC_CREATE, {"archive": "currency", "code": name, "fields": fields}, "新增币种")
    run.undo.append((_ARC_DELETE, {"archive": "currency", "code": name}, "删除币种"))
    variants = (_Variant("同汇率", 8, 8, divide=True), _Variant("异汇率", 8, 6.25, divide=True))
    return "PASS", "与自动结算逐列一致：" + _variants(run, seed, name, variants)


def _booked_body(run: _Run) -> tuple[str, str]:
    seed, currency = _foreign(run)
    variants = (_Variant("已记账异汇率", 6.7069, 7.2113, booked=True),)
    return "PASS", "与自动结算逐列一致：" + _variants(run, seed, currency, variants)


# ---- 红蓝对冲、跨币种配对 ----


def _sides(run: _Run, seed: _Seed, head: dict | None, inv_rate: float | None) -> tuple[dict, dict]:
    """蓝字、红字入库各 1 个和各自的发票；返回两侧的主键。"""
    blue, blue_rd, red, red_rd = _pair_ins(run, seed, head)
    bill = {} if inv_rate is None else {"cexchrate": inv_rate}
    sides = []
    for pin, rd in ((blue, blue_rd), (red, red_rd)):
        pbv, bs = _invoice_doc(run, pin, rd, 1, bill)
        sides.append({"pin": pin, "rd": rd, "pbv": pbv, "bs": bs})
    return sides[0], sides[1]


def _cycle(run: _Run, lines: list[dict], sides: tuple[dict, dict], label: str) -> Snap:
    """结算 → 读两侧 → 删除 → 两侧还原。返回结清时第一侧的快照。"""
    before = [_snap(run, side) for side in sides]
    psvid = _settle(run, lines)
    done = _snap(run, sides[0], [psvid])
    _expect(_total(done, "isvquantity") == (0 if len(lines) == 2 else lines[0]["quantity"]), label + " 结算数量不符")
    run.settle(1)
    for side, want in zip(sides, before, strict=True):
        _restored(want, _snap(run, side), label)
    return done


def _offset_pair(run: _Run, blue: dict, red: dict, label: str) -> None:
    for key, name in (("in_line_id", "rd"), ("invoice_line_id", "bs")):
        lines = [{key: blue[name], "quantity": 1}, {key: red[name], "quantity": -1}]
        _cycle(run, lines, (blue, red), f"{label} {'入库' if name == 'rd' else '发票'}对冲")


def _cross_pair(run: _Run, foreign: dict, home: dict) -> None:
    """外币入库行配本币发票行：U8 的回写过程在两边汇率不同、本币金额相等时把发票的原币金额抄给入库行（同 U8 手工结算界面）。"""
    invoice = _dec(_snap(run, home)[("bs", "1", "iorimoney")])
    lines = [{"in_line_id": foreign["rd"], "invoice_line_id": home["bs"], "quantity": 1}]
    done = _cycle(run, lines, (foreign, home), "外币入库配本币发票")
    orig = _dec(done[("rd", "1", "iorimoney")])
    _expect(orig == invoice, f"外币入库配本币发票后原币金额 {orig}，U8 应抄发票原币金额 {invoice}")


def _offset_body(run: _Run) -> tuple[str, str]:
    seed, currency = _foreign(run)
    if not seed.havepo:
        raise _NotApplicable("账套未开「普通业务必有订单」，建不出外币红字入库")
    low = _sides(run, seed, {"cexch_name": currency, "nflat": 6.7069}, 6.7069)
    high = _sides(run, seed, {"cexch_name": currency, "nflat": 7.2113}, 7.2113)
    home = _sides(run, seed, None, None)
    _offset_pair(run, low[0], high[1], "两个汇率")
    _offset_pair(run, low[0], home[1], "外币对本币")
    _cross_pair(run, low[0], home[0])
    return "PASS", "红蓝入库、发票对冲（两个汇率、两种币种）和跨币种配对，删除后还原"


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_case(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_case


PU_SETTLE_FX_OPS = {
    "settle_fx_multiply": _op(_multiply_body),
    "settle_fx_divide": _op(_divide_body),
    "settle_fx_booked": _op(_booked_body),
    "settle_fx_offset": _op(_offset_body),
}


def pu_settle_foreign_cases() -> list[CaseSpec]:
    tags = frozenset(("new:" + KIND, "w:" + KIND, "new:purchase_in", "w:purchase_in", "new:purchase_invoice",
                      "w:purchase_invoice", "new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival",
                      "new:purchase_return", "stock", "opening:pu"))
    routes = (_CREATE, _GEN, _VERIFY, _DELETE)
    rows = (
        ("purchase-settle-manual-foreign", "settle_fx_multiply",
         "外币发票手工结算与 U8 自动结算逐列一致（同汇率、异汇率、普通发票；一次和分两次结清）", tags, routes),
        ("purchase-settle-manual-foreign-divide", "settle_fx_divide",
         "按除法折算的外币手工结算与自动结算逐列一致", tags | {"arc:currency"}, routes + (_ARC_CREATE, _ARC_DELETE)),
        ("purchase-settle-manual-foreign-booked", "settle_fx_booked",
         "已记账的外币入库行手工结算：入库金额不变，差额在结算行，与自动结算一致", tags, routes),
        ("purchase-settle-offset-foreign", "settle_fx_offset",
         "外币红蓝对冲、跨币种配对，删除后还原", tags, routes),
    )
    return [CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, optional=True,
                     tags=marks, routes=used) for name, op, title, marks, used in rows]
