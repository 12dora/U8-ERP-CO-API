"""档案写入的两条放开项，核对库里的行并删除自己建的档案。

archive-inventory-long-code：按模板新增 60 个字符编码的存货 → Inventory、Inventory_Sub 各一行 → 读取 → 改规格 → 删除 → 读取 404。
archive-project-extra-columns：挑带额外栏目（可空或有缺省值）、没有子表的项目大类（现金流量项目排在最后），新增 → 改名、停用、
  启用 → 删除；账套另有带子表的大类时新增它的项目 409，库里不留行；现金流量已引用的项目删除（预演）409。挑不到带额外栏目的大类记 N/A。
步骤 kind 为 "custom"（ARC_OPEN_OPS 并入 ops_run）。
"""

from __future__ import annotations

import re

from co.e2e.casespec.arc_write_more import _cleanup, _expect, _send, _stamp
from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.testdata import value as td

_CODE_MAX = 60
_CLASS = re.compile(r"^[0-9A-Za-z]{1,2}\Z")
_PLAIN_CODE = re.compile(r"^[0-9A-Za-z]{1,30}\Z")
_COLUMN = re.compile(r"^\w{1,128}\Z")
_STD = "(N'I_id', N'citemcode', N'citemname', N'bclose', N'citemccode', N'iotherused')"
_CLASS_FROM = (
    "FROM dbo.fitem AS f WHERE f.ctable = N'fitemss' + f.citem_class AND f.citem_class <> N'ch'"
    " AND OBJECT_ID(N'dbo.' + f.ctable, N'U') IS NOT NULL AND OBJECT_ID(N'dbo.' + f.ctable + N'class', N'U') IS NOT NULL"
)
_SUB = "EXISTS (SELECT 1 FROM dbo.fitemstructure AS t WHERE t.citem_class = f.citem_class AND ISNULL(t.iSubItem, 0) <> 0)"
_REQUIRED = (
    "EXISTS (SELECT 1 FROM sys.columns AS c WHERE c.object_id = OBJECT_ID(N'dbo.' + f.ctable, N'U') AND c.is_nullable = 0"
    " AND c.is_identity = 0 AND c.is_computed = 0 AND c.default_object_id = 0 AND c.system_type_id <> 189"
    " AND c.name NOT IN (N'citemcode', N'citemname', N'bclose', N'citemccode'))"
)


def _cell(env: Env, spec: CaseSpec, body: str) -> str:
    return first_cell(run_guarded(env, "SET NOCOUNT ON;\n" + body + ";\n", spec.name)).strip()


def _done(env: Env, key: dict, problem: str, ok: str) -> tuple[str, str]:
    if problem:
        return "FAIL", (_cleanup(env, key["archive"], key["code"]) + "；" + problem)[:240]
    return "PASS", ok


def _delete(env: Env, key: dict) -> str:
    status, payload = _send(env, "delete", key)
    bad = _expect(status, payload, 200, "删除")
    if bad:
        return bad
    status, payload = _send(env, "get", key)
    return _expect(status, payload, 404, "删除后读取")


def _update(env: Env, key: dict, fields: dict) -> str:
    status, payload = _send(env, "update", dict(key, fields=fields))
    return _expect(status, payload, 200, "修改")


# ---- 存货长编码 ----


def _inventory_row(env: Env, spec: CaseSpec, code: str) -> str:
    """编码长度|扩展行数|规格；没有存货行返回空串。"""
    return _cell(env, spec, (
        "SELECT N'ROW:' + CONVERT(varchar(10), LEN(i.cInvCode)) + N'|'"
        " + CONVERT(varchar(10), (SELECT COUNT(*) FROM dbo.Inventory_Sub AS s WHERE s.cInvSubCode = i.cInvCode))"
        f" + N'|' + ISNULL(i.cInvStd, N'') AS v FROM dbo.Inventory AS i WHERE i.cInvCode = N'{code}'"
    ))


def _inventory_cycle(env: Env, spec: CaseSpec, key: dict) -> str:
    row = _inventory_row(env, spec, key["code"])
    if not row.startswith(f"{_CODE_MAX}|1|"):
        return "新增后库里 " + (row or "没有行")
    status, payload = _send(env, "get", key)
    bad = _expect(status, payload, 200, "读取") or _update(env, key, {"specs": "u8co e2e"})
    if bad:
        return bad
    row = _inventory_row(env, spec, key["code"])
    if row != f"{_CODE_MAX}|1|u8co e2e":
        return "修改后库里 " + (row or "没有行")
    bad = _delete(env, key)
    if bad:
        return bad
    return "删除后库里仍有存货行" if _inventory_row(env, spec, key["code"]) else ""


