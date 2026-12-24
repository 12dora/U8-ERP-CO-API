"""应收单单独制单与取消 `ar-bill-voucher`。

挑单的空闲客户（ar_master，同应收单往返用例）新建一张 100 元应收单 → 审核 → 制单预演（计划两行、不写凭证）→ 制单 → 核对：
外部业务号以 AR 开头、一张两行的凭证（借应收科目、贷表体对方科目，都是 100，来源 AR / R0 / 本单单号，应收行带客户），
登记行和表头回写 → 再制单 409 → 取消制单 → 弃审 → 删除；取消、弃审、删除每一步之后，客户往来都回到这一步之前的值。
账套没有应收受控科目时 N/A（第一步 arap_ctl）；本月已结账时 N/A，在写入之前判断。
步骤 kind 为 "custom"，sql_name 是操作名（AR_BILL_VOUCHER_OPS 并入 ops_run）。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.arap_ctl import ctl_step_for
from co.e2e.casespec.arap_gen_bodies import AMOUNT, _parts, ar_bill_body
from co.e2e.casespec.arap_voucher_bill_sql import lines_sql
from co.e2e.casespec.chain_arap import CREATE, DROP, VERIFY, VOUCHER, Bill, Money, Party, doc_no, voucher, watch_bill
from co.e2e.casespec.chain_base import DELETE, Chain
from co.e2e.casespec.chain_sql import READY_COLS, ledger_watch, ready_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run

CASE_NAME = "ar-bill-voucher"
_KIND = "ar_bill"
_NEED = "ar_master"


def _made(chain: Chain, party: Party) -> Bill:
    run = chain.run

    def act() -> int:
        doc = run.made(CREATE, ar_bill_body(run.env), "新建应收单")
        run.drop(_KIND, doc)
        return doc

    doc = chain.stage("新建应收单", act, {"ledger.bills": 1})

    def verify() -> None:
        run.ok(VERIFY, {"type": _KIND, "id": doc, "action": "verify"}, "审核应收单")
        run.unverify(_KIND, doc)

    chain.stage("审核应收单", verify, {"ledger.docs": 1, "ledger.balance": AMOUNT, "ledger.balance_fc": AMOUNT})
    amount = Decimal(AMOUNT)
    return watch_bill(chain, party, Bill("bill", _KIND, doc, doc_no(run, _KIND, doc), amount, amount))


def _planned(chain: Chain, doc: int) -> list[tuple[str, Decimal, Decimal]]:
    def act() -> dict:
        body = {"flag": "AR", "type": _KIND, "id": doc, "dry_run": True}
        return chain.run.ok(VOUCHER, body, "制单预演")

    payload = chain.stage("制单预演", act)
    plan = (payload.get("detail") or {}).get("voucher") or {}
    return [(str(line.get("account")), *(Decimal(str(line.get(side) or 0)) for side in ("debit", "credit"))) for line in plan.get("lines") or []]


def _check_lines(run: _Run, pz: str, bill: Bill, accounts: tuple[str, str], cus: str) -> None:
    """库里的分录：来源|科目|借|贷，应收行带客户。"""
    rows = [row.split("|") for row in run.cells(lines_sql(pz))]
    cash = f"{AMOUNT:.2f}"
    want = [[bill.no.vouch_type, accounts[0], cash, "0.00"], [bill.no.vouch_type, accounts[1], "0.00", cash]]
    if [row[:4] for row in rows] != want or rows[0][8] != cus:
        raise _Fail(f"凭证 {pz} 的分录应为 {want}、应收行客户 {cus}，实际 {rows}")


def _body(run: _Run) -> tuple[str, str]:
    cus, dep, person, control, _bank, _settle, contra = _parts(run.env.bag.get(_NEED, ""), 7)
    if (run.pick(ready_sql("AR", run.env.today), READY_COLS) or [""])[0] != "0":
        raise _NotApplicable("账套本月应收、总账等模块已结账")
    party = Party("AR", cus, dep, person, Money())
    chain = Chain(run, [ledger_watch("AR", cus)])
    bill = _made(chain, party)
    cash = Decimal(AMOUNT)
    planned, want = _planned(chain, bill.doc), [(control, cash, Decimal(0)), (contra, Decimal(0), cash)]
    if planned != want:
        raise _Fail(f"预演的分录（科目、借、贷）应为 {want}，实际 {planned}")
    pz = voucher(chain, party, [bill])
    _check_lines(run, pz, bill, (control, contra), cus)
    status, again = run.send(VOUCHER, {"flag": "AR", "type": _KIND, "id": bill.doc})
    if status != 409 or again.get("code") != "state_mismatch":
        raise _Fail(f"已制单的应收单再制单应 409 state_mismatch，实际 {status} {again.get('code')}")
    return "PASS", f"应收单 {bill.no.code}（{AMOUNT}）单独制单 {pz}，与预演一致，再制单 409" + chain.unwind()


def ar_bill_voucher(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


AR_BILL_VOUCHER_OPS = {"ar_bill_voucher": ar_bill_voucher}


def ar_bill_voucher_cases() -> list[CaseSpec]:
    steps = (ctl_step_for(_NEED), Step("custom", sql_name="ar_bill_voucher", id_from="none"))
    title = "应收单单独制单：预演、制单、分录与回写、再制单 409，取消制单、弃审、删除后客户往来逐步复原"
    tags = frozenset(("new:ar_bill", "w:ar_bill", "gl", "new:gl:转", "period:close"))
    return [CaseSpec(CASE_NAME, title, (_NEED,), steps, True, tags=tags, routes=(CREATE, VERIFY, VOUCHER, DROP, DELETE))]
