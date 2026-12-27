#!/usr/bin/env python3
"""禁止按消息文本作分支判定：扫描 C# 与 Python 生产代码中对异常/响应消息文本的比较。"""

from __future__ import annotations

import argparse
import ast
import json
import re
import sys
from pathlib import Path
from typing import NamedTuple

ROOT = Path(__file__).resolve().parents[2]
ALLOW_REL = "scripts/quality/msg-decision-allow.json"
SCRIPT_REL = "scripts/quality/check_msg_decision.py"
CS_ROOTS = ("co/bridge", "co/manager/src", "api/windows/src")
PY_ROOTS = ("api/u8co_api", "co/client", "events/u8co_events", "mcp/u8co_mcp")
SKIP_DIRS = {".git", "__pycache__", ".ruff_cache", ".venv", "venv", "node_modules", "out"}

_CS_METH = r"(?:StartsWith|EndsWith|Contains|IndexOf|LastIndexOf|Equals)"
_CS_ASSIGN = re.compile(r"\b(?:var|string)\s+([A-Za-z_]\w*)\s*=\s*[^;=]*(?:\.(?:Message|Error)\b|\breply\.Body\b|\bShare\()")
_CS_ERR_METH = re.compile(r"\b(?:BridgeException\s+\w+|bool\s+\w*(?:Error|Fail|Refus|Token|Ipc|Clash|Reject)\w*)\s*\(([^)]*)\)")
_CS_STR_PARAM = re.compile(r"\bstring\s+(text|body|err|error|message)\b")
_CS_CALL = re.compile(r"\b(?:Regex\.(?:IsMatch|Match|Matches)|(?:string|String)\.Equals|IsMatch|Match)\s*\(")
_CS_BASE_METH = re.compile(
    r"(?:\.(?:Message|Error)|\b(?:message|problem|ctext|audit))(?:\s*\?\?\s*[^),;]*\)+|\s*\)?)\s*\.\s*" + _CS_METH + r"\s*\("
)
_CS_BASE_EQ_R = re.compile(r"(?:\.(?:Message|Error)|\b(?:message|ctext|audit))\s*(?:==|!=)\s*([^\s;)|&?,]+)")
_CS_BASE_EQ_L = re.compile(r"([^\s(;)|&?,]+)\s*(?:==|!=)\s*(?:[A-Za-z_]\w*\.(?:Message|Error)|\b(?:message|ctext|audit))\b")
_CS_BASE_ARG = re.compile(r"\.(?:Message|Error)\b|\b(?:message|problem|ctext|audit)\b")

_PY_MSG_NAMES = frozenset({"message", "msg", "err_msg", "error_msg", "err_message", "error_message"})
_PY_ERR_NAMES = _PY_MSG_NAMES | frozenset({"err", "error", "exc", "reason"})
_PY_STR_METHODS = frozenset({"startswith", "endswith", "find", "index"})
_PY_STR_TRANSFORMS = frozenset({"strip", "lstrip", "rstrip", "lower", "upper", "casefold"})
_PY_RE_FUNCS = frozenset({"search", "match", "fullmatch", "findall"})


Finding = NamedTuple("Finding", [("file", str), ("line", int), ("rule", str), ("snippet", str)])


def _is_cs_prod(rel: str) -> bool:
    return rel.endswith(".cs") and "SelfTest" not in Path(rel).name and any(rel.startswith(p + "/") for p in CS_ROOTS)


def _is_py_prod(rel: str) -> bool:
    p = Path(rel)
    return p.suffix == ".py" and "tests" not in p.parts and not p.name.startswith("test_") and not p.name.endswith("_test.py") and any(rel.startswith(x + "/") for x in PY_ROOTS)


def _skip_cs_quote(line: str, i: int, quote: str, verbatim: bool) -> tuple[int, str]:
    start, n = i, len(line)
    while i < n:
        ch, nxt = line[i], line[i + 1] if i + 1 < n else ""
        if (verbatim and ch == '"' and nxt == '"') or (not verbatim and ch == "\\" and nxt):
            i += 2
        elif ch == quote:
            return i + 1, (quote + quote) if i == start else (quote + "_" + quote)
        else:
            i += 1
    return n, quote + "_" + quote


