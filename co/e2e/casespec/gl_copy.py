"""总账复制凭证（gl/vouchers/copy，桥 GlCopy 读源凭证分录，经 gl/vouchers/create 同一条路径（凭证导入）保存）。

gl-voucher-copy：账套总账未启用「现金流量必须录项目」或测试银行科目不是现金流量科目时记 N/A；
  否则新建一张带现金流量的银行凭证 → 预演复制（copies 2，validate，不写）→ 复制 2 份 → 每份新凭证：未审核、未出纳签字、
  未记账、未作废，制单人是本操作员，总账来源（source_system 空或 GL，没有 source_sign、source_no、blue_out_no，out_no 为空或是凭证导入编的总账号、不等于源凭证的），
  逐行科目、摘要、借贷、币种、辅助核算和现金流量项目与源凭证相同，GL_CashTable 行数与源凭证的现金流量条数相同、csign 已补
  → 作废并删除新凭证和源凭证。
gl-voucher-copy-ar-origin：挑一张其它模块（应收、应付、存货核算等）生成的凭证，用 voucher_date、sign_to 复制成总账凭证：
  新凭证没有来源与外部业务号（不会抢走来源模块的关联），行数相同 → 删除新凭证，源凭证不动。账套没有这样的凭证记 N/A；
  源凭证用了总账不能使用的受控科目时桥 409「不能原样复制」，也记 N/A（本次没有核对到来源列）。
gl-voucher-copy-void：新建转账凭证 → 作废 → 复制 409 state_mismatch（作废凭证不能复制）→ 删除。
gl-voucher-copy-bad-body：不带 sign、no，登录前 400。

步骤 kind 为 "custom"，sql_name 是操作名（GL_COPY_OPS 并入 ops_run）。
"""

from __future__ import annotations

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.gl_post import _cell, _send, _want
from co.e2e.casespec.gl_voucher_bodies import BANK_DATA, GL_BODIES, GL_DATA
from co.e2e.casespec.gl_voucher_sql import GlKey, cash_flow_ready_sql, gl_key, gl_module_sql, gl_sql, parse_key
from co.e2e.casespec.model import CaseSpec, Step, call
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.testdata import SIGN_TRANSFER, gl_sign
from co.e2e.testdata import value as td

_ROOT = "/v1/gl/vouchers/"
_COPY = _ROOT + "copy"
_ROUTES = tuple(_ROOT + op for op in ("create", "copy", "load", "void", "delete"))
_LINE_KEYS = (
    "account", "digest", "debit", "credit", "debit_fc", "credit_fc", "qty_debit", "qty_credit", "currency", "rate",
    "dept", "person", "customer", "supplier", "item_class", "item", "settle", "doc_no", "doc_date",
)  # fmt: skip
_ORIGIN_KEYS = ("source_sign", "source_no", "out_no", "blue_out_no")


class _Fail(Exception):
    pass


def cash_flow_na(env: Env, spec: CaseSpec) -> str:
    """带现金流量的银行凭证的前提。不满足返回原因（记 N/A），满足返回空串；科目不存在不算，由新建凭证报错。"""
    sql = cash_flow_ready_sql(env.today[:4], td("gl.bank_account"))
    option, _sep, flag = first_cell(run_guarded(env, sql, spec.name)).partition("|")
    if option == "0":
        return "账套总账选项「现金流量必须录项目」(bXJLL) 未启用"
    if flag == "0":
        return "测试数据 gl.bank_account 不是现金流量科目 (code.bCashItem)"
    return ""


def _ident(key: GlKey) -> dict:
    return {"period": key.period, "sign": key.sign, "no": key.no}


def _must(status: int, payload: dict, expect: int, what: str) -> dict:
    bad = _want(status, payload, expect, what)
    if bad:
        raise _Fail(bad)
    return payload


def _load(env: Env, key: GlKey) -> dict:
    return _must(*_send(env, "load", _ident(key)), 200, f"读取 {key.sign}-{key.no}")


def _create(env: Env, body_name: str) -> GlKey:
    payload = _must(*_send(env, "create", GL_BODIES[body_name](env, "")), 200, "新建源凭证")
    try:
        return gl_key(payload.get("period"), payload.get("sign"), payload.get("no"))
    except ValueError as exc:
        raise _Fail(f"新建响应没有合法的凭证键：{payload}"[:240]) from exc


def _norm(value: object) -> object:
    if isinstance(value, bool) or value is None:
        return value if value is not None else ""
    if isinstance(value, (int, float)):
        return round(float(value), 6)
    return str(value).strip()


def _flows(line: dict) -> list:
    rows = line.get("cash_flow") if isinstance(line.get("cash_flow"), list) else []
    return [(_norm(row.get("item")), _norm(row.get("debit")), _norm(row.get("credit"))) for row in rows]


