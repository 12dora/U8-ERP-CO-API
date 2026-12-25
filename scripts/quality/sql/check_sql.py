#!/usr/bin/env python3
"""SQL 门禁：收集源码里的 SQL，交给 ScriptDom 解析并对照库结构快照，按「路径:行 规则 说明」报告。

由 scripts/check-quality.sh 调用，也可以单独运行：
  python3 scripts/quality/sql/check_sql.py [--list-unchecked]
规则和看不到的范围见 CONTRIBUTING.md 第 3 节。
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import subprocess
import sys
import tempfile
import time
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parents[1])]

import read_cs  # noqa: E402
import read_py  # noqa: E402
import read_sql  # noqa: E402
from parts import Hole, Lit, Program, Sql, looks_sql  # noqa: E402

ROOT = HERE.parents[2]
SNAPSHOT = "internal/sql-schema/u8.txt"
READERS = {".cs": read_cs.read, ".sql": read_sql.read, ".py": read_py.read}
FOLDERS = {
    ".cs": ("co/bridge",),
    ".sql": ("co/bridge/sql", "co/e2e", "scripts"),
    ".py": ("co/e2e", "co/client", "api/u8co_api", "api/scripts", "events/u8co_events", "mcp/u8co_mcp"),
}
_SKIP = {"tests", ".venv", "__pycache__"}
_EXEMPT = re.compile(r"SQL 豁免[:：]\s*(\S.*)")
_COMMENT = ("//", "--", "#")
_STARTER = re.compile(
    r"\s*(?:--[^\n]*\n\s*|/\*.*?\*/\s*)*;?\s*(?:select|update|insert|delete|merge|with(?!\s*\()|if|set|declare|exec|execute|create|drop|alter"
    r"|truncate|begin|while|print|use)\b", re.I | re.S)


def files_of(root: Path, suffix: str) -> dict[str, str]:
    """一种语言的全部被查文件：相对路径 → 内容。"""
    found = {f for folder in FOLDERS[suffix] for f in (root / folder).rglob("*" + suffix)}
    return {f.relative_to(root).as_posix(): f.read_text(encoding="utf-8-sig") for f in sorted(found)
            if not _SKIP & set(f.relative_to(root).parts) and "SelfTest" not in f.name}


def collect(root: Path, suffix: str) -> Program:
    """一种语言里的 SQL。"""
    return READERS[suffix](files_of(root, suffix))


def tools(root: Path) -> tuple[str, str]:
    """pwsh 和 ScriptDom 的位置；缺了由 scriptdom.sh 下载并核对 sha256。"""
    done = subprocess.run(["bash", str(root / "scripts/quality/sql/scriptdom.sh")], capture_output=True, text=True)
    sys.stderr.write(done.stderr)
    if done.returncode != 0:
        raise SystemExit("SQL 门禁的解析器不可用。")
    pwsh, library = done.stdout.split("\n")[:2]
    return pwsh, library


def whole(sql: Sql) -> bool:
    return isinstance(sql.parts[0], Lit) and _STARTER.match(sql.parts[0].text) is not None


def analyse(program: Program, snapshot: Path | None) -> list[dict]:
    """全部文本一次交给解析进程，返回与输入同序的结果。"""
    jobs = [{"parts": [[p.text, None] if isinstance(p, Lit) else [None, p.label] for p in sql.parts], "file": sql.path,
             "guards": sorted(program.guards.get(sql.path, ())), "whole": whole(sql)} for sql in program.found]
    pwsh, library = tools(ROOT)
    digest = hashlib.sha256(b"".join(f.read_bytes() for f in sorted(HERE.glob("*.cs"))) + library.encode()).hexdigest()[:16]
    with tempfile.TemporaryDirectory() as tmp:
        source, target = Path(tmp, "in.json"), Path(tmp, "out.json")
        source.write_text(json.dumps({"names": {p: sorted(n) for p, n in program.names.items()}, "links": {p: sorted(n) for p, n in program.links.items()}, "jobs": jobs}, ensure_ascii=False), encoding="utf-8")
        command = [pwsh, "-NoProfile", "-File", str(HERE / "sql-gate.ps1"), "-Library", library,
                   "-Cache", str(Path(library).parent / f"u8co-sql-gate-{digest}.dll"), "-InputPath", str(source), "-OutputPath", str(target)]
        if snapshot is not None:
            command += ["-Snapshot", str(snapshot)]
        done = subprocess.run(command, capture_output=True, text=True)
        if done.returncode != 0 or not target.is_file():
            sys.stderr.write(done.stdout + done.stderr)
            raise SystemExit("SQL 门禁的解析进程失败。")
        return json.loads(target.read_text(encoding="utf-8"))


def place(sql: Sql, part: int, offset: int) -> tuple[str, int]:
    """结果里的位置换成源码的（文件, 行）；落在空位上时用前面最近的常量。"""
    for index in range(part, -1, -1):
        one = sql.parts[index]
        if isinstance(one, Lit):
            text = one.text if index < part else one.text[:offset]
            return one.path, one.line + (text.count("\n") if one.lines else 0)
    return sql.path, sql.line


def judge(program: Program, results: list[dict]) -> tuple[list, list, int]:
    """（发现, 没有查到的常量, 常量数）。脏读只在同一组（C# 的类、别的语言的文件）里有写语句时算错。"""
    writing = {sql.group for sql, result in zip(program.found, results) if result["writes"]}
    found, seen, good = set(), {}, set()
    for sql, result in zip(program.found, results):
        mine = {(p.path, p.uid): p for p in sql.lits() if sql.script or looks_sql(p.text)}
        seen.update(mine)
        found |= {(*place(sql, i, 0), "SQL-CONCAT", f"调用方的文本 {p.label} 拼进了 SQL，应走参数或固定清单")
                  for i, p in enumerate(sql.parts) if isinstance(p, Hole) and p.unsafe}
        if result["ok"]:
            good |= set(mine)
            found |= {(*place(sql, part, offset), rule, message) for part, offset, rule, message in result["findings"]
                      if rule != "SQL-DIRTY" or sql.group in writing}
        elif result["error"][3]:
            part, offset, message, _ = result["error"]
            found.add((*place(sql, part, offset), "SQL-SYNTAX", message))
    return sorted(found), sorted((p.path, p.line, " ".join(p.text.split())[:100]) for key, p in seen.items() if key not in good), len(seen)