def arc_long_code(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    code = (_stamp() + "L" * _CODE_MAX)[:_CODE_MAX]
    key = {"archive": "inventory", "code": code}
    body = dict(key, fields={"name": "u8co e2e 长编码"}, template=td("archives.inventory.template"))
    status, payload = _send(env, "create", body)
    bad = _expect(status, payload, 200, "新增")
    if bad:
        return "FAIL", bad
    return _done(env, key, _inventory_cycle(env, spec, key), f"{_CODE_MAX} 个字符的存货编码新增、修改、删除")


# ---- 项目额外栏目 ----


def _pick_extra(env: Env, spec: CaseSpec) -> list[str]:
    return _cell(env, spec, (
        "SELECT TOP (1) N'ROW:' + f.citem_class + N'|' + s.cfield_name AS v FROM dbo.fitem AS f"
        f" JOIN dbo.fitemstructure AS s ON s.citem_class = f.citem_class AND s.cfield_name NOT IN {_STD}"
        " WHERE f.ctable = N'fitemss' + f.citem_class AND f.citem_class <> N'ch'"
        " AND COL_LENGTH(N'dbo.' + f.ctable, s.cfield_name) IS NOT NULL"
        " AND OBJECT_ID(N'dbo.' + f.ctable + N'class', N'U') IS NOT NULL"
        f" AND NOT {_SUB} AND NOT {_REQUIRED}"
        " ORDER BY CASE WHEN f.citem_class = N'98' THEN 1 ELSE 0 END, f.citem_class, s.cfield_name"
    )).split("|")


def _leaf(env: Env, spec: CaseSpec, cls: str) -> str:
    leaf = _cell(env, spec, (
        f"SELECT TOP (1) N'ROW:' + cItemCcode AS v FROM dbo.fitemss{cls}class WHERE bItemCend = 1 ORDER BY cItemCcode"
    ))
    return leaf if _PLAIN_CODE.fullmatch(leaf) else ""


def _item_row(env: Env, spec: CaseSpec, cls: str, item: str, column: str) -> str:
    """名称|分类|停用|额外栏目是否有值；没有行返回空串。"""
    return _cell(env, spec, (
        "SELECT N'ROW:' + citemname + N'|' + citemccode + N'|' + CONVERT(varchar(2), ISNULL(bclose, 0)) + N'|'"
        f" + CASE WHEN [{column}] IS NULL THEN N'null' ELSE N'default' END AS v"
        f" FROM dbo.fitemss{cls} WHERE citemcode = N'{item}'"
    ))


def _project_cycle(env: Env, spec: CaseSpec, key: dict, picked: tuple[str, str, str]) -> str:
    cls, column, leaf = picked
    item = key["code"].partition(":")[2]
    steps = (
        ({}, f"u8co e2e 项目|{leaf}|0|"),
        ({"name": "u8co e2e 改", "bclose": True}, f"u8co e2e 改|{leaf}|1|"),
        ({"bclose": False}, f"u8co e2e 改|{leaf}|0|"),
    )
    for fields, want in steps:
        bad = _update(env, key, fields) if fields else ""
        row = _item_row(env, spec, cls, item, column)
        if bad or not row.startswith(want):
            return bad or f"库里 {row or '没有行'} 期望 {want}"
    bad = _extra_write(env, spec, key, cls, column) or _delete(env, key)
    if bad:
        return bad
    return "删除后库里仍有项目行" if _item_row(env, spec, cls, item, column) else ""


def _extra_write(env: Env, spec: CaseSpec, key: dict, cls: str, column: str) -> str:
    """按列类型给额外栏目写一个值，经 get 读回。"""
    kind = _cell(env, spec, (
        "SELECT N'ROW:' + TYPE_NAME(system_type_id) AS v FROM sys.columns"
        f" WHERE object_id = OBJECT_ID(N'dbo.fitemss{cls}') AND name = N'{column}'"
    ))
    value = "2000-01-31" if "date" in kind else "1"
    bad = _update(env, key, {column: value})
    if bad:
        return bad
    status, payload = _send(env, "get", key)
    got = str(payload.get("fields", {}).get(column, ""))
    return _expect(status, payload, 200, "读回") or ("" if got.startswith(value) else f"额外栏目 {column} 读回 {got}")


def _sub_refused(env: Env, spec: CaseSpec) -> tuple[str, str]:
    """(失败原因, 说明)：带子表的大类新增 409。"""
    cls = _cell(env, spec, f"SELECT TOP (1) N'ROW:' + f.citem_class AS v {_CLASS_FROM} AND {_SUB} ORDER BY f.citem_class")
    leaf = _leaf(env, spec, cls) if _CLASS.fullmatch(cls) else ""
    if not leaf:
        return "", "；账套没有带子表的项目大类，拒绝路径未做"
    key = {"archive": "project", "code": cls + ":" + _stamp()}
    status, payload = _send(env, "create", dict(key, fields={"name": "u8co e2e 子表", "citemccode": leaf}))
    if status != 409 or payload.get("code") != "state_mismatch":
        return f"带子表的大类 {cls} 新增应 409，实际 {status} {payload.get('code')} {payload.get('message')}", ""
    status, payload = _send(env, "get", key)
    return _expect(status, payload, 404, "被拒后读取"), f"；带子表的大类 {cls} 新增 409"


def _cash_refused(env: Env, spec: CaseSpec) -> tuple[str, str]:
    """(失败原因, 说明)：现金流量已引用的项目删除 409；用预演，放行了也会回滚。"""
    item = _cell(env, spec, (
        "SELECT TOP (1) N'ROW:' + f.citemcode AS v FROM dbo.fitemss98 AS f"
        " WHERE EXISTS (SELECT 1 FROM dbo.GL_CashTable AS c WHERE c.cCashItem = f.citemcode) ORDER BY f.citemcode"
    ))
    if not _PLAIN_CODE.fullmatch(item):
        return "", "；没有被现金流量引用的项目，引用拒绝未做"
    status, payload = _send(env, "delete", {"archive": "project", "code": "98:" + item, "dry_run": True})
    if status != 409 or payload.get("code") != "state_mismatch":
        return f"现金流量引用的项目 98:{item} 删除应 409，实际 {status} {payload.get('code')} {payload.get('message')}", ""
    return "", f"；现金流量引用的项目 {item} 删除 409"


def arc_project_extra(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    picked = _pick_extra(env, spec)
    if len(picked) != 2 or not _CLASS.fullmatch(picked[0]) or not _COLUMN.fullmatch(picked[1]):
        return "N/A", "账套没有带可空额外栏目、且没有子表的项目大类"
    cls, column = picked
    leaf = _leaf(env, spec, cls)
    if not leaf:
        return "N/A", f"项目大类 {cls} 没有末级分类"
    key = {"archive": "project", "code": cls + ":" + _stamp()}
    status, payload = _send(env, "create", dict(key, fields={"name": "u8co e2e 项目", "citemccode": leaf}))
    bad = _expect(status, payload, 200, "新增")
    if bad:
        return "FAIL", bad
    problem = _project_cycle(env, spec, key, (cls, column, leaf))
    if problem:
        return _done(env, key, problem, "")
    refused, note = _sub_refused(env, spec)
    used, used_note = _cash_refused(env, spec)
    if refused or used:
        return "FAIL", (refused or used)[:240]
    return "PASS", f"大类 {cls}（额外栏目 {column}）新增、修改、删除{note}{used_note}"[:240]


ARC_OPEN_OPS = {"arc_long_code": arc_long_code, "arc_project_extra": arc_project_extra}


def arc_open_cases() -> list[CaseSpec]:
    cases = (
        ("archive-inventory-long-code", "60 个字符的存货编码新增、修改、删除", "arc_long_code",
         ("archives.inventory.template",), "arc:inventory"),
        ("archive-project-extra-columns", "带额外栏目的项目大类新增、修改、删除项目", "arc_project_extra", (), "arc:project"),
    )
    routes = tuple("/v1/archives/" + op for op in ("create", "get", "update", "delete"))
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, data=data,
                 tags=frozenset((tag,)), routes=routes, observe=True)
        for name, title, op, data, tag in cases
    ]
