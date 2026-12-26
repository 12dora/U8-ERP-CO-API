"""项目分类 `archive-project-category`、批次属性修改 `archive-batch-property-update`。"""

from __future__ import annotations

import re

from co.e2e.casespec.arc_write_more import _expect, _send
from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import rowcount
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded

_CLASS = re.compile(r"^[0-9A-Za-z]{1,2}\Z")
_RULE = re.compile(r"^[1-9]{2,}\Z")
_PLAIN = re.compile(r"^[0-9A-Za-z_\-.]{1,120}\Z")
_TEXT_PROPS = range(6, 10)
_BATCH_VALUE = "u8co e2e &<'"


def _cell(env: Env, spec: CaseSpec, body: str) -> str:
    return first_cell(run_guarded(env, "SET NOCOUNT ON;\n" + body, spec.name)).strip()


def _refused(env: Env, op: str, fields: dict, label: str) -> str:
    status, payload = _send(env, op, fields)
    if status != 409 or payload.get("code") != "state_mismatch":
        return f"{label}应 409，实际 {status} {payload.get('code')} {payload.get('message')}"
    return ""


def _ok(env: Env, op: str, fields: dict, label: str) -> str:
    status, payload = _send(env, op, fields)
    return _expect(status, payload, 200, label)


def _category(env: Env, spec: CaseSpec, cls: str, code: str) -> str:
    """名称|级次|末级；没有行返回空串。"""
    return _cell(env, spec, (
        "SELECT N'ROW:' + cItemCname + N'|' + CONVERT(varchar(3), iItemCgrade) + N'|'"
        f" + CONVERT(varchar(1), bItemCend) AS v FROM dbo.fitemss{cls}class WHERE cItemCcode = N'{code}'"
    ))


def _free_code(env: Env, spec: CaseSpec, cls: str, length: int) -> str:
    for digit in "9876543210":
        code = digit * length
        if not _category(env, spec, cls, code):
            return code
    return ""


def _category_cycle(env: Env, spec: CaseSpec, cls: str, top: str, child: str) -> str:
    upper = {"archive": "project_category", "code": f"{cls}:{top}"}
    lower = {"archive": "project_category", "code": f"{cls}:{child}"}
    name = {"name": "u8co e2e 分类"}
    steps = (
        lambda: _ok(env, "create", dict(upper, fields=name), "新增一级"),
        lambda: _ok(env, "create", dict(lower, fields=name), "新增下级"),
        lambda: "" if _category(env, spec, cls, top).endswith("|1|0") else "上级没有改为非末级",
        lambda: _refused(env, "delete", upper, "删除有下级的分类"),
        lambda: _ok(env, "update", dict(lower, fields={"name": "u8co e2e 改"}), "改名"),
        lambda: "" if _category(env, spec, cls, child) == "u8co e2e 改|2|1" else "下级分类的库内容不对",
        lambda: _ok(env, "delete", lower, "删除下级"),
        lambda: "" if _category(env, spec, cls, top).endswith("|1|1") else "上级没有改回末级",
        lambda: _ok(env, "delete", upper, "删除一级"),
    )
    for step in steps:
        bad = step()
        if bad:
            return bad
    return ""


