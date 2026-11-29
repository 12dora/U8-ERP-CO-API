"""凭证整理（gl/vouchers/compact）与总账选项修改（gl/options），桥经 U8 总账 .NET 组件（测试账套）。

gl-voucher-compact：先预演一次（403 feature_disabled / test_account_only 记 N/A）→ 新建三张银行凭证（同一类别、金额不同、
  都带现金流量）→ 作废并删除中间一张 → 预演整理（validate，凭证号不变）→ 整理 → 第三张的分录和现金流量出现在该类别
  整理后的最大号上，原号读不到；本期只有这一个断号时它正好接替被删的号 → 作废并删除建的凭证。整理会连带补齐本期
  其他未记账凭证的断号（测试账套上的预期效果）。
gl-voucher-compact-closed：挑一个总账已结账的月份预演整理，409 period_closed；没有已结账月份记 N/A。只发预演请求。
gl-options-flip：从 reports/options（sys_id=GL）挑一个允许修改的布尔选项，预演、翻转、reports/options 回读、翻回原值。
gl-options-refused：不允许修改的选项（bEnable=0）409、多币种核算 IsUseMultiCurrency 409、总账启用期间 dGLStartDatePeriod 409、
  布尔选项给文本 400，都发预演，不写入。
gl-voucher-compact-bad-body / gl-options-bad-body：登录前 400。

步骤 kind 为 "custom"，sql_name 是操作名（GL_NET_OPS 并入 ops_run）。
"""

from __future__ import annotations

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.gl_copy import _Fail, _flows, _ident, _load, _must
from co.e2e.casespec.gl_post import _send, _want
from co.e2e.casespec.gl_voucher_bodies import BANK_DATA, GL_BODIES
from co.e2e.casespec.gl_voucher_sql import GlKey, gl_key
from co.e2e.casespec.model import CaseSpec, Step, call
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke
from co.e2e.casespec.tier2 import tier2_refused

_ROOT = "/v1/gl/vouchers/"
_COMPACT = _ROOT + "compact"
_OPTIONS = "/v1/gl/options"
_READ = "/v1/reports/options"
_COMPACT_ROUTES = tuple(_ROOT + op for op in ("create", "compact", "load", "void", "delete"))
_AMOUNTS = (1.01, 1.02, 1.03)
# 优先翻转这些布尔选项（只影响凭证操作的校验，翻回后无残留）；都没有时取第一个允许修改的布尔选项。
_PREFERRED = ("bAllowUnCheckOther", "bAllowSameCheck", "bCashCode")
_SKIP = ("IsUseMultiCurrency", "bPrnSaveInClient")


class _Stop(Exception):
    def __init__(self, verdict: str, text: str) -> None:
        super().__init__(text)
        self.verdict = verdict


def _period(env: Env) -> int:
    return int(env.today[5:7])


def _compact(env: Env, period: int, dry: bool = False) -> tuple[int, dict]:
    body: dict = {"period": period}
    if dry:
        body["dry_run"] = True
    return _send(env, "compact", body)


def _probe(env: Env) -> None:
    status, payload = _compact(env, _period(env), dry=True)
    if tier2_refused(status, payload):
        raise _Stop("N/A", "桥没开第二级写入或账套不在 testAccounts 里（403 feature_disabled / test_account_only）")
    if status == 409:
        raise _Stop("N/A", f"本期不能整理（{payload.get('code')} {payload.get('message')}）"[:240])
    if status != 200:
        raise _Stop("FAIL", _want(status, payload, 200, "预演凭证整理"))


def _bank(env: Env, amount: float) -> GlKey:
    body = GL_BODIES["create_bank"](env, "")
    for line in body["lines"]:
        for side in ("debit", "credit"):
            if side in line:
                line[side] = amount
        for flow in line.get("cash_flow") or []:
            flow["debit"] = amount
    payload = _must(*_send(env, "create", body), 200, "新建银行凭证")
    return gl_key(payload.get("period"), payload.get("sign"), payload.get("no"))


def _plan(payload: dict, sign: str, where: str) -> dict:
    for row in payload.get("signs") or []:
        if row.get("sign") == sign:
            return row
    raise _Fail(f"{where}没有类别 {sign}：{payload}"[:240])


