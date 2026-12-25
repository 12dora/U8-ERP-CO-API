"""模块里哪些 import 只是汇总：把别的模块的登记表并进自己的表，或把别的模块的用例名单原样接到自己后面（见 case_deps）。

这样的 import 不让本模块的用例依赖对方：表里的函数由执行层按名字取用，名单里的用例各有自己的构建模块，都由 case_roots 逐条解析。
只认几种固定写法（字典展开、update、相加；零参数调用后相加或返回），其余用法都不算汇总。
"""

from __future__ import annotations

import ast
from collections.abc import Iterator
from dataclasses import dataclass, field

# 执行层按名字取函数的登记表的命名约定。别的名字（列清单、常量等）并进来也算依赖。
TABLES = ("_OPS", "_HANDLERS", "_BUILDERS", "_CLEANUP")
_JOIN = (ast.BinOp, ast.List, ast.Tuple, ast.Starred)
_COPY = frozenset(("dict", "list", "tuple"))


@dataclass
class Uses:
    """模块内各名字的用法。feeds：{名字: 并进了本模块的哪些表}；lists：只当用例名单接起来的名字；other：有别的用法的名字；
    inner：函数里才导入的 (模块, 名字)。"""

    local: dict[str, tuple[str, str]] = field(default_factory=dict)
    feeds: dict[str, set[str]] = field(default_factory=dict)
    lists: set[str] = field(default_factory=set)
    inner: set[tuple[str, str]] = field(default_factory=set)
    other: set[str] = field(default_factory=set)


def _locals(tree: ast.Module) -> dict[str, tuple[str, str]]:
    return {
        alias.asname or alias.name: (node.module or "", alias.name)
        for node in tree.body if isinstance(node, ast.ImportFrom) and not node.level
        for alias in node.names
    }


def _inner_imports(tree: ast.Module) -> set[tuple[str, str]]:
    top = {id(node) for node in tree.body}
    found = (node for node in ast.walk(tree) if isinstance(node, ast.ImportFrom) and id(node) not in top)
    return {(node.module or "", alias.name) for node in found for alias in node.names}


def _is_copy(node: ast.AST) -> bool:
    return isinstance(node, ast.Call) and isinstance(node.func, ast.Name) and node.func.id in _COPY


def _names(node: ast.AST, chain: tuple[ast.AST, ...] = ()) -> Iterator[tuple[ast.Name, tuple[ast.AST, ...]]]:
    """（读取的名字，从外到内的上级节点）。"""
    if isinstance(node, ast.Name):
        yield node, chain
        return
    for child in ast.iter_child_nodes(node):
        yield from _names(child, (*chain, node))


def _update_target(node: ast.stmt) -> str:
    """`表.update(…)` 里的表名，别的语句返回空串。"""
    call = node.value if isinstance(node, ast.Expr) else None
    if isinstance(call, ast.Call) and isinstance(call.func, ast.Attribute) and call.func.attr == "update" and isinstance(call.func.value, ast.Name):
        return call.func.value.id
    return ""


def _targets(node: ast.stmt) -> set[str]:
    if isinstance(node, ast.Assign) and all(isinstance(item, ast.Name) for item in node.targets):
        return {item.id for item in node.targets if isinstance(item, ast.Name)}
    if isinstance(node, (ast.AnnAssign, ast.AugAssign)) and isinstance(node.target, ast.Name):
        return {node.target.id}
    found = _update_target(node)
    return {found} if found else set()


def _merges(name: ast.Name, chain: tuple[ast.AST, ...]) -> bool:
    """顶层语句里名字只是被并进去：字典展开、相加、复制、update 的参数。"""
    below: ast.AST = name
    for node in reversed(chain[1:]):
        unpacked = isinstance(node, ast.Dict) and any(key is None and value is below for key, value in zip(node.keys, node.values))
        update = isinstance(node, ast.Call) and node is getattr(chain[0], "value", None) and below in node.args and bool(_update_target(chain[0]))
        if not (unpacked or update or isinstance(node, _JOIN) or _is_copy(node)):
            return False
        below = node
    return True


def _joins(name: ast.Name, chain: tuple[ast.AST, ...]) -> bool:
    """函数里零参数调用，结果只接进名单或直接返回。"""
    call = chain[-1]
    if not isinstance(call, ast.Call) or call.func is not name or call.args or call.keywords:
        return False
    allowed = (*_JOIN, ast.Return, ast.AugAssign, ast.FunctionDef)
    return all(isinstance(node, allowed) or _is_copy(node) for node in chain[:-1])


def _top_level(uses: Uses, node: ast.stmt) -> None:
    targets = _targets(node)
    for name, chain in _names(node):
        if name.id in targets and not isinstance(name.ctx, ast.Load) or name.id == _update_target(node):
            continue
        if targets and _merges(name, chain):
            uses.feeds.setdefault(name.id, set()).update(targets)
        else:
            uses.other.add(name.id)


def scan(tree: ast.Module) -> Uses:
    uses = Uses(_locals(tree), inner=_inner_imports(tree))
    for node in tree.body:
        if isinstance(node, (ast.Import, ast.ImportFrom)):
            continue
        if not isinstance(node, ast.FunctionDef):
            _top_level(uses, node)
            continue
        for name, chain in _names(node):
            (uses.lists if chain and _joins(name, chain) else uses.other).add(name.id)
    return uses


class Aggregates:
    """整张图上的判断：一张表一路并下去，都没有被用例代码直接读取，才算只供执行层取用。"""

    def __init__(self, uses: dict[str, Uses], engine: set[str]) -> None:
        self._uses = {name: item for name, item in uses.items() if name not in engine}
        self._inner = {item for found in self._uses.values() for item in found.inner}
        self._importers: dict[tuple[str, str], list[tuple[str, str]]] = {}
        for module, item in self._uses.items():
            for local, (base, name) in item.local.items():
                self._importers.setdefault((base, name), []).append((module, local))
                # from 包 import 模块：对方可以用属性取到里面任何一张表。
                self._importers.setdefault((base + "." + name, "*"), []).append((module, local))

    def _only_registered(self, module: str, table: str, seen: set[tuple[str, str]]) -> bool:
        if (module, table) in seen:
            return True
        seen.add((module, table))
        uses = self._uses[module]
        package, _dot, short = module.rpartition(".")
        if table in uses.other or table in uses.lists or not table.endswith(TABLES):
            return False
        if (module, "*") in self._importers or self._inner & {(module, table), (package, short)}:
            return False
        onward = [(module, item) for item in uses.feeds.get(table, ())] + self._importers.get((module, table), [])
        return all(self._only_registered(mod, name, seen) for mod, name in onward)

    def dropped(self, module: str) -> set[tuple[str, str]]:
        """本模块里只是汇总的 import：{(来源模块, 名字)}。"""
        uses = self._uses.get(module)
        if uses is None:
            return set()
        out = set()
        for local, origin in uses.local.items():
            if local in uses.other:
                continue
            tables = uses.feeds.get(local, set())
            if (origin[1].endswith(TABLES) if tables else local in uses.lists) and all(self._only_registered(module, table, set()) for table in tables):
                out.add(origin)
        return out
