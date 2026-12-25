"""发运方式、付款条件、两张对照表档案各走一遍 新增 → 读取 → 修改 → 读取 → 删除 → 读取 404（都走 U8 官方 EAI）。
U8 不提供修改的对照表略去修改。

存货货位对照另建一条同存货的记录：删掉第一条后它必须还在（U8 的删除只删指定的那一条）。
另有两条只读用例：账套清单（meta/accounts）和自定义项设置（meta/fields 的 user_defines）。
依赖编码从测试账套挑（arc_contrast_sql），挑不到记 N/A。步骤 kind 为 "custom"，sql_name 是操作名（ARC_CONTRAST_OPS 并入 ops_run）。
用例中途失败时尽力删掉本用例建的记录。
"""

from __future__ import annotations

from co.client.u8co_errors import U8CoError
from co.e2e.casespec.arc_contrast_sql import arc_contrast_pick_sql
from co.e2e.casespec.arc_write_more import _cleanup, _expect, _send
from co.e2e.casespec.arc_write_more_sql import safe_part
from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke

_ROUTES = tuple("/v1/archives/" + op for op in ("create", "get", "update", "delete"))
_NAME = "u8co e2e"
_TITLES = (
    ("shipping_choice", "发运方式"),
    ("pay_condition", "付款条件"),
    ("voucher_rd_style", "单据类型与收发类别对照"),
    ("inventory_position", "存货货位对照"),
)


def plan(archive: str, picked: list[str]) -> tuple[list[tuple[str, dict]], dict]:
    """要新增的 (编码, fields)（第一条用来修改和删除，其余是同组记录）和第一条修改的 fields；U8 不提供修改的档案给空。"""
    if archive == "shipping_choice":
        return [(picked[0], {"name": _NAME + " 发运"})], {"name": _NAME + " 发运改"}
    if archive == "pay_condition":
        # 名称由 U8 按信用天数和优惠条件生成。
        changed = {"creditdays": 45, "discountdays1": 5, "discountrate1": 1}
        return [(picked[0], {"creditdays": 30})], changed
    if archive == "voucher_rd_style":
        return [(picked[0], {"cvrrcode": picked[1], "cvrscode": picked[2]})], {}
    first = (picked[0] + ":" + picked[1], {"iprior": 1})
    return [first, (picked[0] + ":" + picked[2], {"iprior": 2})], {}


# 档案 → fields 标签到 get 返回的表列名。
_COLUMNS = {
    "shipping_choice": {"name": "cSCName"},
    "pay_condition": {"creditdays": "iPayCreDays", "discountdays1": "iPayFaDays1", "discountrate1": "iPayFaRate1"},
    "voucher_rd_style": {"cvrrcode": "cVRRCode", "cvrscode": "cVRSCode"},
    "inventory_position": {"iprior": "iPrior"},
}


def _same(got: object, want: object) -> bool:
    if isinstance(want, int):
        try:
            return float(str(got)) == want
        except ValueError:
            return False
    return str(got or "").strip() == want


def _read_problem(env: Env, key: dict, wants: dict) -> str:
    status, got = _send(env, "get", key)
    bad = _expect(status, got, 200, "读取")
    if bad:
        return bad
    fields = {str(k).lower(): v for k, v in (got.get("fields") or {}).items()}
    for tag, want in wants.items():
        column = _COLUMNS[key["archive"]][tag]
        if not _same(fields.get(column.lower()), want):
            return f"读取 {column}={fields.get(column.lower())!r}，期望 {want!r}"
    return ""


def _change_problem(env: Env, key: dict, made: dict, changed: dict) -> str:
    bad = _read_problem(env, key, made)
    if bad or not changed:
        return bad
    status, payload = _send(env, "update", dict(key, fields=changed))
    return _expect(status, payload, 200, "修改") or _read_problem(env, key, changed)


