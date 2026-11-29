"""汇兑损益结转（gl/transfer/fx，第二级写入，测试账套）：桥用 U8 总账 .NET 组件计算、经本机 U8 应用服务保存。

gl-transfer-fx-cycle：登录月份（登录日期即凭证日期）先预演（403 feature_disabled / test_account_only 记 N/A）。
  409「本期没有调整汇率」时：取本年度更早期间最近一个调整汇率，经 archives/create exchange_rate（adjust_rate）补上本期的，
  再预演；本年度没有调整汇率、或补录被拒时记 N/A（补上的汇率不删，留给快照还原）。其他 409（总账已结账、所选科目余额为零、
  本期已做过汇兑损益结转、没有汇兑损益科目）说明车道数据不适合，记 N/A。
  预演 validate、分录非空且借贷平衡 → 挑一个预演分录里没有的外币末级科目单独预演，应 409 state_mismatch（余额为零；
  挑不到时只记在说明里）→ 正式结转 → gl/vouchers/load 回读：外部业务类型 汇兑损益、外部业务号 GL 开头、分录科目与借贷
  与响应一致 → 再结转 409 state_mismatch（本期已做过）→ 作废、删除这张凭证，回读 404。
gl-transfer-fx-bad-body：不带 fiscal_year、period：登录前 400。

步骤 kind 为 "custom"，sql_name 是操作名（GL_FX_OPS 并入 ops_run）。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.assertutil import first_cell, sql_cells
from co.e2e.casespec.env import Env
from co.e2e.casespec.gl_copy import _drop_all, _Fail, _load, _must
from co.e2e.casespec.gl_post import _want
from co.e2e.casespec.gl_voucher_sql import GlKey, gl_key
from co.e2e.casespec.model import CaseSpec, Step, call
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke
from co.e2e.casespec.tier2 import tier2_refused

FX = "/v1/gl/transfer/fx"
_ARC_CREATE = "/v1/archives/create"
_ROUTES = (FX, _ARC_CREATE, "/v1/gl/vouchers/load", "/v1/gl/vouchers/void", "/v1/gl/vouchers/delete")
_OUT_SIGN = "汇兑损益"


class _Stop(Exception):
    def __init__(self, verdict: str, text: str) -> None:
        super().__init__(text)
        self.verdict = verdict


def _month(env: Env) -> tuple[int, int]:
    return int(env.today[:4]), int(env.today[5:7])


def _fx(env: Env, extra: dict | None = None, dry: bool = False) -> tuple[int, dict]:
    year, period = _month(env)
    fields = dict(auth_fields(env))
    fields.update({"fiscal_year": year, "period": period, "confirm_unposted": True})
    fields.update(extra or {})
    if dry:
        fields["dry_run"] = True
    return invoke(env.client, FX, fields)


def rate_sql(year: int, period: int) -> str:
    """本年度更早期间最近一个调整汇率（exch.itype=3）：ROW:币种|汇率。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + e.cexch_name + N'|' + CONVERT(varchar(40), CONVERT(decimal(20, 8), e.nflat)) AS v
FROM dbo.exch AS e
WHERE e.iYear = {int(year)} AND e.itype = 3 AND e.iperiod < {int(period)} AND ISNULL(e.nflat, 0) <> 0
ORDER BY e.iperiod DESC;
"""


def accounts_sql(year: int) -> str:
    """可结转的外币末级科目（不受控、未封存）：ROW:科目编码。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + c.ccode AS v
FROM dbo.code AS c
WHERE c.iyear = {int(year)} AND c.bend = 1 AND ISNULL(c.cexch_name, N'') <> N'' AND ISNULL(c.bclose, 0) = 0
  AND ISNULL(c.cother, N'') = N''