def _strip_cs_line(line: str, in_block: bool) -> tuple[str, bool]:
    out, i, n = [], 0, len(line)
    while i < n:
        ch, nxt = line[i], line[i + 1] if i + 1 < n else ""
        if in_block:
            in_block, i = (False, i + 2) if (ch == "*" and nxt == "/") else (True, i + 1)
        elif ch == "/" and nxt == "/":
            break
        elif ch == "/" and nxt == "*":
            in_block, i = True, i + 2
        elif ch == "@" and nxt == '"':
            i, masked = _skip_cs_quote(line, i + 2, '"', True)
            out.append("@" + masked)
        elif ch in ('"', "'"):
            i, masked = _skip_cs_quote(line, i + 1, ch, False)
            out.append(masked)
        else:
            out.append(ch)
            i += 1
    return "".join(out), in_block


def _call_args(code: str) -> list[str]:
    slices: list[str] = []
    for match in _CS_CALL.finditer(code):
        depth, i, n = 1, match.end(), len(code)
        while i < n and depth > 0:
            depth += (code[i] == "(") - (code[i] == ")")
            i += 1
        slices.append(code[match.end() : (i - 1 if depth == 0 else i)])
    return slices


def _has_non_empty_cmp(code: str, right_re: re.Pattern[str], left_re: re.Pattern[str]) -> bool:
    return any(m.group(1) not in ("null", '""', '@""') for pat in (right_re, left_re) for m in pat.finditer(code))


def _cs_matches_base(code: str, args: list[str]) -> bool:
    return bool(_CS_BASE_ARG.search(code) and (_CS_BASE_METH.search(code) or _has_non_empty_cmp(code, _CS_BASE_EQ_R, _CS_BASE_EQ_L) or any(_CS_BASE_ARG.search(p) for p in args)))


def _cs_matches_alias(code: str, var: str, args: list[str]) -> bool:
    if var not in code:
        return False
    pat = r"\b" + re.escape(var)
    if re.search(r"(?:\(\s*" + pat + r"\s*\?\?[^)]*\)|" + pat + r")\s*\)?\s*\.\s*" + _CS_METH + r"\s*\(", code):
        return True
    right_re = re.compile(pat + r"\s*(?:==|!=)\s*([^\s;)|&?,]+)")
    left_re = re.compile(r"([^\s(;)|&?,]+)\s*(?:==|!=)\s*" + pat + r"\b")
    return _has_non_empty_cmp(code, right_re, left_re) or any(re.search(pat + r"\b", part) for part in args)


def scan_cs_text(rel: str, text: str) -> list[Finding]:
    findings, aliases, pending, depth, in_block = [], {}, [], 0, False
    for idx, raw in enumerate(text.splitlines(), 1):
        code, in_block = _strip_cs_line(raw, in_block)
        meth = _CS_ERR_METH.search(code)
        if meth and not code.rstrip().endswith(";"):
            pending = [m.group(1) for m in _CS_STR_PARAM.finditer(meth.group(1))]
        depth += code.count("{") - code.count("}")
        if pending and "{" in code:
            aliases.update({name: depth for name in pending})
            pending = []
        aliases = {k: d for k, d in aliases.items() if d <= depth}
        assigned = _CS_ASSIGN.search(code)
        if assigned:
            aliases[assigned.group(1)] = depth
        args = _call_args(code) if _CS_CALL.search(code) else []
        if _cs_matches_base(code, args) or any(_cs_matches_alias(code, var, args) for var in aliases):
            findings.append(Finding(rel, idx, "CS-MSG-DECISION", raw.strip()))
    return findings


def _is_dict_ann(ann: ast.expr | None) -> bool:
    if isinstance(ann, ast.Name):
        return ann.id in ("dict", "Mapping", "MutableMapping")
    return _is_dict_ann(ann.value) if isinstance(ann, ast.Subscript) else isinstance(ann, ast.BinOp) and isinstance(ann.op, ast.BitOr) and (_is_dict_ann(ann.left) or _is_dict_ann(ann.right))


def _dict_params(fn: ast.FunctionDef | ast.AsyncFunctionDef) -> set[str]:
    names = {a.arg for a in (*fn.args.posonlyargs, *fn.args.args, *fn.args.kwonlyargs) if _is_dict_ann(a.annotation)}
    return names | {
        n.args[0].id for n in ast.walk(fn)
        if isinstance(n, ast.Call) and isinstance(n.func, ast.Name) and n.func.id == "isinstance" and len(n.args) == 2 and isinstance(n.args[0], ast.Name) and _is_dict_ann(n.args[1])
    }