def _delete_problem(env: Env, key: dict) -> str:
    status, payload = _send(env, "delete", key)
    bad = _expect(status, payload, 200, "删除")
    if bad or payload.get("deleted") is not True:
        return bad or "删除响应缺 deleted"
    status, payload = _send(env, "get", key)
    return _expect(status, payload, 404, "删除后读取")


def cycle_problem(env: Env, archive: str, rows: list[tuple[str, dict]], changed: dict) -> str:
    keys = [{"archive": archive, "code": code} for code, _fields in rows]
    for key, (_code, made) in zip(keys, rows, strict=True):
        status, payload = _send(env, "create", dict(key, fields=made))
        bad = _expect(status, payload, 200, "新增 " + key["code"])
        if bad:
            return bad
    bad = _change_problem(env, keys[0], rows[0][1], changed) or _delete_problem(env, keys[0])
    if bad:
        return bad
    for key, (_code, made) in zip(keys[1:], rows[1:], strict=True):
        bad = _read_problem(env, key, made) or _delete_problem(env, key)
        if bad:
            return "同组记录 " + key["code"] + "：" + bad
    return ""


def arc_contrast_cycle(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    archive = dict(step.fields)["archive"]
    cell = first_cell(run_guarded(env, arc_contrast_pick_sql(archive), spec.name)).strip()
    if cell == "":
        return "N/A", "测试账套里挑不到依赖档案或空闲编码"
    rows, changed = plan(archive, [safe_part(part) for part in cell.split("|")])
    problem = cycle_problem(env, archive, rows, changed)
    if problem:
        notes = [_cleanup(env, archive, code) for code, _fields in rows]
        return "FAIL", ("；".join(notes) + "；" + problem)[:240]
    return "PASS", f"{archive} {rows[0][0]}"


def meta_accounts(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    acc = auth_fields(env)["acc"]
    try:
        payload = env.client.account_sets([acc])
    except U8CoError as exc:
        return "FAIL", f"账套清单 {exc.status} {exc.code} {exc.message}"[:240]
    rows = payload.get("accounts") or []
    if [row.get("acc") for row in rows] != [acc] or not rows[0].get("name"):
        return "FAIL", "账套清单应只含本账套且带名称"
    years = rows[0].get("years") or []
    if not years or not years[-1].get("periods"):
        return "FAIL", "账套清单没有会计期间"
    return "PASS", f"{len(years)} 个年度"


def meta_user_defines(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    body = dict(auth_fields(env), user_defines=True, values=True)
    status, payload = invoke(env.client, "/v1/meta/fields", body)
    bad = _expect(status, payload, 200, "自定义项设置")
    if bad:
        return "FAIL", bad
    items = payload.get("user_defines") or []
    missing = [item for item in items if not item.get("id") or not item.get("class") or "values" not in item]
    if not items or missing:
        return "FAIL", "自定义项设置为空或缺 id、class、values"
    return "PASS", f"{len(items)} 项"


ARC_CONTRAST_OPS = {
    "arc_contrast_cycle": arc_contrast_cycle,
    "meta_accounts": meta_accounts,
    "meta_user_defines": meta_user_defines,
}


def _custom(op: str, fields: tuple = ()) -> tuple[Step, ...]:
    return (Step("custom", fields=fields, sql_name=op, id_from="none"),)


def contrast_cases() -> list[CaseSpec]:
    rows = []
    for archive, label in _TITLES:
        name = "archive-" + archive.replace("_", "-") + "-write"
        steps = _custom("arc_contrast_cycle", (("archive", archive),))
        rows.append(CaseSpec(name, label + "档案新增、读取、删除和 U8 提供的修改（EAI）", (), steps, True, routes=_ROUTES))
    rows.append(CaseSpec("meta-accounts", "账套清单含本账套的名称和会计期间", (), _custom("meta_accounts"), False,
                         routes=("/v1/meta/accounts",)))
    rows.append(CaseSpec("meta-fields-user-defines", "自定义项设置带档案值", (), _custom("meta_user_defines"), True,
                         routes=("/v1/meta/fields",)))
    return rows
