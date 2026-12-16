"""期间损益结转本年利润带辅助核算（gl-transfer-pnl-aux，第二级写入，仅测试账套）。

在打开的测试会话里临时把一个无余额权益类末级科目设为部门核算（bdept=1），并将一条部门核算损益科目的
期间损益定义（GL_bautotran itype=30 inid=2）指向它，过账一笔含两部门的测试凭证后验证：
1. 预演（dry_run）返回 200，本年利润行按两个部门分拆并带出部门编码、借贷平衡；
2. 实跑生成返回 200，回读标记与线索号照 U8，保存分录（含本年利润行的 cdept_id）与预演逐行一致；
3. 再把一条无辅助核算的损益科目定义也指向该部门核算本年利润科目，验证预演与实跑均在保存前 409
   state_mismatch（缺少必填辅助核算，无部分保存）。
结束时（含失败）在 finally 还原 GL_bautotran 与 code.bdept，并取消记账、弃审、作废、删除测试凭证。
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from decimal import Decimal

from co.e2e.casespec import gl_transfer as gt
from co.e2e.casespec import gl_transfer_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.gl_voucher_sql import GlKey, gl_key
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.tier2 import tier2_refused

_CREATE = "/v1/gl/vouchers/create"
_CODE = re.compile(r"^[0-9A-Za-z_-]{1,40}\Z")
_TRAN = re.compile(r"^[0-9A-Za-z_-]{1,20}\Z")
_YEAR = re.compile(r"^20[0-9]{2}\Z")
_AMT1 = Decimal("11.00")
_AMT2 = Decimal("22.00")
_AMT3 = Decimal("33.00")


@dataclass(frozen=True)
class _Setup:
    year: int
    p_post: int
    p_pnl: int
    sign: str
    dept_tran: str
    pl_dept: str
    orig_profit1: str
    noaux_tran: str
    pl_noaux: str
    orig_profit2: str
    aux_profit: str
    dept1: str
    dept2: str
    amt1: Decimal
    amt2: Decimal
    exp1: Decimal
    exp2: Decimal
    bal_code: str


def _safe_year(year: object) -> int:
    text = str(year or "").strip()
    if _YEAR.fullmatch(text) is None:
        raise ValueError("年度不合法")
    return int(text)


def _safe_period(period: object) -> int:
    text = str(period or "").strip()
    if not text.isdigit() or not 1 <= int(text) <= 12:
        raise ValueError("期间不合法")
    return int(text)


def _safe_code(code: str) -> str:
    text = (code or "").strip()
    if _CODE.fullmatch(text) is None:
        raise ValueError("科目编码不合法")
    return text


def _safe_tran(tran_id: str) -> str:
    text = (tran_id or "").strip()
    if _TRAN.fullmatch(text) is None:
        raise ValueError("转账序号不合法")
    return text


def open_periods_sql(year: object, upto: object) -> str:
    """一行 <记账期间>|<结转期间>：本年第一个未结账期间，以及不早于它、无未记账且无期间损益凭证的首个未结账期间。"""
    y, u = _safe_year(year), _safe_period(upto)
    first = (
        f"(SELECT MIN(f.iperiod) FROM dbo.GL_mend AS f WHERE f.iyear = {y}"
        f" AND f.iperiod BETWEEN 1 AND {u} AND ISNULL(f.bflag, 0) = 0)"
    )
    no_unposted = (
        "NOT EXISTS (SELECT 1 FROM dbo.GL_accvouch AS v WHERE v.iyear = m.iyear AND v.iperiod = m.iperiod"
        " AND ISNULL(CONVERT(int, v.ibook), 0) = 0 AND ISNULL(v.iflag, 0) <> 1)"
    )
    no_pnl = (
        "NOT EXISTS (SELECT 1 FROM dbo.GL_accvouch AS v WHERE v.iyear = m.iyear AND v.iperiod = m.iperiod"
        f" AND v.coutsign = N'{q.PNL_SIGN}' AND ISNULL(v.iflag, 0) <> 1)"
    )
    expr = f"CONVERT(varchar(2), {first}) + N'|' + CONVERT(varchar(2), m.iperiod)"
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT TOP (1) N'ROW:' + {expr} AS v FROM dbo.GL_mend AS m"
        f" WHERE m.iyear = {y} AND m.iperiod BETWEEN {first} AND {u} AND ISNULL(m.bflag, 0) = 0"
        f" AND {no_unposted} AND {no_pnl} ORDER BY m.iperiod;\n"
    )


def pick_pair_sql(year: object, want_dept: bool) -> str:
    """挑一条支出类期间损益定义：<转账序号>|<类别>|<损益科目>|<原利润科目>。"""
    y = _safe_year(year)
    dept = 1 if want_dept else 0
    aux = (
        f"ISNULL(CONVERT(int, c.bdept), 0) = {dept} AND ISNULL(CONVERT(int, c.bperson), 0) = 0"
        " AND ISNULL(CONVERT(int, c.bcus), 0) = 0 AND ISNULL(CONVERT(int, c.bsup), 0) = 0"
        " AND ISNULL(CONVERT(int, c.bitem), 0) = 0 AND ISNULL(c.cexch_name, N'') = N''"
    )
    expr = "t1.ctran_id + N'|' + ISNULL(t1.csign, N'') + N'|' + t1.ccode + N'|' + t2.ccode"
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT TOP (1) N'ROW:' + {expr} AS v FROM dbo.GL_bautotran AS t1"
        " JOIN dbo.GL_bautotran AS t2 ON t2.itype = 30 AND t2.ctran_id = t1.ctran_id AND t2.inid = 2"
        f" JOIN dbo.code AS c ON c.iyear = {y} AND c.ccode = t1.ccode"
        " WHERE t1.itype = 30 AND t1.inid = 1 AND ISNULL(t1.csign, N'') <> N''"
        f" AND c.bend = 1 AND ISNULL(c.bclose, 0) = 0 AND c.cclass = N'损益' AND c.bproperty = 1 AND {aux}"
        " ORDER BY t1.ccode;\n"
    )


def pick_aux_profit_sql(year: object) -> str:
    """挑一个当年无凭证、无余额、未被期间损益定义引用且未开辅助核算的权益类末级科目，作为临时辅助利润科目。"""
    y = _safe_year(year)
    unused = (
        f"NOT EXISTS (SELECT 1 FROM dbo.GL_accvouch AS v WHERE v.iyear = {y} AND v.ccode = c.ccode)"
        f" AND NOT EXISTS (SELECT 1 FROM dbo.GL_accsum AS s WHERE s.iyear = {y} AND s.ccode = c.ccode"
        " AND (ISNULL(s.mb, 0) <> 0 OR ISNULL(s.md, 0) <> 0 OR ISNULL(s.mc, 0) <> 0 OR ISNULL(s.me, 0) <> 0))"
        " AND NOT EXISTS (SELECT 1 FROM dbo.GL_bautotran AS t WHERE t.itype = 30 AND t.ccode = c.ccode)"
    )
    no_aux = (
        "ISNULL(CONVERT(int, c.bdept), 0) = 0 AND ISNULL(CONVERT(int, c.bperson), 0) = 0"
        " AND ISNULL(CONVERT(int, c.bcus), 0) = 0 AND ISNULL(CONVERT(int, c.bsup), 0) = 0"
        " AND ISNULL(CONVERT(int, c.bitem), 0) = 0 AND ISNULL(c.cexch_name, N'') = N''"
    )
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT TOP (1) N'ROW:' + c.ccode AS v FROM dbo.code AS c WHERE c.iyear = {y}"
        f" AND c.cclass = N'权益' AND c.bend = 1 AND ISNULL(c.bclose, 0) = 0"
        f" AND {no_aux} AND {unused} ORDER BY c.ccode;\n"
    )


def pick_depts_sql(year: object, period: object, account: str) -> str:
    """挑两个末级部门（优先在指定损益科目 1..period 期已记账净额为 0）：<部门编码>|<既有已记账借减贷净额>。"""
    y, p, c = _safe_year(year), _safe_period(period), _safe_code(account)
    net = (
        "ISNULL((SELECT SUM(ISNULL(v.md, 0) - ISNULL(v.mc, 0)) FROM dbo.GL_accvouch AS v"
        f" WHERE v.iyear = {y} AND v.iperiod BETWEEN 1 AND {p} AND v.ccode = N'{c}'"
        " AND ISNULL(v.cdept_id, N'') = d.cDepCode AND ISNULL(CONVERT(int, v.ibook), 0) = 1"
        " AND ISNULL(v.iflag, 0) <> 1), 0)"
    )
    bal = f"CONVERT(varchar(40), CONVERT(decimal(18, 2), {net}))"
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT TOP (2) N'ROW:' + d.cDepCode + N'|' + {bal} AS v FROM dbo.Department AS d"
        f" WHERE ISNULL(d.bDepEnd, 0) = 1 ORDER BY CASE WHEN {net} = 0 THEN 0 ELSE 1 END, d.cDepCode;\n"
    )


def pick_bal_code_sql(year: object) -> str:
    """挑一个无辅助核算、非现金银行非受控的资产类末级科目作为平衡科目。"""
    y = _safe_year(year)
    plain = (
        "ISNULL(CONVERT(int, c.bdept), 0) = 0 AND ISNULL(CONVERT(int, c.bperson), 0) = 0"
        " AND ISNULL(CONVERT(int, c.bcus), 0) = 0 AND ISNULL(CONVERT(int, c.bsup), 0) = 0"
        " AND ISNULL(CONVERT(int, c.bitem), 0) = 0 AND ISNULL(CONVERT(int, c.bcash), 0) = 0"
        " AND ISNULL(CONVERT(int, c.bbank), 0) = 0 AND ISNULL(CONVERT(int, c.bCashItem), 0) = 0"
        " AND ISNULL(c.cother, N'') = N'' AND ISNULL(c.cexch_name, N'') = N''"
    )
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT TOP (1) N'ROW:' + c.ccode AS v FROM dbo.code AS c WHERE c.iyear = {y}"
        f" AND c.cclass = N'资产' AND c.bend = 1 AND ISNULL(c.bclose, 0) = 0 AND {plain} ORDER BY c.ccode;\n"
    )


def set_code_dept_sql(year: object, code: str, enabled: bool) -> str:
    """临时开启或关闭科目的部门辅助核算标志。"""
    y, c = _safe_year(year), _safe_code(code)
    flag = 1 if enabled else 0
    return f"SET NOCOUNT ON;\nUPDATE dbo.code SET bdept = {flag} WHERE iyear = {y} AND ccode = N'{c}';\nSELECT N'ROW:1' AS v;\n"


def set_tran_profit_sql(tran_id: str, profit_code: str) -> str:
    """临时把一条期间损益定义对（itype=30 inid=2）指向指定利润科目。"""
    tid, c = _safe_tran(tran_id), _safe_code(profit_code)
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.GL_bautotran SET ccode = N'{c}' WHERE itype = 30 AND inid = 2 AND ctran_id = N'{tid}';\n"
        "SELECT N'ROW:1' AS v;\n"
    )


def _parse_depts(cells: list[str]) -> list[tuple[str, Decimal]]:
    out: list[tuple[str, Decimal]] = []
    for cell in cells:
        parts = cell.strip().split("|")
        if len(parts) == 2 and parts[0].strip():
            out.append((parts[0].strip(), Decimal(parts[1].strip()).quantize(Decimal("0.01"))))
    return out


def _nonzero_seed(base: Decimal, default: Decimal) -> tuple[Decimal, Decimal]:
    amt = default if base + default != 0 else default + Decimal("1.00")
    return amt, (base + amt).quantize(Decimal("0.01"))


def _discover(run: _Run) -> _Setup:
    year, month = int(run.env.today[:4]), int(run.env.today[5:7])
    periods = run.pick(open_periods_sql(year, month), 2)
    if periods is None:
        raise _NotApplicable("本年没有满足条件的未结账期间（首开期间与无未记账结转期间）")
    p_post, p_pnl = int(periods[0]), int(periods[1])
    p_dept = run.pick(pick_pair_sql(year, True), 4)
    p_noaux = run.pick(pick_pair_sql(year, False), 4)
    if p_dept is None or p_noaux is None:
        raise _NotApplicable("缺少部门核算/无辅助支出损益定义")
    depts = _parse_depts(run.cells(pick_depts_sql(year, p_pnl, p_dept[2])))
    if len(depts) < 2:
        raise _NotApplicable("缺少两个末级部门")
    aux_profit = run.cell(pick_aux_profit_sql(year))
    bal_code = run.cell(pick_bal_code_sql(year))
    if not aux_profit or not bal_code:
        raise _NotApplicable("缺少无余额权益类末级科目或平衡资产科目")
    amt1, exp1 = _nonzero_seed(depts[0][1], _AMT1)
    amt2, exp2 = _nonzero_seed(depts[1][1], _AMT2)
    return _Setup(
        year, p_post, p_pnl, p_dept[1], p_dept[0], p_dept[2], p_dept[3],
        p_noaux[0], p_noaux[2], p_noaux[3], aux_profit, depts[0][0], depts[1][0],
        amt1, amt2, exp1, exp2, bal_code,
    )


def _seed_voucher(run: _Run, s: _Setup) -> GlKey:
    vdate = run.env.today if s.p_post == int(run.env.today[5:7]) else gt.last_day(s.year, s.p_post)
    body = {
        "head": {"sign": s.sign, "date": vdate},
        "lines": [
            {"account": s.pl_dept, "digest": "CO桥回归辅助利润", "debit": float(s.amt1), "dept": s.dept1},
            {"account": s.pl_dept, "digest": "CO桥回归辅助利润", "debit": float(s.amt2), "dept": s.dept2},
            {"account": s.pl_noaux, "digest": "CO桥回归辅助利润", "debit": float(_AMT3)},
            {"account": s.bal_code, "digest": "CO桥回归辅助利润", "credit": float(s.amt1 + s.amt2 + _AMT3)},
        ],
    }
    made = run.ok(_CREATE, body, "新建辅助利润测试凭证")
    key = gl_key(made.get("period"), made.get("sign"), made.get("no"))
    ident = gt._ident(key)
    run.undo.append((gt.DELETE, ident, f"删除测试凭证 {key.sign}-{key.no}"))
    run.undo.append((gt.VOID, ident, f"作废测试凭证 {key.sign}-{key.no}"))
    gt._gate(run, gt.VERIFY, ident, f"审核 {key.sign}-{key.no}", (gt.UNVERIFY, ident, f"弃审 {key.sign}-{key.no}"))
    post = {"period": key.period, "vouchers": [{"sign": key.sign, "no": key.no}]}
    gt._gate(run, gt.POST, post, f"记账 {key.sign}-{key.no}", (gt.UNPOST, post, f"取消记账 {key.sign}-{key.no}"))
    return key


def _check_aux_lines(lines: list[gt.Line], s: _Setup, where: str) -> None:
    hits = {(ln[0], ln[1], Decimal(ln[-2]), Decimal(ln[-1])) for ln in lines if ln[0].upper() == s.aux_profit.upper()}
    want = {(s.aux_profit, s.dept1, s.exp1, Decimal("0.00")), (s.aux_profit, s.dept2, s.exp2, Decimal("0.00"))}
    if not want.issubset(hits):
        raise _Fail(f"{where} 辅助利润科目 {s.aux_profit} 应带出两部门分录 {sorted(want)}，实际 {sorted(hits)}"[:240])


def _verify_positive(run: _Run, s: _Setup) -> int:
    body = gt._body(s.year, s.p_pnl)
    status, dry = run.send(gt.PNL, dict(body, dry_run=True))
    msg = str(dry.get("message") or "")
    if status == 409 and "缺少必填辅助核算" in msg and s.aux_profit in msg:
        raise _Fail(f"正例预演不应因缺少必填辅助核算被拒：{dry.get('code')} {dry.get('message')}"[:240])
    gt._refused_or_na(status, dry, "")
    vouchers = gt.bridge_vouchers(dry)
    preview = [(str(v.get("pack") or ""), gt._lines_of(v)) for v in vouchers]
    if not preview or any(not lines or gt._sums(lines)[0] != gt._sums(lines)[1] for _, lines in preview):
        raise _Fail("预演分录为空或借贷不平")
    _check_aux_lines([ln for _, lines in preview for ln in lines], s, "预演")
    made = gt._check_made(run, s.year, run.ok(gt.PNL, body, "生成带辅助利润的期间损益凭证"), [p for p, _ in preview])
    for (_, want), (key, saved) in zip(preview, made, strict=True):
        diff = gt.diff_lines(want, saved)
        if diff:
            raise _Fail(f"保存的 {key.sign}-{key.no} 与预演不一致：{diff}"[:240])
    _check_aux_lines([ln for _, saved in made for ln in saved], s, "保存回读")
    run.settle(2 * len(made))
    return len(made)


def _undo_voucher(run: _Run, key: GlKey, seen: set[tuple[str, int]]) -> None:
    pair = (key.sign, key.no)
    if pair in seen:
        return
    seen.add(pair)
    ident = gt._ident(key)
    run.undo.append((gt.DELETE, ident, f"删除负例残留凭证 {key.sign}-{key.no}"))
    run.undo.append((gt.VOID, ident, f"作废负例残留凭证 {key.sign}-{key.no}"))


def _register_stray(run: _Run, s: _Setup, payload: dict | None = None) -> list[str]:
    """把负例分支意外保存的期间损益凭证登记到 run.undo（先作废后删除），返回查到的残留行。"""
    seen: set[tuple[str, int]] = set()
    raw = payload.get("vouchers") if isinstance(payload, dict) else None
    if isinstance(raw, list):
        for item in raw:
            if isinstance(item, dict) and item.get("sign") and item.get("no"):
                _undo_voucher(run, gl_key(item.get("period", s.p_pnl), item["sign"], item["no"]), seen)
    left = run.cells(q.vouchers_sql(s.year, s.p_pnl, q.PNL_SIGN))
    for cell in left:
        parts = cell.split("|")
        if len(parts) >= 2 and parts[0] and parts[1].isdigit():
            _undo_voucher(run, gl_key(s.p_pnl, parts[0], int(parts[1])), seen)
    return left


def _verify_missing_aux(run: _Run, s: _Setup) -> None:
    body = gt._body(s.year, s.p_pnl)
    for dry_flag, label in ((True, "预演"), (False, "实跑")):
        req = dict(body, dry_run=True) if dry_flag else body
        status, payload = run.send(gt.PNL, req)
        msg = str(payload.get("message") or "")
        if (status, payload.get("code")) != (409, "state_mismatch") or "缺少必填辅助核算" not in msg:
            if not dry_flag:
                _register_stray(run, s, payload)
            raise _Fail(f"缺辅助项时{label}应 409 缺少必填辅助核算，实际 {status} {payload.get('code')} {msg}"[:240])
    left = _register_stray(run, s)
    if left:
        raise _Fail(f"缺辅助项拒绝后不应留下部分保存凭证：{left[:2]}"[:240])


def _restore_all(run: _Run, items: list[tuple[bool, str, str]]) -> list[str]:
    errs: list[str] = []
    for changed, sql, label in items:
        if not changed:
            continue
        try:
            run.cell(sql)
        except Exception as exc:  # noqa: BLE001
            errs.append(f"{label}失败：{exc}")
    return errs


def pnl_aux_body(run: _Run) -> tuple[str, str]:
    year, month = int(run.env.today[:4]), int(run.env.today[5:7])
    status, probe = run.send(gt.PNL, {"fiscal_year": year, "period": month, "dry_run": True, "exclude_existing": True})
    if tier2_refused(status, probe):
        raise _NotApplicable(f"桥没开第二级写入或账套不在 testAccounts 里（403 {probe.get('code')}）")
    s = _discover(run)
    _seed_voucher(run, s)
    changed_code = False
    changed_t1 = False
    changed_t2 = False
    failed = False
    try:
        run.cell(set_code_dept_sql(s.year, s.aux_profit, True))
        changed_code = True
        run.cell(set_tran_profit_sql(s.dept_tran, s.aux_profit))
        changed_t1 = True
        count = _verify_positive(run, s)
        run.cell(set_tran_profit_sql(s.noaux_tran, s.aux_profit))
        changed_t2 = True
        _verify_missing_aux(run, s)
    except BaseException:
        failed = True
        raise
    finally:
        errs = _restore_all(run, [
            (changed_t2, set_tran_profit_sql(s.noaux_tran, s.orig_profit2), f"还原定义 {s.noaux_tran}"),
            (changed_t1, set_tran_profit_sql(s.dept_tran, s.orig_profit1), f"还原定义 {s.dept_tran}"),
            (changed_code, set_code_dept_sql(s.year, s.aux_profit, False), f"还原科目 {s.aux_profit}"),
        ])
        if errs and not failed:
            raise _Fail("；".join(errs)[:240])
    return "PASS", (
        f"{s.year}年{s.p_pnl}期：本年利润 {s.aux_profit}(bdept=1) 带出部门 {s.dept1}/{s.dept2}，"
        f"预演与生成 {count} 张回读一致；无辅助损益指向它时预演与实跑均 409 无部分保存，已还原"
    )[:240]


def pnl_aux_samples() -> list[tuple[str, str]]:
    return [
        ("gltransfer-aux-periods", open_periods_sql("2026", "10")),
        ("gltransfer-aux-dept-pair", pick_pair_sql("2026", True)),
        ("gltransfer-aux-noaux-pair", pick_pair_sql("2026", False)),
        ("gltransfer-aux-profit", pick_aux_profit_sql("2026")),
        ("gltransfer-aux-depts", pick_depts_sql("2026", "10", "801")),
        ("gltransfer-aux-bal", pick_bal_code_sql("2026")),
        ("gltransfer-aux-set-code", set_code_dept_sql("2026", "803", True)),
        ("gltransfer-aux-set-tran", set_tran_profit_sql("1", "803")),
    ]


def _op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, pnl_aux_body)


GL_TRANSFER_PNL_AUX_OPS = {"gl_transfer_pnl_aux": _op}


def gl_transfer_pnl_aux_cases() -> list[CaseSpec]:
    tags = frozenset(("gl", "new:gl:转", "period:close"))
    routes = (_CREATE, gt.VERIFY, gt.UNVERIFY, gt.POST, gt.UNPOST, gt.PNL, gt.VOID, gt.DELETE)
    return [
        CaseSpec(
            "gl-transfer-pnl-aux",
            "期间损益结转本年利润带辅助核算：带出部门辅助项并保存回读一致，缺辅助项时预演与实跑均 409",
            (),
            (Step("custom", sql_name="gl_transfer_pnl_aux", id_from="none"),),
            True,
            optional=True,
            tags=tags,
            routes=routes,
        )
    ]
