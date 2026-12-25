"""用例的根模块：谁构建它、谁执行它的步骤、步骤里按名字取用的正文构造器和回读 SQL、挑单 SQL、失败补偿（见 case_deps）。

直接读执行层的登记表（runner、steps、ops_run、picks、wiring），与真正运行时取到的是同一批函数；不连服务器，不执行步骤。
"""

from __future__ import annotations

import re
import sys
from collections.abc import Callable, Iterable, Mapping
from functools import lru_cache, partial
from types import CodeType, FrameType

from co.e2e.case_deps import HUBS, PKG, Graph, Roots
from co.e2e.casespec import arap_gen_readback_sql, arap_gen_run, flow_read_sql, ops_run, picks, returns_misc_readback_sql, runner, steps, wiring
from co.e2e.casespec.catalog import build_cases
from co.e2e.casespec.model import CaseSpec, Step

_BUILDERS = (steps.BUILDERS, steps.FLOW_BUILDERS, steps.CORE_BUILDERS, steps.CUSTOM_BUILDERS, steps.EDIT_BUILDERS)
_READBACKS = (returns_misc_readback_sql.CUSTOM_READBACK, arap_gen_readback_sql._READBACK, flow_read_sql._READBACK)
_BY_BUILDER = frozenset(("create", "apply"))
_BY_READER = frozenset(("stash", "pred"))

_WORD = re.compile(r"[a-z][a-z0-9_]*")

Funcs = list[Callable]


# ---- 函数属于哪些模块 ----


def _inner(func: object) -> list[object]:
    """partial、装饰器和闭包里包着的函数。"""
    if isinstance(func, partial):
        return [func.func, *func.args, *func.keywords.values()]
    cells = [cell.cell_contents for cell in getattr(func, "__closure__", None) or () if cell.cell_contents is not func]
    wrapped = getattr(func, "__wrapped__", None)
    return cells + ([wrapped] if wrapped is not None else [])


def modules_of(func: object) -> set[str]:
    found: set[str] = set()
    seen: set[int] = set()
    stack = [func]
    while stack:
        item = stack.pop()
        if id(item) in seen or not callable(item):
            continue
        seen.add(id(item))
        found.add(str(getattr(item, "__module__", "") or ""))
        stack.extend(_inner(item))
    return {name for name in found if name.startswith("co.")}


def table_owners(graph: Graph) -> dict[str, list[tuple[str, object, bool]]]:
    """{登记名: [(模块, 函数, 名字是否写在这个模块里)]}：在哪些模块自己的登记表里。"""
    out: dict[str, list[tuple[str, object, bool]]] = {}
    for name, source in graph.items():
        module = sys.modules.get(name)
        if module is None or not name.startswith(PKG + ".") or name in HUBS:
            continue
        for table in (vars(module).get(item) for item in source.defines):
            for key, func in table.items() if isinstance(table, dict) else ():
                if isinstance(key, str) and callable(func):
                    out.setdefault(key, []).append((name, func, key in source.constants))
    return out


# ---- 谁构建用例 ----


def _takes_args(code: CodeType) -> bool:
    return bool(code.co_argcount or code.co_kwonlyargcount or code.co_flags & 0x0C)


def _owners(frame: FrameType | None) -> tuple[set[str], set[str]]:
    """从构造点往外看调用栈：到第一个零参数函数为止都能影响用例内容；再往外只是经手。"""
    deep: set[str] = set()
    shallow: set[str] = set()
    current = deep
    while frame is not None and frame.f_code is not build_cases.__code__:
        name = str(frame.f_globals.get("__name__") or "")
        if name.startswith("co."):
            current.add(name)
            if not _takes_args(frame.f_code):
                current = shallow
        frame = frame.f_back
    return deep, shallow


def built_cases() -> tuple[list[CaseSpec], dict[str, tuple[set[str], set[str]]]]:
    """（登记表，{用例: (构建它的模块, 经手的模块)}）。同名用例多次构造（replace）的并起来。"""
    found: dict[str, tuple[set[str], set[str]]] = {}
    init = CaseSpec.__init__.__code__

    def watch(frame: FrameType, event: str, _arg: object) -> None:
        if event != "call" or frame.f_code is not init:
            return
        deep, shallow = _owners(frame.f_back)
        have = found.setdefault(str(frame.f_locals.get("name")), (set(), set()))
        have[0].update(deep)
        have[1].update(shallow)

    before = sys.getprofile()
    sys.setprofile(watch)
    try:
        specs = build_cases({})
    finally:
        sys.setprofile(before)
    return specs, found


# ---- 步骤、挑单、补偿 ----


def builders(name: str) -> Funcs:
    return [table[name] for table in _BUILDERS if name in table]


def readers(name: str) -> Funcs:
    return [read for has, read in wiring._READERS if has(name)] + [table[name] for table in _READBACKS if name in table]