def arc_project_category(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    picked = _cell(env, spec, (
        "SELECT TOP (1) N'ROW:' + citem_class + N'|' + crule AS v FROM dbo.fitem"
        " WHERE ctable = N'fitemss' + citem_class AND citem_class <> N'ch' AND LEN(crule) >= 2"
        " AND OBJECT_ID(N'dbo.' + ctable + N'class', N'U') IS NOT NULL ORDER BY citem_class"
    )).split("|")
    if len(picked) != 2 or not _CLASS.fullmatch(picked[0]) or not _RULE.fullmatch(picked[1]):
        return "N/A", "账套没有分类编码规则两级以上的项目大类"
    cls, rule = picked
    top = _free_code(env, spec, cls, int(rule[0]))
    if not top:
        return "N/A", f"项目大类 {cls} 没有空闲的一级分类编码"
    problem = _category_cycle(env, spec, cls, top, top + "9" * int(rule[1]))
    return ("FAIL", problem[:240]) if problem else ("PASS", f"大类 {cls} 分类新增两级、改名、删除")


def _others(column: str) -> dict[str, str]:
    """修改 column 时一并核对不被改动的列 → 直接写库的标记值：数值、日期和另一个文本属性。"""
    text = next(number for number in _TEXT_PROPS if f"cBatchProperty{number}" != column)
    return {"cBatchProperty1": "12.5", "cBatchProperty10": "'2020-01-02'", f"cBatchProperty{text}": "N'u8co-other'"}


def _batch_where(code: str) -> str:
    inventory, batch = code.split(":", 1)
    return f"cInvCode = N'{inventory}' AND cBatch = N'{batch}'"


def _batch_mark(env: Env, spec: CaseSpec, code: str, values: dict[str, str]) -> bool:
    """按 values 写这一行（NULL 清空），只在改到 1 行时返回真。"""
    pairs = ", ".join(f"{column} = {value}" for column, value in values.items())
    return rowcount(env, spec, (
        f"SET NOCOUNT ON;\nUPDATE dbo.AA_BatchProperty SET {pairs} WHERE {_batch_where(code)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )) == 1


def _batch_row(env: Env, spec: CaseSpec, code: str, column: str) -> str:
    """除 column 外的键列、自由项和批次属性现值。"""
    names = ["cInvCode", "cBatch", *(f"cFree{number}" for number in range(1, 11)),
             *(f"cBatchProperty{number}" for number in range(1, 11))]
    parts = ", N'|', ".join(name for name in names if name != column)
    return _cell(env, spec, f"SELECT N'ROW:' + CONCAT({parts}) AS v FROM dbo.AA_BatchProperty WHERE {_batch_where(code)}")


def _batch_pick(env: Env, spec: CaseSpec) -> tuple[str, str]:
    """(编码, 文本属性列)：十个自由项都为空、存货启用了该属性，且属性非必输、不定长、长度够写测试值、不做合法性检查。"""
    no_free = "".join(f" AND ISNULL(b.cFree{number}, N'') = N''" for number in range(1, 11))
    for number in _TEXT_PROPS:
        column = f"cBatchProperty{number}"
        picked = _cell(env, spec, (
            "SELECT TOP (1) N'ROW:' + b.cInvCode + N'|' + b.cBatch AS v FROM dbo.AA_BatchProperty AS b"
            f" JOIN dbo.Inventory_Sub AS s ON s.cInvSubCode = b.cInvCode AND s.bBatchProperty{number} = 1"
            f" WHERE 1 = 1{no_free}"
            f" AND {' AND '.join(f'b.{name} IS NULL' for name in _others(column))}"
            " AND NOT EXISTS (SELECT 1 FROM dbo.UserDef_Base AS u WHERE u.cClass = N'批次属性'"
            f" AND u.cDicDbName = N'{column}' AND (u.bCheckVal = 1 OR u.bInput = 1 OR u.bFixLength = 1"
            f" OR ISNULL(u.iLength, 0) BETWEEN 1 AND {len(_BATCH_VALUE) - 1})) ORDER BY b.cInvCode, b.cBatch"
        )).split("|")
        if len(picked) == 2 and all(_PLAIN.fullmatch(part) for part in picked):
            return ":".join(picked), column
    return "", ""


def _batch_set(env: Env, key: dict, column: str, wanted: str, before: dict) -> str:
    """写入一次并回读；返回问题描述，没有问题返回空串。"""
    bad = _ok(env, "update", dict(key, fields={column: wanted}), "修改")
    _, payload = _send(env, "get", key)
    got = payload.get("fields", {})
    if bad or got.get(column, "") != wanted:
        return bad or f"{column} 读回 {got.get(column)} 期望 {wanted}"
    changed = sorted(tag for tag in set(before) | set(got) if tag != column and before.get(tag) != got.get(tag))
    return "其他列被改动 " + ",".join(changed) if changed else ""


def arc_batch_property(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    code, column = _batch_pick(env, spec)
    if not code:
        return "N/A", "账套没有可修改文本批次属性的批次档案"
    key = {"archive": "batch_property", "code": code}
    status, payload = _send(env, "get", key)
    bad = _expect(status, payload, 200, "读取")
    if bad:
        return "FAIL", bad
    before = payload.get("fields", {})
    old = before.get(column, "")
    others = _others(column)
    if not _batch_mark(env, spec, code, others):
        return "FAIL", "写核对用的其他批次属性应改 1 行"
    problem = restored = ""
    try:
        _, payload = _send(env, "get", key)
        before = payload.get("fields", {})
        rest = _batch_row(env, spec, code, column)
        for wanted in (_BATCH_VALUE, ""):
            problem = problem or _batch_set(env, key, column, wanted, before)
            if not problem and _batch_row(env, spec, code, column) != rest:
                problem = f"写 {column} 后其他列被改动"
    finally:
        restored = _batch_set(env, key, column, old, before)
        if not _batch_mark(env, spec, code, dict.fromkeys(others, "NULL")):
            restored = restored or "核对用的批次属性没有还原"
    problem = problem or restored
    return ("FAIL", problem[:240]) if problem else ("PASS", f"批次档案的 {column} 修改、清空、还原，其余列不变")


ARC_PROJECT_OPS = {"arc_project_category": arc_project_category, "arc_batch_property": arc_batch_property}


def arc_project_cases() -> list[CaseSpec]:
    cases = (
        ("archive-project-category", "项目分类新增两级、改名、删除", "arc_project_category", "arc:project",
         ("create", "get", "update", "delete")),
        ("archive-batch-property-update", "批次属性修改、清空、还原", "arc_batch_property", "arc-read:batch_property",
         ("get", "update")),
    )
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=frozenset((tag,)),
                 routes=tuple("/v1/archives/" + route for route in routes), observe=True)
        for name, title, op, tag, routes in cases
    ]
