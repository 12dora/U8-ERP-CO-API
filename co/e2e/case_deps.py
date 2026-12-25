"""casespec 模块 → 可能受它影响的用例。依据代码本身推导，不维护对照表；说不清的一律算影响全部用例。

静态部分（本模块）：用 ast 读 co/ 下的模块，得到 import 图、字符串常量和存疑之处（动态导入、语法错误）。
运行时部分（case_roots.py）：登记表里每条用例由哪些模块构建、处理、挑单和补偿。
用例依赖 X：X 在它的根模块的 import 闭包里。闭包不穿过执行层（汇总登记表和人人都经过的步骤引擎），执行层自己改了影响全部用例。
"""

from __future__ import annotations

import ast
from collections.abc import Iterable, Mapping
from dataclasses import dataclass, field, replace
from functools import lru_cache
from pathlib import Path

from co.e2e.case_aggregate import Aggregates, Uses, scan
from co.e2e.kitpack import repo_root

PKG = "co.e2e.casespec"
CASE_DIR = "co/e2e/casespec/"
# 只做汇总的模块：import 几乎全部用例模块，按名字从里面取东西。
HUBS = frozenset(PKG + tail for tail in ("", ".catalog", ".wiring", ".samples"))
# 不执行用例、只决定选用例的模块，同样按影响全部处理。
SELECTORS = frozenset(PKG + tail for tail in (".coverage", ".coverage_families", ".coverage_infra", ".select"))
ENTRY = "co.e2e.run_e2e"
# 执行层按名字取用的登记表和分派函数，由 case_roots 逐条用例解析到具体模块。只引用这些名字不算执行层依赖。
REGISTRY = frozenset((
    "BUILDERS", "FLOW_BUILDERS", "CORE_BUILDERS", "CUSTOM_BUILDERS", "EDIT_BUILDERS", "CORE_HANDLERS", "LIST_OPS",
    "EDIT_PACKS", "CORE_PACKS", "CUSTOM_PACKS", "CORE_IDS", "CORE_TEXTS", "CUSTOM_TEXTS",
    "has_edit", "edit_sql", "has_core", "core_sql", "has_custom", "custom_sql", "flow_sql",
))
_CLEANUP = "_CLEANUP"
_DYNAMIC = frozenset(("import_module", "__import__", "exec", "eval"))


@dataclass
class Source:
    """一个模块的静态信息。imports：{模块: 取用的名字}，整个模块被引用时名字为 *。"""

    imports: dict[str, set[str]] = field(default_factory=dict)
    constants: set[str] = field(default_factory=set)
    defines: set[str] = field(default_factory=set)
    uses: Uses = field(default_factory=Uses)
    doubt: str = ""


Graph = Mapping[str, Source]


def _is_type_checking(node: ast.If) -> bool:
    test = node.test
    return (isinstance(test, ast.Name) and test.id == "TYPE_CHECKING") or (isinstance(test, ast.Attribute) and test.attr == "TYPE_CHECKING")


def _live_nodes(tree: ast.AST) -> Iterable[ast.AST]:
    """全部节点，不含 if TYPE_CHECKING 的分支（else 照算）。"""
    stack: list[ast.AST] = [tree]
    while stack:
        node = stack.pop()
        yield node
        stack.extend(node.orelse if isinstance(node, ast.If) and _is_type_checking(node) else ast.iter_child_nodes(node))


def _from_import(source: Source, node: ast.ImportFrom, known: frozenset[str]) -> None:
    if node.level:
        source.doubt = "相对导入"
        return
    base = node.module or ""
    for alias in node.names:
        full = base + "." + alias.name
        if full in known:
            source.imports.setdefault(full, set()).add("*")
        elif base in known:
            source.imports.setdefault(base, set()).add(alias.name)
        elif base.startswith(PKG):
            source.doubt = "找不到导入的模块 " + base


def _plain_import(source: Source, node: ast.Import, known: frozenset[str]) -> None:
    for alias in node.names:
        if alias.name in known:
            source.imports.setdefault(alias.name, set()).add("*")
        elif alias.name.startswith(PKG):
            source.doubt = "找不到导入的模块 " + alias.name


def _call_name(node: ast.Call) -> str:
    func = node.func
    return func.id if isinstance(func, ast.Name) else func.attr if isinstance(func, ast.Attribute) else ""


def _visit(source: Source, node: ast.AST, known: frozenset[str]) -> None:
    if isinstance(node, ast.ImportFrom):
        _from_import(source, node, known)
    elif isinstance(node, ast.Import):
        _plain_import(source, node, known)
    elif isinstance(node, ast.Constant) and isinstance(node.value, str):
        source.constants.add(node.value)
    elif isinstance(node, ast.Call):
        name = _call_name(node)
        if name in _DYNAMIC:
            source.doubt = "动态导入或执行 " + name
        elif name == "_make" and node.args and isinstance(node.args[0], (ast.JoinedStr, ast.BinOp)):
            source.doubt = "正文构造器的名字是拼出来的"


def _top_names(tree: ast.Module) -> set[str]:
    out: set[str] = set()
    for node in tree.body:
        targets = node.targets if isinstance(node, ast.Assign) else [node.target] if isinstance(node, (ast.AnnAssign, ast.AugAssign)) else []
        out.update(item.id for item in targets if isinstance(item, ast.Name))
    return out


def parse(text: str, known: frozenset[str]) -> Source:
    source = Source()
    try:
        tree = ast.parse(text)
    except (SyntaxError, ValueError):
        source.doubt = "语法错误"
        return source
    for node in _live_nodes(tree):
        _visit(source, node, known)
    source.defines = _top_names(tree)
    source.uses = scan(tree)
    return source