class Exemptions:
    """「SQL 豁免：理由」写在该行或紧邻的上方注释里；连续几行是同一条规则的发现时，写在第一行上面即可。"""

    def __init__(self, root: Path, found: list) -> None:
        self.root = root
        self.lines: dict = {}
        self.marked = {(path, line, rule) for path, line, rule, _ in found}

    def covers(self, path: str, line: int, rule: str) -> bool:
        lines = self.lines.setdefault(path, (self.root / path).read_text(encoding="utf-8-sig").splitlines())
        while 0 < line <= len(lines):
            match = _EXEMPT.search(lines[line - 1])
            if match:
                return len(match.group(1)) >= 6
            line -= 1
            if line < 1 or (path, line + 1, rule) not in self.marked and not lines[line - 1].lstrip().startswith(_COMMENT):
                return False
        return False


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="检查源码里的 T-SQL")
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--list-unchecked", action="store_true", help="列出没有查到的 SQL 常量")
    args = parser.parse_args(argv)
    began = time.time()
    snapshot: Path | None = args.root / SNAPSHOT
    if not snapshot.is_file():
        print(f"对象和列 SKIP 没有 {SNAPSHOT}（公开仓库不含库结构快照）")
        snapshot = None
    program = Program()
    with ProcessPoolExecutor(len(READERS)) as pool:
        for one in pool.map(collect, [args.root] * len(READERS), READERS):
            program.add(one)
    found, unchecked, total = judge(program, analyse(program, snapshot))
    exemptions = Exemptions(args.root, found)
    left = [row for row in found if not exemptions.covers(*row[:3])]
    for path, line, rule, message in left:
        print(f"{path}:{line} {rule} {message}")
    for path, line, text in unchecked if args.list_unchecked else []:
        print(f"{path}:{line} SQL-UNCHECKED {text}")
    print(f"SQL 常量 {total} 段，未查 {len(unchecked)}（--list-unchecked 列出），豁免 {len(found) - len(left)}，用时 {time.time() - began:.1f} 秒")
    print(f"sql FAIL {len(left)}" if left else "sql OK")
    return 1 if left else 0


if __name__ == "__main__":
    raise SystemExit(main())