def _fingerprint(voucher: dict) -> tuple:
    lines = voucher.get("lines") or []
    debit = round(sum(float(line.get("debit") or 0) for line in lines), 2)
    flows = sum(len(_flows(line)) for line in lines)
    return debit, flows


def _check_moved(env: Env, third: GlKey, gone: GlKey, plan: dict) -> GlKey:
    last = int(plan.get("last_no") or 0)
    moved = gl_key(third.period, third.sign, last)
    first = gl_key(third.period, third.sign, last - 1)
    if _fingerprint(_load(env, moved)) != (_AMOUNTS[2], 1) or _fingerprint(_load(env, first)) != (_AMOUNTS[0], 1):
        raise _Fail(f"整理后 {moved.sign}-{first.no}、{moved.no} 应是第一张、第三张凭证（借方 {_AMOUNTS[0]}、{_AMOUNTS[2]}，各 1 行现金流量）")
    if int(plan.get("renumbered") or 0) == 1 and moved.no != gone.no:
        raise _Fail(f"本期只有一个断号时第三张应接替 {gone.sign}-{gone.no}，实际 {moved.no}")
    if moved.no != third.no and _send(env, "load", _ident(third))[0] != 404:
        raise _Fail(f"整理后原号 {third.sign}-{third.no} 仍能读到")
    return moved


def _cycle(env: Env, mine: list[tuple[GlKey, float]]) -> str:
    # mine：本用例建的凭证（号码, 借方金额）；清理时按金额认凭证，号码可能已被整理改掉。
    first, middle, third = (key for key, _amount in mine)
    for op in ("void", "delete"):
        _must(*_send(env, op, _ident(middle)), 200, f"{op} 中间一张")
    del mine[1]
    dry = _must(*_compact(env, third.period, dry=True), 200, "预演凭证整理")
    plan = _plan((dry.get("detail") or {}).get("compact") or {}, third.sign, "预演计划")
    if dry.get("mode") != "validate" or int(plan.get("renumbered") or 0) < 1:
        raise _Fail(f"预演应 validate 且至少改号 1 张：{dry}"[:240])
    if _fingerprint(_load(env, third)) != (_AMOUNTS[2], 1):
        raise _Fail("预演后第三张凭证不应变动")
    status, payload = _compact(env, third.period)
    _track(env, mine, third)
    done = _plan(_must(status, payload, 200, "凭证整理"), third.sign, "整理响应")
    if done.get("last_no") != plan.get("last_no") or done.get("renumbered") != plan.get("renumbered"):
        raise _Fail(f"整理结果与预演不一致：预演 {plan}，实际 {done}"[:240])
    moved = _check_moved(env, third, middle, done)
    return f"{third.sign}-{third.no} → {moved.no}（本类别改号 {done.get('renumbered')} 张）"


def _track(env: Env, mine: list[tuple[GlKey, float]], third: GlKey) -> None:
    # 整理（不论成败）之后，本用例的两张凭证应在该类别未记账的最后两个号上：按新的计划补进清理名单。
    status, payload = _compact(env, third.period, dry=True)
    if status != 200:
        return
    rows = [row for row in ((payload.get("detail") or {}).get("compact") or {}).get("signs") or [] if row.get("sign") == third.sign]
    last = int(rows[0].get("last_no") or 0) if rows else 0
    if last >= 2:
        mine.append((gl_key(third.period, third.sign, last - 1), _AMOUNTS[0]))
        mine.append((gl_key(third.period, third.sign, last), _AMOUNTS[2]))


def _drop_mine(env: Env, mine: list[tuple[GlKey, float]]) -> str:
    # 只删借方金额与本用例建的一致的凭证（整理后旧号上可能是别的凭证）；还剩本用例的凭证时列出来。
    left = []
    for key, amount in dict.fromkeys(mine):
        status, payload = _send(env, "load", _ident(key))
        if status != 200 or _fingerprint(payload)[0] != amount:
            continue
        for op in ("void", "delete"):
            _send(env, op, _ident(key))
        if _send(env, "load", _ident(key))[0] != 404:
            left.append(f"{key.sign}-{key.no}")
    return "清理未完成，残留：" + "、".join(left) if left else ""