def _is_msg_expr(node: ast.AST, dicts: set[str], aliases: set[str]) -> bool:
    if isinstance(node, ast.Name):
        return node.id not in dicts and (node.id.lower() in _PY_MSG_NAMES or node.id in aliases)
    if isinstance(node, ast.Attribute):
        return node.attr.lower() in _PY_MSG_NAMES
    if isinstance(node, ast.Subscript):
        return isinstance(node.slice, ast.Constant) and node.slice.value in ("message", "msg")
    if isinstance(node, ast.BoolOp):
        return any(_is_msg_expr(v, dicts, aliases) for v in node.values)
    if isinstance(node, ast.IfExp):
        return _is_msg_expr(node.body, dicts, aliases) or _is_msg_expr(node.orelse, dicts, aliases)
    return isinstance(node, ast.Call) and _is_msg_call(node, dicts, aliases)


def _is_msg_call(node: ast.Call, dicts: set[str], aliases: set[str]) -> bool:
    if isinstance(node.func, ast.Attribute):
        if node.func.attr == "get" and node.args:
            return isinstance(node.args[0], ast.Constant) and node.args[0].value in ("message", "msg")
        if node.func.attr in _PY_STR_TRANSFORMS:
            return _is_msg_expr(node.func.value, dicts, aliases)
    return isinstance(node.func, ast.Name) and node.func.id == "str" and bool(node.args) and _is_err_expr(node.args[0], dicts, aliases)


def _is_err_expr(node: ast.AST, dicts: set[str], aliases: set[str]) -> bool:
    if _is_msg_expr(node, dicts, aliases):
        return True
    return (isinstance(node, ast.Name) and node.id not in dicts and node.id.lower() in _PY_ERR_NAMES) or (
        isinstance(node, ast.Attribute) and node.attr.lower() in _PY_ERR_NAMES
    )


def _check_py_compare(node: ast.Compare, dicts: set[str], aliases: set[str]) -> bool:
    left = node.left
    for op, right in zip(node.ops, node.comparators):
        if isinstance(op, (ast.In, ast.NotIn)) and _is_msg_expr(right, dicts, aliases):
            return True
        if isinstance(op, (ast.Eq, ast.NotEq)):
            empty_l = isinstance(left, ast.Constant) and left.value in (None, "")
            empty_r = isinstance(right, ast.Constant) and right.value in (None, "")
            if (_is_msg_expr(left, dicts, aliases) and not empty_r) or (_is_msg_expr(right, dicts, aliases) and not empty_l):
                return True
            cjk = lambda n: isinstance(n, ast.Constant) and isinstance(n.value, str) and any("\u4e00" <= c <= "\u9fff" for c in n.value)
            if (_is_err_expr(left, dicts, aliases) and cjk(right)) or (_is_err_expr(right, dicts, aliases) and cjk(left)):
                return True
        left = right
    return False


def _check_py_call(node: ast.Call, dicts: set[str], aliases: set[str]) -> bool:
    if not isinstance(node.func, ast.Attribute):
        return False
    attr = node.func.attr
    if attr in _PY_STR_METHODS and _is_msg_expr(node.func.value, dicts, aliases):
        return True
    if attr in _PY_RE_FUNCS:
        arg = node.args[1] if isinstance(node.func.value, ast.Name) and node.func.value.id == "re" and len(node.args) >= 2 else (node.args[0] if node.args else None)
        return arg is not None and _is_msg_expr(arg, dicts, aliases)
    return False


def _walk_py(node: ast.AST, dicts: set[str], aliases: set[str], hit_lines: set[int]) -> None:
    if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
        dicts, aliases = dicts | _dict_params(node), set(aliases)
    elif isinstance(node, ast.Assign) and _is_msg_expr(node.value, dicts, aliases):
        aliases.update(t.id for t in node.targets if isinstance(t, ast.Name))
    elif isinstance(node, ast.AnnAssign) and node.value and isinstance(node.target, ast.Name) and _is_msg_expr(node.value, dicts, aliases):
        aliases.add(node.target.id)
    if (isinstance(node, ast.Compare) and _check_py_compare(node, dicts, aliases)) or (isinstance(node, ast.Call) and _check_py_call(node, dicts, aliases)):
        hit_lines.add(node.lineno)
    for child in ast.iter_child_nodes(node):
        _walk_py(child, dicts, aliases, hit_lines)