def module_name(path: str) -> str:
    return path.removesuffix(".py").removesuffix("/__init__").replace("/", ".")


def build_graph(texts: Mapping[str, str]) -> dict[str, Source]:
    """{仓库内路径: 源码} → {模块名: 静态信息}。"""
    named = {module_name(path): text for path, text in texts.items()}
    known = frozenset(named)
    return {name: parse(text, known) for name, text in named.items()}


def read_texts(root: Path) -> dict[str, str]:
    found = {}
    for path in sorted((root / "co").rglob("*.py")):
        rel = path.relative_to(root).as_posix()
        if "/tests/" not in rel:
            found[rel] = path.read_text(encoding="utf-8")
    return found


def engine_modules(graph: Graph) -> set[str]:
    """执行层：从回归入口出发的 import 闭包。汇总模块不展开；只引用登记表名字的边不算。"""
    seen: set[str] = set()
    stack = [ENTRY]
    while stack:
        name = stack.pop()
        if name in seen or name not in graph:
            continue
        seen.add(name)
        if name in HUBS:
            continue
        stack.extend(mod for mod, names in graph[name].imports.items() if not all(item in REGISTRY or item.endswith(_CLEANUP) for item in names))
    return seen | HUBS | SELECTORS


def without_aggregates(graph: Graph, engine: set[str]) -> dict[str, Source]:
    """去掉只是汇总的 import 边（case_aggregate）。"""
    whole = Aggregates({name: source.uses for name, source in graph.items() if name.startswith(PKG)}, engine)
    out = {}
    for name, source in graph.items():
        dropped = whole.dropped(name)
        kept = {mod: {item for item in items if (mod, item) not in dropped} for mod, items in source.imports.items()}
        out[name] = replace(source, imports={mod: items for mod, items in kept.items() if items})
    return out


# 执行层里不按名字取登记表的函数；从执行层引用别的名字的模块，视为会按名字取正文构造器或回读 SQL。
_PLAIN = frozenset(("auth_fields", "invoke", "finish_call", "focus_id", "resolve_token", "fire"))
_LOOKUP = frozenset(PKG + tail for tail in (
    ".steps", ".steps_sql", ".ops_run", ".arap_gen_run", ".runner", ".wiring", ".arap_gen_readback_sql", ".returns_misc_readback_sql", ".flow_read_sql",
))


def _looks_up(source: Source) -> bool:
    return any(names - _PLAIN for mod, names in source.imports.items() if mod in _LOOKUP)


def closure(graph: Graph, roots: Iterable[str], stop: set[str], extra: Mapping[str, set[str]]) -> set[str]:
    """根模块的依赖闭包（不含 stop）。extra：{登记名: 模块}；闭包里有模块按名字取构造器、回读 SQL 时，把闭包里出现的登记名也连上。"""
    seen = _reach(graph, roots, stop)
    while any(_looks_up(graph[name]) for name in seen):
        named = {mod for name in seen for text in graph[name].constants & extra.keys() for mod in extra[text]}
        if named <= seen | stop:
            break
        seen = _reach(graph, seen | named, stop)
    return seen


def _reach(graph: Graph, roots: Iterable[str], stop: set[str]) -> set[str]:
    seen: set[str] = set()
    stack = list(roots)
    while stack:
        name = stack.pop()
        if name in seen or name in stop or name not in graph:
            continue
        seen.add(name)
        stack.extend(graph[name].imports)
    return seen


@dataclass(frozen=True)
class Roots:
    """一条用例的根。deep 展开 import 闭包；shallow 只是经手汇总（零参数调用别的模块的登记函数），只算它自己。"""

    deep: frozenset[str]
    shallow: frozenset[str] = frozenset()
    doubt: str = ""


@dataclass(frozen=True)
class CaseIndex:
    engine: frozenset[str]
    deps: dict[str, frozenset[str]]
    doubts: tuple[str, ...]

    def cases_of(self, path: str) -> set[str] | None:
        """改动的 casespec 文件影响的用例；None 表示影响全部。"""
        name = module_name(path)
        if self.doubts or not path.endswith(".py") or name in self.engine:
            return None
        # 已删除的、新加而没有用例引用的模块都落在这里：没有用例依赖它，放不进去就算影响全部。
        return {case for case, deps in self.deps.items() if name in deps} or None


def build_index(graph: Graph, roots: Mapping[str, Roots], names: Mapping[str, set[str]]) -> CaseIndex:
    engine = engine_modules(graph)
    graph = without_aggregates(graph, engine)
    deps: dict[str, frozenset[str]] = {}
    doubts = []
    for case, root in roots.items():
        found = closure(graph, root.deep, engine, names)
        deps[case] = frozenset(found | root.shallow)
        unsure = next((f"{item} {graph[item].doubt}" for item in sorted(found) if graph[item].doubt), "")
        problem = root.doubt or unsure or ("" if deps[case] or root.deep & engine else "没有解析到任何模块")
        if problem:
            doubts.append(f"{case}：{problem}")
    return CaseIndex(frozenset(engine), deps, tuple(doubts))


@lru_cache(maxsize=1)
def live_index() -> CaseIndex:
    """当前工作区的索引。读代码或解析失败时抛 RuntimeError，由调用方按影响全部处理。"""
    from co.e2e import case_roots

    try:
        graph = build_graph(read_texts(repo_root()))
        return build_index(graph, case_roots.roots(graph), case_roots.names())
    except (OSError, UnicodeDecodeError, ImportError, AttributeError, LookupError, TypeError, ValueError) as exc:
        raise RuntimeError("推导用例依赖失败：" + type(exc).__name__) from exc
