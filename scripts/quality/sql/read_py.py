"""SQL 门禁：Python 里的 T-SQL。

读字符串表达式：常量、f 字符串、+ 拼接、str.format 和 %、值为字符串的模块常量（含从别的模块导入的）、只赋值一次的局部变量，
条件表达式的分支轮流取。其余部分当空位。用 sqlite3 的文件不看（那是 SQLite 的语法）。
"""

from __future__ import annotations

import ast
import re

from parts import MAX_READINGS, Hole, Lit, Program, Sql, guards_of, looks_sql

_STRINGS = (ast.Constant, ast.JoinedStr, ast.BinOp, ast.Call)
_PERCENT = re.compile(r"%(?:\((\w+)\))?[-#0 +]*\d*(?:\.\d+)?[srdif]")
_DEPTH = 40


class Module:
    """一个文件：模块常量、函数里只赋值一次的变量、导入的名字。"""

    def __init__(self, path: str, tree: ast.Module) -> None:
        self.path, self.tree = path, tree
        self.name = path.rsplit("/", 1)[-1][:-3]
        self.imports: dict = {}
        self.uses: set = set()
        self.strings: list = []
        self.docs: set = set()
        for node in ast.walk(tree):
            if isinstance(node, ast.ImportFrom):
                self.imports.update({a.asname or a.name: (node.module or "").rsplit(".", 1)[-1] for a in node.names})
                self.uses |= {a.name for a in node.names} | {(node.module or "").rsplit(".", 1)[-1]}
            elif isinstance(node, ast.Expr) and isinstance(node.value, ast.Constant):
                self.docs.add(id(node.value))
            elif isinstance(node, ast.Constant) and isinstance(node.value, str):
                self.strings.append(node.value)
        self.values = assigned(tree.body)


def assigned(body: list) -> dict:
    """这一层（含条件和循环里）只赋值一次、且初值是字符串表达式的名字。"""
    seen: dict = {}
    stack = list(body)
    while stack:
        node = stack.pop()
        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef, ast.Lambda)):
            continue
        targets = node.targets if isinstance(node, ast.Assign) else [getattr(node, "target", None)]
        for target in targets:
            if isinstance(target, ast.Name):
                seen.setdefault(target.id, []).append(node.value if isinstance(node, (ast.Assign, ast.AnnAssign)) else None)
        stack.extend(ast.iter_child_nodes(node))
    return {name: nodes[0] for name, nodes in seen.items() if len(nodes) == 1 and isinstance(nodes[0], (*_STRINGS, ast.IfExp))}


class Reader:
    def __init__(self, modules: list[Module]) -> None:
        self.modules = {m.name: m for m in modules}

    def expr(self, module: Module, local: dict, node: ast.AST, pick: int, depth: int = 0) -> list:
        """一个字符串表达式的第 pick 种读法。"""
        if depth > _DEPTH:
            return [Hole("…")]
        step = (module, local)
        if isinstance(node, ast.Constant):
            return [Lit(node.value, module.path, node.lineno, uid(node), node.end_lineno - node.lineno == node.value.count("\n"))
                    if isinstance(node.value, str) else Hole(str(node.value))]
        if isinstance(node, ast.JoinedStr):
            return [p for v in node.values for p in self.expr(*step, v, pick, depth + 1)]
        if isinstance(node, ast.FormattedValue):
            return self.expr(*step, node.value, pick, depth + 1)
        if isinstance(node, ast.IfExp):
            return self.expr(*step, node.orelse if pick % 2 else node.body, pick, depth + 1)
        if isinstance(node, ast.BinOp) and isinstance(node.op, ast.Add):
            return self.expr(*step, node.left, pick, depth + 1) + self.expr(*step, node.right, pick, depth + 1)
        if isinstance(node, ast.BinOp) and isinstance(node.op, ast.Mod):
            return [p for one in self.expr(*step, node.left, pick, depth + 1) for p in percent(one)]
        return self.named(module, local, node, pick, depth)

    def named(self, module: Module, local: dict, node: ast.AST, pick: int, depth: int) -> list:
        """名字和 "…".format(…)；{名字} 由解析一侧当空位。"""
        if isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute) and node.func.attr in ("format", "strip", "replace"):
            return self.expr(module, local, node.func.value, pick, depth + 1)
        if isinstance(node, ast.Name):
            if node.id in local:
                return self.expr(module, local, local[node.id], pick, depth + 1)
            owner, name = (module, node.id) if node.id in module.values else (self.modules.get(module.imports.get(node.id, "")), node.id)
        elif isinstance(node, ast.Attribute) and isinstance(node.value, ast.Name):
            owner, name = self.modules.get(node.value.id), node.attr
        else:
            owner, name = None, ""
        if owner is not None and name in owner.values:
            return self.expr(owner, {}, owner.values[name], pick, depth + 1)
        return [Hole(ast.unparse(node)[:60])]

    def collect(self, module: Module) -> list[Sql]:
        found: list = []
        self.walk((module, {}), module.tree, set(), found)
        return found

    def walk(self, where: tuple, node: ast.AST, used: set, found: list) -> None:
        """外层先读；常量已经在外层表达式（used）里读过的内层表达式不再单独读，只继续往里找。"""
        module, local = where
        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
            local = {**local, **assigned(node.body)}
        elif isinstance(node, _STRINGS) and id(node) not in module.docs and not (used and own_lits(node) & used):
            used = used | self.take(module, local, node, found)
        for child in ast.iter_child_nodes(node):
            self.walk((module, local), child, used, found)

    def take(self, module: Module, local: dict, node: ast.AST, found: list) -> set:
        used: set = set()
        seen: list = []
        for pick in range(MAX_READINGS):
            parts = [p for p in self.expr(module, local, node, pick) if isinstance(p, Hole) or p.text]
            if parts in seen or not any(isinstance(p, Lit) for p in parts):
                break
            seen.append(parts)
            sql = Sql(parts, module.path, node.lineno, module.path)
            if sql.is_sql():
                found.append(sql)
                used |= {p.uid for p in sql.lits() if p.path == module.path}
        return used


def uid(node: ast.AST) -> int:
    return node.lineno * 10000 + node.col_offset


def own_lits(node: ast.AST) -> set:
    return {uid(n) for n in ast.walk(node) if isinstance(n, ast.Constant) and isinstance(n.value, str)}


def percent(one) -> list:
    """% 格式的占位换成空位。"""
    if isinstance(one, Hole):
        return [one]
    out, at = [], 0
    for match in _PERCENT.finditer(one.text):
        out += [Lit(one.text[at:match.start()], one.path, one.line, one.uid), Hole(match.group(1) or f"%{len(out)}")]
        at = match.end()
    return [p for p in [*out, Lit(one.text[at:], one.path, one.line, one.uid)] if isinstance(p, Hole) or p.text]


def read(files: dict[str, str]) -> Program:
    modules = [Module(path, ast.parse(text)) for path, text in files.items() if "import sqlite3" not in text]
    reader = Reader(modules)
    program = Program()
    for module in modules:
        program.register(module.path, module.strings, {reader.modules[n].path for n in module.uses if n in reader.modules})
        if any(map(looks_sql, module.strings)):
            program.guards[module.path] = guards_of(files[module.path])
            program.found += reader.collect(module)
    return program