def _handlers(step: Step) -> Funcs:
    handler = runner._HANDLERS.get(step.kind)
    table = {"core": arap_gen_run._OPS, "custom": ops_run._ops() if step.kind == "custom" else {}}.get(step.kind)
    if table is None:
        return [handler] if handler else []
    return [table[step.sql_name]] if step.sql_name in table else []


def step_funcs(step: Step) -> tuple[Funcs, str]:
    """（一步用到的函数，说不清的地方）。步骤字段里任何能当登记名解析的字符串都算上。"""
    funcs = _handlers(step)
    if not funcs:
        return [], f"步骤 {step.kind}/{step.sql_name} 找不到处理函数"
    if step.kind in _BY_BUILDER and not builders(step.sql_name):
        return [], f"正文构造器 {step.sql_name} 找不到"
    if step.kind in _BY_READER and not readers(step.sql_name):
        return [], f"回读 SQL {step.sql_name} 找不到"
    for text in dict.fromkeys((step.sql_name, step.code, *(str(value) for _key, value in step.fields))):
        funcs = funcs + builders(text) + readers(text)
    return funcs, ""


def pick_funcs() -> dict[str, Funcs]:
    out: dict[str, Funcs] = {key: [] for key in picks.pick_keys()}
    for key, func in picks.CORE_IDS + picks.CORE_TEXTS + picks.CUSTOM_TEXTS:
        out[key].append(func)
    for _lead, keys, _flags, func in picks._PACKS:
        for key in keys:
            out[key].append(func)
    return out


def _case_funcs(spec: CaseSpec, picked: Mapping[str, Funcs]) -> tuple[list[tuple[str, Callable]], str]:
    found: list[tuple[str, Callable]] = []
    for key in spec.needs:
        if key not in picked:
            return [], f"挑单键 {key} 找不到"
        found.extend((key, func) for func in picked[key])
    for step in spec.steps:
        funcs, problem = step_funcs(step)
        if problem:
            return [], problem
        texts = (step.kind, step.sql_name, *(str(value) for _key, value in step.fields))
        found.extend((text, func) for text in texts for func in funcs)
    cleanup = runner._CLEANUP.get(spec.name)
    return found + ([(spec.name, cleanup)] if cleanup else []), ""


def _own_keys(spec: CaseSpec) -> set[str]:
    """本用例自己放进 bag 的键（挑单、keep、stash、early）。"""
    kept = {step.code for step in spec.steps if step.kind in ("keep", "stash")}
    early = {step.early for step in spec.steps if step.early}
    return set(spec.needs) | kept | early | {key + "_all" for key in early}


def lenders(specs: list[CaseSpec]) -> dict[str, set[str]]:
    """{用例: 步骤里引用的 bag 键只由别的用例放进去时，那些用例}。串行跑时各用例共用一个 bag。"""
    own = {spec.name: _own_keys(spec) for spec in specs}
    makers: dict[str, set[str]] = {}
    for name, keys in own.items():
        for key in keys:
            makers.setdefault(key, set()).add(name)
    out: dict[str, set[str]] = {}
    for spec in specs:
        used = {step.id_from.removeprefix("bag:") for step in spec.steps if step.id_from.startswith("bag:")}
        used |= {word for step in spec.steps if step.kind == "pred" for word in _WORD.findall(step.code)}
        out[spec.name] = {maker for key in used - own[spec.name] for maker in makers.get(key, ())}
    return out


def _with_lenders(found: dict[str, Roots], lent: Mapping[str, set[str]]) -> dict[str, Roots]:
    out = {}
    for name, root in found.items():
        others = [found[item] for item in lent[name]]
        out[name] = Roots(root.deep.union(*(item.deep for item in others)), root.shallow.union(*(item.shallow for item in others)), root.doubt)
    return out


def roots(graph: Graph) -> dict[str, Roots]:
    """登记表里每条用例的根模块。引用了别的用例留下的 bag 键时，连那些用例的根一起算。"""
    specs, built = built_cases()
    picked, tables = pick_funcs(), table_owners(graph)
    out: dict[str, Roots] = {}
    for spec in specs:
        deep, shallow = (set(part) for part in built.get(spec.name, (set(), set())))
        pairs, doubt = _case_funcs(spec, picked)
        for text, func in pairs:
            deep |= modules_of(func)
            for module, owned, literal in tables.get(text, ()):
                if owned is func:
                    (deep if literal else shallow).add(module)
        out[spec.name] = Roots(frozenset(deep), frozenset(shallow), doubt if deep else doubt or "看不出由哪个模块构建")
    return _with_lenders(out, lenders(specs))


@lru_cache(maxsize=1)
def names() -> dict[str, set[str]]:
    """{正文构造器、回读 SQL 的登记名: 所在模块}：用例代码里直接写名字取用时按它连边。"""
    found: dict[str, set[str]] = {}
    keys: Iterable[str] = {key for table in (*_BUILDERS, *_READBACKS) for key in table}
    for key in keys:
        found[key] = {module for func in builders(key) + readers(key) for module in modules_of(func)}
    return found