def gl_compact_cycle(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    mine: list[tuple[GlKey, float]] = []
    problem, label = "", ""
    try:
        _probe(env)
        for amount in _AMOUNTS:
            mine.append((_bank(env, amount), amount))
        if len({key.sign for key, _amount in mine}) != 1:
            raise _Fail(f"三张凭证不是同一类别：{[key for key, _amount in mine]}")
        label = _cycle(env, mine)
    except _Stop as stop:
        if not mine:
            return stop.verdict, str(stop)
        problem = str(stop)
    except (_Fail, ValueError) as exc:
        problem = str(exc)
    finally:
        left = _drop_mine(env, mine)
    if problem or left:
        return "FAIL", "；".join(part for part in (problem, left) if part)[:240]
    return "PASS", f"{label}，现金流量随凭证移动，已删除"


def _closed_sql(year: str) -> str:
    safe = str(int(year))
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(2), m.iperiod) AS v
FROM dbo.GL_mend AS m
WHERE m.iyear = {safe} AND m.iperiod BETWEEN 1 AND 12 AND ISNULL(m.bflag, 0) <> 0
ORDER BY m.iperiod DESC;
"""


def gl_compact_closed(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    try:
        cell = first_cell(run_guarded(env, _closed_sql(env.today[:4]), spec.name))
    except (ValueError, RuntimeError) as exc:
        return "FAIL", str(exc)[:240]
    if not cell.strip().isdigit():
        return "N/A", "本年度没有总账已结账的月份"
    period = int(cell.strip())
    status, payload = _compact(env, period, dry=True)
    if tier2_refused(status, payload):
        return "N/A", "桥没开第二级写入或账套不在 testAccounts 里"
    if status != 409 or payload.get("code") != "period_closed":
        return "FAIL", _want(status, payload, 409, "已结账月份整理") or f"应 period_closed，实际 {payload.get('code')}"
    return "PASS", f"{period} 期（已结账）409 period_closed"


def _options(env: Env, items: dict, dry: bool = False) -> tuple[int, dict]:
    fields = dict(auth_fields(env))
    fields["items"] = items
    if dry:
        fields["dry_run"] = True
    return invoke(env.client, _OPTIONS, fields)


def _read(env: Env, names: list[str] | None = None) -> list[dict]:
    fields = dict(auth_fields(env))
    fields["sys_id"] = "GL"
    if names:
        fields["names"] = names
    payload = _must(*invoke(env.client, _READ, fields), 200, "读取总账选项")
    return [row for row in payload.get("items") or [] if isinstance(row, dict)]


def _flag(value: object) -> bool | None:
    text = str(value if value is not None else "").strip().lower()
    return {"1": True, "true": True, "0": False, "false": False}.get(text)


def _pick(rows: list[dict]) -> tuple[str, bool]:
    usable = {}
    for row in rows:
        name = str(row.get("name") or "")
        if row.get("enabled") and str(row.get("type") or "").lower() == "boolean" and name not in _SKIP:
            if _flag(row.get("value")) is not None and not row.get("redacted"):
                usable[name] = _flag(row.get("value"))
    for name in _PREFERRED + tuple(sorted(usable)):
        if name in usable:
            return name, bool(usable[name])
    raise _Stop("N/A", "总账选项里没有允许修改的布尔选项")


def _now(env: Env, name: str) -> bool | None:
    rows = _read(env, [name])
    return _flag(rows[0].get("value")) if rows else None


def _flip(env: Env, name: str, value: bool) -> str:
    dry = _must(*_options(env, {name: not value}, dry=True), 200, "预演修改选项")
    if dry.get("mode") != "validate" or _now(env, name) is not value:
        raise _Fail(f"预演应 validate 且不改值：{dry}"[:240])
    done = _must(*_options(env, {name: not value}), 200, "修改选项")
    if done.get("items") != {name: not value} or _now(env, name) is not (not value):
        raise _Fail(f"修改后 {name} 应为 {not value}：{done}"[:240])
    return f"{name} {value} → {not value}"


def gl_options_flip(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    name, value = "", False
    try:
        status, payload = _options(env, {"bCashCode": True}, dry=True)
        if tier2_refused(status, payload):
            raise _Stop("N/A", "桥没开第二级写入或账套不在 testAccounts 里（403 feature_disabled / test_account_only）")
        name, value = _pick(_read(env))
        label = _flip(env, name, value)
    except _Stop as stop:
        return stop.verdict, str(stop)
    except _Fail as exc:
        return "FAIL", (str(exc) + _restore(env, name, value))[:240]
    back = _restore(env, name, value)
    if back:
        return "FAIL", back.lstrip("；")
    return "PASS", f"{label}，reports/options 回读一致，已翻回"


def _restore(env: Env, name: str, value: bool) -> str:
    if not name:
        return ""
    status, payload = _options(env, {name: value})
    if status != 200 or _now(env, name) is not value:
        return f"；翻回 {name}={value} 失败：{status} {payload.get('code')}"
    return ""


def _refused(env: Env, items: dict, status: int, what: str) -> str:
    got, payload = _options(env, items, dry=True)
    if got != status:
        return _want(got, payload, status, what)
    return ""


def _disabled(rows: list[dict]) -> str:
    for row in rows:
        if not row.get("enabled") and str(row.get("type") or "").lower() == "boolean":
            return str(row.get("name") or "")
    return ""


def gl_options_refused(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    status, payload = _options(env, {"bCashCode": True}, dry=True)
    if tier2_refused(status, payload):
        return "N/A", "桥没开第二级写入或账套不在 testAccounts 里"
    try:
        rows = _read(env)
        name, _value = _pick(rows)
    except (_Stop, _Fail) as exc:
        return "N/A", str(exc)[:240]
    problems = [_refused(env, {"IsUseMultiCurrency": True}, 409, "多币种核算"), _refused(env, {name: "yes"}, 400, "布尔给文本"),
                _refused(env, {"dGLStartDatePeriod": "2026-01-01"}, 409, "总账启用期间")]
    off = _disabled(rows)
    if off:
        problems.append(_refused(env, {off: True}, 409, f"不允许修改的 {off}"))
    bad = "；".join(problem for problem in problems if problem)
    if bad:
        return "FAIL", bad[:240]
    return "PASS", "多币种核算、启用期间 409，布尔给文本 400" + (f"、不允许修改的 {off} 409" if off else "（账套没有不允许修改的布尔选项）")


GL_NET_OPS = {
    "gl_compact_cycle": gl_compact_cycle,
    "gl_compact_closed": gl_compact_closed,
    "gl_options_flip": gl_options_flip,
    "gl_options_refused": gl_options_refused,
}


def _custom(name: str) -> Step:
    return Step("custom", sql_name=name, id_from="none")


def gl_net_cases() -> list[CaseSpec]:
    # 凭证整理改本期未记账凭证号，与总账写互斥（gl），新建银行凭证按类别编号（new:gl:付）；已结账月份只发预演，同样占 gl。
    # 选项修改影响凭证校验，同样占 gl，另占 gl:options。
    bank = frozenset(("gl", "new:gl:付"))
    options = frozenset(("gl", "gl:options"))
    opt_routes = (_OPTIONS, _READ)
    return [
        CaseSpec("gl-voucher-compact", "凭证整理（测试账套）：删掉中间一张后整理，第三张接替断号、现金流量随之移动，预演不改号",
                 (), (_custom("gl_compact_cycle"),), True, data=BANK_DATA, tags=bank, routes=_COMPACT_ROUTES),
        CaseSpec("gl-voucher-compact-closed", "凭证整理：总账已结账月份 409 period_closed（预演）",
                 (), (_custom("gl_compact_closed"),), True, tags=frozenset(("gl",)), routes=(_COMPACT,)),
        CaseSpec("gl-voucher-compact-bad-body", "凭证整理不带期间、排序不合法：登录前 400",
                 (), (call(_COMPACT, (("order", "voucher"),), (), 400, "bad_request"),),
                 tags=frozenset(("probe",)), routes=(_COMPACT,)),
        CaseSpec("gl-options-flip", "总账选项修改（测试账套）：翻转一个布尔选项，reports/options 回读一致，再翻回",
                 (), (_custom("gl_options_flip"),), True, tags=options, routes=opt_routes),
        CaseSpec("gl-options-refused", "总账选项修改：不允许修改的项和多币种核算 409、类型不符 400（预演）",
                 (), (_custom("gl_options_refused"),), True, tags=options, routes=opt_routes),
        CaseSpec("gl-options-bad-body", "总账选项修改不带 items：登录前 400",
                 (), (call(_OPTIONS, (), (), 400, "bad_request"),), tags=frozenset(("probe",)), routes=(_OPTIONS,)),
    ]