def _line_problem(src: dict, new: dict, index: int) -> str:
    for name in _LINE_KEYS:
        if _norm(src.get(name)) != _norm(new.get(name)):
            return f"第 {index} 行 {name} 为 {new.get(name)}，源凭证 {src.get(name)}"
    if _flows(src) != _flows(new):
        return f"第 {index} 行现金流量 {_flows(new)}，源凭证 {_flows(src)}"
    return ""


def _head_problem(env: Env, head: dict, source_out: str = "") -> str:
    if head.get("posted") is not False or head.get("void") is not False or head.get("error") is not False:
        return f"新凭证应未记账、未作废：{head}"[:240]
    if str(head.get("checker") or "") != "" or str(head.get("cashier") or "") != "":
        return f"新凭证应未审核、未出纳签字：{head}"[:240]
    if str(head.get("maker") or "").strip() != env.operator_name.strip():
        return f"新凭证制单人应为本操作员，实际 {head.get('maker')}"
    if str(head.get("source_system") or "").strip() not in ("", "GL"):
        return f"新凭证应是总账来源，实际 source_system {head.get('source_system')}"
    for name in _ORIGIN_KEYS:
        value = str(head.get(name) or "").strip()
        if value and not (name == "out_no" and _own_out_no(value, source_out)):
            return f"新凭证的 {name} 应为空（不能带走来源关联），实际 {head.get(name)}"
    return ""


def _own_out_no(value: str, source_out: str) -> bool:
    # 凭证导入给总账凭证编自己的外部业务号（GL 计数），不是源凭证的号就不算带走来源关联。
    return value.startswith("GL") and value != source_out


def _new_problem(env: Env, source: dict, new: dict) -> str:
    source_out = str((source.get("voucher") or {}).get("out_no") or "").strip()
    bad = _head_problem(env, new.get("voucher") or {}, source_out)
    if bad:
        return bad
    src_lines, new_lines = source.get("lines") or [], new.get("lines") or []
    if not src_lines or len(src_lines) != len(new_lines):
        return f"新凭证 {len(new_lines)} 行，源凭证 {len(src_lines)} 行"
    for index, (one, two) in enumerate(zip(src_lines, new_lines, strict=True), start=1):
        bad = _line_problem(one, two, index)
        if bad:
            return bad
    return ""


def _drop_all(env: Env, keys: list[GlKey]) -> str:
    # 新凭证、测试自己建的源凭证都未审核：作废后删除；删不掉的列出来（读取不是 404）。
    left = []
    for key in keys:
        for op in ("void", "delete"):
            _send(env, op, _ident(key))
        if _send(env, "load", _ident(key))[0] != 404:
            left.append(f"{key.sign}-{key.no}")
    return "清理未完成，残留：" + "、".join(left) if left else ""


def _dry_problem(env: Env, src: GlKey) -> str:
    status, payload = _send(env, "copy", {**_ident(src), "copies": 2, "dry_run": True})
    if status != 200 or payload.get("dry_run") is not True or payload.get("mode") != "validate":
        return f"预演复制应 200 validate，实际 {status} {payload.get('code')} {payload.get('mode')}"[:240]
    return ""


def _created(payload: dict, count: int) -> list[GlKey]:
    items = payload.get("created") if isinstance(payload.get("created"), list) else []
    try:
        keys = [gl_key(payload.get("period"), payload.get("sign"), one.get("no")) for one in items]
    except (ValueError, AttributeError) as exc:
        raise _Fail(f"复制响应没有合法的新凭证键：{payload}"[:240]) from exc
    if len(keys) != count or len({key.no for key in keys}) != count:
        raise _Fail(f"复制响应应有 {count} 个不同的新凭证号：{payload}"[:240])
    return keys


def _cash_problem(env: Env, spec: CaseSpec, key: GlKey, flows: int) -> str:
    year = env.today[:4]
    if _cell(env, spec, gl_sql("cash_rows", year, key)) != str(flows):
        return f"新凭证 {key.sign}-{key.no} 的现金流量行数应为 {flows}"
    if flows and _cell(env, spec, gl_sql("cash_sign", year, key)) != "1":
        return f"新凭证 {key.sign}-{key.no} 的现金流量没有补上凭证类别"
    return ""


def _check_copies(env: Env, spec: CaseSpec, src: GlKey, made: list[GlKey]) -> None:
    source = _load(env, src)
    bad = _dry_problem(env, src)
    if bad:
        raise _Fail(bad)
    payload = _must(*_send(env, "copy", {**_ident(src), "copies": 2}), 200, "复制")
    made.extend(_created(payload, 2))
    flows = sum(len(_flows(line)) for line in source.get("lines") or [])
    if flows == 0:
        raise _Fail("源凭证没有现金流量，用例前提不成立")
    for key in made:
        bad = _new_problem(env, source, _load(env, key)) or _cash_problem(env, spec, key, flows)
        if bad:
            raise _Fail(bad)