def scan_py_text(rel: str, text: str) -> list[Finding]:
    try:
        tree = ast.parse(text, filename=rel)
    except SyntaxError:
        return []
    lines, hits = text.splitlines(), set()
    _walk_py(tree, set(), set(), hits)
    return [Finding(rel, lineno, "PY-MSG-DECISION", lines[lineno - 1].strip()) for lineno in sorted(hits)]


def _iter_prod_files(root: Path) -> list[Path]:
    return [
        p for base in CS_ROOTS + PY_ROOTS if (root / base).is_dir() for p in sorted((root / base).rglob("*"))
        if p.is_file() and not any(part in SKIP_DIRS for part in p.parts) and (_is_cs_prod(p.relative_to(root).as_posix()) or _is_py_prod(p.relative_to(root).as_posix()))
    ]


def _load_allow(path: Path) -> tuple[int, list[dict[str, str]], list[str]]:
    if not path.is_file():
        return 0, [], [f"{ALLOW_REL}:0 MSG-ALLOW-MISSING 缺少豁免清单文件"]
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        return 0, [], [f"{ALLOW_REL}:0 MSG-ALLOW-BAD 豁免清单解析失败: {exc}"]
    max_count, entries = data.get("max_count"), data.get("entries")
    if not isinstance(max_count, int) or isinstance(max_count, bool) or max_count < 0 or not isinstance(entries, list):
        return 0, [], [f"{ALLOW_REL}:0 MSG-ALLOW-BAD 豁免清单须包含非负整数 max_count 与数组 entries"]
    errors = [
        f"{ALLOW_REL}:0 MSG-ALLOW-BAD 第 {i + 1} 条豁免缺少 file / contains / reason"
        for i, it in enumerate(entries)
        if not (isinstance(it, dict) and all(isinstance(it.get(k), str) and it[k].strip() for k in ("file", "contains", "reason")))
    ]
    valid = [{k: it[k] for k in ("file", "contains", "reason")} for it in entries if isinstance(it, dict) and all(isinstance(it.get(k), str) and it[k].strip() for k in ("file", "contains", "reason"))]
    if len(valid) > max_count:
        errors.append(f"{ALLOW_REL}:0 MSG-ALLOW-LIMIT 豁免条数 {len(valid)} 超过上限 max_count={max_count}（清单只减不增）")
    elif len(valid) < max_count:
        errors.append(f"{ALLOW_REL}:0 MSG-ALLOW-TIGHTEN 豁免条数已降至 {len(valid)}，请同步调小 max_count={max_count}")
    return max_count, valid, errors


def check_repo(root: Path, subset: list[str] | None = None, allow_path: Path | None = None) -> tuple[list[str], int]:
    _, entries, errors = _load_allow(allow_path or (root / ALLOW_REL))
    if errors:
        return errors, 0
    full = subset is None or ALLOW_REL in subset or SCRIPT_REL in subset
    targets = _iter_prod_files(root) if full else [root / r for r in subset if (_is_cs_prod(r) or _is_py_prod(r)) and (root / r).is_file()]
    scanned, used = {path.relative_to(root).as_posix() for path in targets}, set()
    for path in targets:
        rel = path.relative_to(root).as_posix()
        text = path.read_text(encoding="utf-8-sig" if rel.endswith(".cs") else "utf-8")
        for item in scan_cs_text(rel, text) if rel.endswith(".cs") else scan_py_text(rel, text):
            matched = next((i for i, e in enumerate(entries) if i not in used and e["file"] == item.file and e["contains"] in item.snippet), None)
            if matched is None:
                errors.append(f"{item.file}:{item.line} {item.rule} 禁止按消息文本作分支判定: {item.snippet}")
            else:
                used.add(matched)
    for i, entry in enumerate(entries):
        if (full or entry["file"] in scanned) and i not in used:
            errors.append(f"{entry['file']}:0 MSG-ALLOW-STALE 豁免条目已失效，请删除并调小 max_count: {entry['contains']}")
    return errors, len(used)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="检查生产代码是否按消息文本作分支判定")
    for flag, kw in (("--root", {"type": Path, "default": ROOT}), ("--allow", {"type": Path, "default": None}), ("--subset", {"nargs": "*", "default": None})):
        parser.add_argument(flag, **kw)
    args = parser.parse_args(argv)
    errors, allowed = check_repo(args.root, args.subset, args.allow)
    for line in errors:
        print(line)
    print(f"msg-decision FAIL {len(errors)}" if errors else f"msg-decision OK ({allowed} allowed)")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