ORDER BY c.ccode;
"""


def _add_rate(env: Env, spec: CaseSpec) -> str:
    year, period = _month(env)
    cell = first_cell(run_guarded(env, rate_sql(year, period), spec.name)).strip()
    if "|" not in cell:
        raise _Stop("N/A", f"本期没有调整汇率，{year} 年更早的期间也没有，车道不能结转汇兑损益")
    currency, rate = cell.split("|", 1)
    fields = dict(auth_fields(env))
    fields.update({"archive": "exchange_rate", "code": f"{currency}:{year}:{period}", "fields": {"adjust_rate": float(rate)}})
    status, payload = invoke(env.client, _ARC_CREATE, fields)
    if status != 200:
        raise _Stop("N/A", f"补录本期调整汇率被拒：{status} {payload.get('code')} {payload.get('message')}"[:240])
    return f"补录 {period} 期调整汇率；"


def _dry(env: Env, spec: CaseSpec) -> tuple[dict, str]:
    status, payload = _fx(env, dry=True)
    if tier2_refused(status, payload):
        raise _Stop("N/A", "桥没开第二级写入或账套不在 testAccounts 里（403 feature_disabled / test_account_only）")
    note = ""
    if status == 409 and "调整汇率" in str(payload.get("message") or ""):
        note = _add_rate(env, spec)
        status, payload = _fx(env, dry=True)
    if status == 409:
        raise _Stop("N/A", f"{note}本期不能结转汇兑损益（{payload.get('code')} {payload.get('message')}）"[:240])
    if status != 200 or payload.get("mode") != "validate":
        raise _Stop("FAIL", _want(status, payload, 200, "预演汇兑损益结转") or f"预演应 validate：{payload.get('mode')}")
    transfer = (payload.get("detail") or {}).get("transfer") or {}
    lines = transfer.get("lines") if isinstance(transfer.get("lines"), list) else []
    if not lines or _sums(lines)[0] != _sums(lines)[1] or transfer.get("kind") != "fx":
        raise _Stop("FAIL", f"预演分录为空或借贷不平：{transfer}"[:240])
    return transfer, note


def _sums(lines: list) -> tuple[Decimal, Decimal]:
    debit = sum((Decimal(str(line.get("debit") or 0)) for line in lines), Decimal(0))
    credit = sum((Decimal(str(line.get("credit") or 0)) for line in lines), Decimal(0))
    return debit, credit


def _zero_check(env: Env, spec: CaseSpec, lines: list) -> str:
    used = {str(line.get("account") or "") for line in lines}
    year, _period = _month(env)
    spare = [code for code in sql_cells(run_guarded(env, accounts_sql(year), spec.name)) if code.strip() not in used]
    if not spare:
        return "（没有余额为零的外币科目，未核对零余额）"
    status, payload = _fx(env, {"accounts": [spare[0].strip()]}, dry=True)
    message = str(payload.get("message") or "")
    if (status, payload.get("code")) == (409, "state_mismatch") and "调整汇率" in message:
        return "（余额为零的外币科目的币种本期没有调整汇率，未核对零余额）"
    if (status, payload.get("code")) != (409, "state_mismatch") or "余额为零" not in message:
        raise _Fail(f"零余额科目 {spare[0].strip()} 单独结转应 409「余额为零」，实际 {status} {payload.get('code')} {message}"[:240])
    return "；零余额科目 409"


def _key(payload: dict) -> GlKey:
    try:
        return gl_key(payload.get("period"), payload.get("sign"), payload.get("no"))
    except ValueError as exc:
        raise _Fail(f"结转响应没有合法的凭证键：{payload}"[:240]) from exc


def _pairs(lines: list) -> list[tuple[str, str, str]]:
    def money(value: object) -> str:
        return str(Decimal(str(value or 0)).quantize(Decimal("0.01")))

    return sorted((str(line.get("account") or ""), money(line.get("debit")), money(line.get("credit"))) for line in lines)


def _check_saved(env: Env, key: GlKey, made: dict) -> None:
    got = _load(env, key)
    head = got.get("voucher") or {}
    if head.get("source_sign") != _OUT_SIGN or not str(head.get("out_no") or "").startswith("GL"):
        raise _Fail(f"{key.sign}-{key.no} 的标记不像 U8 的汇兑损益凭证：{head.get('source_sign')} {head.get('out_no')}")
    if _pairs(got.get("lines") or []) != _pairs(made.get("lines") or []):
        raise _Fail(f"{key.sign}-{key.no} 回读的分录与结转响应不一致")


def _cycle(env: Env, spec: CaseSpec, keys: list[GlKey]) -> str:
    transfer, note = _dry(env, spec)
    note += f"预演 {len(transfer.get('lines') or [])} 行" + _zero_check(env, spec, transfer["lines"])
    made = _must(*_fx(env), 200, "汇兑损益结转")
    key = _key(made)
    keys.append(key)
    if _pairs(made.get("lines") or []) != _pairs(transfer["lines"]):
        raise _Fail("结转保存的分录与预演不一致")
    _check_saved(env, key, made)
    status, again = _fx(env)
    if (status, again.get("code")) != (409, "state_mismatch"):
        raise _Fail(f"再结转应 409 state_mismatch，实际 {status} {again.get('code')}")
    return f"{note}；生成 {key.sign}-{key.no}，标记与分录一致，再结转 409"


def gl_transfer_fx_cycle(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    keys: list[GlKey] = []
    try:
        label = _cycle(env, spec, keys)
    except _Stop as stop:
        return stop.verdict, str(stop)
    except (_Fail, ValueError, RuntimeError) as exc:
        left = _drop_all(env, keys)
        return "FAIL", "；".join(part for part in (str(exc), left) if part)[:240]
    left = _drop_all(env, keys)
    if left:
        return "FAIL", left
    return "PASS", f"{label}，已作废删除"[:240]


GL_FX_OPS = {"gl_transfer_fx_cycle": gl_transfer_fx_cycle}


def gl_fx_cases() -> list[CaseSpec]:
    # 生成、删除总账凭证（gl、按类别编号 new:gl:转），读结账状态（period:close），可能补录汇率（arc:exchange_rate）。
    write = frozenset(("gl", "new:gl:转", "period:close", "arc:exchange_rate"))
    return [
        CaseSpec("gl-transfer-fx-cycle",
                 "汇兑损益结转（测试账套）：预演、零余额科目 409、结转、回读标记与分录、再结转 409、作废删除",
                 (), (Step("custom", sql_name="gl_transfer_fx_cycle", id_from="none"),), True, optional=True,
                 tags=write, routes=_ROUTES),
        CaseSpec("gl-transfer-fx-bad-body", "汇兑损益结转不带 fiscal_year、period：登录前 400",
                 (), (call(FX, (("accounts", "801"),), (), 400, "bad_request"),),
                 tags=frozenset(("probe",)), routes=(FX,)),
    ]