def _run(env: Env, body_name: str, check) -> str:
    src = _create(env, body_name)
    made: list[GlKey] = []
    problem = ""
    try:
        problem = check(src, made) or ""
    except _Fail as exc:
        problem = str(exc)
    left = _drop_all(env, made + [src])
    if problem:
        raise _Fail((problem + "；" + left if left else problem)[:240])
    if left:
        raise _Fail(left[:240])
    return f"{src.period}期 {src.sign}-{src.no} 复制 2 份，新凭证与源凭证一致，已删除"


def gl_copy_cycle(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    reason = cash_flow_na(env, spec)
    if reason:
        return "N/A", reason
    try:
        return "PASS", _run(env, "create_bank", lambda src, made: _check_copies(env, spec, src, made))
    except _Fail as exc:
        return "FAIL", str(exc)[:240]


def _void_check(env: Env, src: GlKey) -> str:
    _must(*_send(env, "void", _ident(src)), 200, "作废源凭证")
    status, payload = _send(env, "copy", _ident(src))
    if status != 409 or payload.get("code") != "state_mismatch":
        return _want(status, payload, 409, "复制作废凭证") or f"应 state_mismatch，实际 {payload.get('code')}"
    if "作废" not in str(payload.get("message") or ""):
        return f"409 的说明应提到作废：{payload.get('message')}"[:240]
    return ""


def gl_copy_void(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    try:
        _run(env, "create_transfer", lambda src, made: _void_check(env, src))
    except _Fail as exc:
        return "FAIL", str(exc)[:240]
    return "PASS", "作废凭证复制 409，已删除源凭证"


def _module_source(env: Env, spec: CaseSpec) -> GlKey | None:
    cell = first_cell(run_guarded(env, gl_module_sql(env.today[:4]), spec.name))
    return parse_key(cell) if cell else None


def _ar_copy(env: Env, src: GlKey, made: list[GlKey]) -> tuple[str, str]:
    source = _load(env, src)
    if not str((source.get("voucher") or {}).get("source_system") or "").strip():
        return "SKIP", "挑到的凭证不带来源系统"
    body = {**_ident(src), "voucher_date": env.today, "sign_to": gl_sign(SIGN_TRANSFER)}
    status, payload = _send(env, "copy", body)
    if status == 409 and "不能原样复制" in str(payload.get("message") or ""):
        return "N/A", str(payload.get("message"))[:200]
    _must(status, payload, 200, "复制模块生成的凭证")
    made.extend(_created(payload, 1))
    bad = _new_problem(env, source, _load(env, made[0]))
    if bad:
        raise _Fail(bad)
    return "PASS", f"{src.period}期 {src.sign}-{src.no} 复制为 {made[0].sign}-{made[0].no}，没有来源与外部业务号，已删除"


def gl_copy_ar_origin(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    try:
        src = _module_source(env, spec)
        if src is None:
            return "N/A", "账套没有模块生成的凭证"
        made: list[GlKey] = []
        try:
            verdict = _ar_copy(env, src, made)
        finally:
            left = _drop_all(env, made)
        if left:
            raise _Fail(left)
        return verdict
    except (_Fail, ValueError, RuntimeError) as exc:
        return "FAIL", str(exc)[:240]


GL_COPY_OPS = {"gl_copy_cycle": gl_copy_cycle, "gl_copy_void": gl_copy_void, "gl_copy_ar_origin": gl_copy_ar_origin}


def _custom(name: str) -> Step:
    return Step("custom", sql_name=name, id_from="none")


def gl_copy_cases() -> list[CaseSpec]:
    # 总账写彼此互斥（gl）；复制和新建一样按类别编号（new:gl:<类别>，默认银行付、转账转）。
    bank = frozenset(("gl", "new:gl:付"))
    transfer = frozenset(("gl", "new:gl:转"))
    bad = call(_COPY, (("period", "9"),), (), 400, "bad_request")
    return [
        CaseSpec("gl-voucher-copy", "复制凭证：带现金流量的银行凭证复制 2 份，新凭证未审核、总账来源、分录和现金流量与源凭证一致",
                 (), (_custom("gl_copy_cycle"),), True, data=BANK_DATA, tags=bank, routes=_ROUTES),
        CaseSpec("gl-voucher-copy-ar-origin", "复制凭证：模块生成的凭证复制成总账凭证，不带来源与外部业务号",
                 (), (_custom("gl_copy_ar_origin"),), True, data=GL_DATA, tags=transfer, routes=_ROUTES),
        CaseSpec("gl-voucher-copy-void", "复制凭证：作废凭证 409 state_mismatch",
                 (), (_custom("gl_copy_void"),), True, data=GL_DATA, tags=transfer, routes=_ROUTES),
        CaseSpec("gl-voucher-copy-bad-body", "复制凭证不带凭证号：登录前 400", (), (bad,), tags=frozenset(("probe",)),
                 routes=(_COPY,)),
    ]
