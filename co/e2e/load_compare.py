"""单据读取比对：同一批单据在两份桥上各读一遍 vouchers/load，逐字段比较响应（含键的顺序）。只读。

改读取实现（组件读取换 SQL 读取）时用：在一个调试会话里先部署改动前的源码导出一份，再部署改动后的源码按同一批单据导出一份。

    python -m co.e2e.load_compare dump --out 目录A [--kinds 类型,类型] [--limit 200] [--operator-file 凭证]
    python -m co.e2e.load_compare dump --out 目录B --ids 目录A
    python -m co.e2e.load_compare diff 目录A 目录B

通道配置的选法同 session 命令。只调 vouchers/list 和 vouchers/load，账套和操作员只取通道配置里的测试账套和测试操作员。
导出的文件是账套里的单据内容，只留在本机，不提交。diff 退出码：0 没有差异；1 有差异；2 参数或通道状态不允许运行。
"""

from __future__ import annotations

import argparse
import json
import sys
from collections.abc import Iterator
from datetime import datetime
from decimal import Decimal, InvalidOperation
from pathlib import Path
from zoneinfo import ZoneInfo

from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_errors import U8CoError
from co.e2e import settings
from co.e2e.bridge_job import read_service_secret
from co.e2e.cases import load_operator
from co.e2e.lanelock import session_lock
from co.e2e.reconcile import account_refusal
from co.e2e.reconcile_fetch import Link, call_retry, common, route_path

# 读视图的单据类型（采购、库存）。
KINDS = (
    "purchase_order", "arrival", "purchase_return", "arrival_reject", "purchase_requisition",
    "purchase_in", "other_in", "other_out", "stock_opening", "product_in", "material_out", "sale_out",
    "transfer", "shape_change", "assembly", "disassembly", "transfer_request", "stock_check", "material_app",
)
_LIST_CAP = 20000
_EXAMPLES = 3


def spread(ids: list, limit: int) -> list:
    """按编号均匀取 limit 个，首尾都取。"""
    if len(ids) <= limit:
        return list(ids)
    step = (len(ids) - 1) / (limit - 1) if limit > 1 else 0
    return [ids[round(i * step)] for i in range(limit)]


def list_ids(link: Link, kind: str) -> list[int]:
    ids: list[int] = []
    after: object = None
    while len(ids) < _LIST_CAP:
        fields = common(link.call)
        fields.update({"type": kind, "limit": 200})
        if after is not None:
            fields["after"] = after
        page = call_retry(link, route_path("vouchers/list"), fields)
        ids.extend(item["id"] for item in page.get("items") or [])
        after = page.get("next")
        if not after:
            break
    return sorted(set(ids))


def load_one(link: Link, kind: str, doc_id: int) -> dict:
    fields = common(link.call)
    fields.update({"type": kind, "id": doc_id})
    try:
        return {"id": doc_id, "response": call_retry(link, route_path("vouchers/load"), fields)}
    except U8CoError as exc:
        return {"id": doc_id, "error": [exc.status, exc.code, exc.message]}


def _numeric_zero(value: object) -> bool:
    try:
        return Decimal(str(value)) == 0
    except (InvalidOperation, ValueError):
        return False


def _negative(value: object) -> bool:
    try:
        return Decimal(str(value)) < 0
    except (InvalidOperation, ValueError):
        return False


def _lower(row: dict) -> dict:
    return {str(k).lower(): v for k, v in row.items()}


def traits(response: dict) -> set[str]:
    """一张单据覆盖到的形态：红字、多行、批次、序列号、货位、已关闭、已审核、扩展自定义项。"""
    lines = [_lower(row) for row in response.get("lines") or []]
    head = _lower(response.get("head") or {})
    out = set()
    quantity = ("iquantity", "ipquantity", "itvquantity", "iavquantity", "fquantity")
    if any(_negative(row[k]) for row in lines for k in quantity if k in row):
        out.add("red")
    if len(lines) > 1:
        out.add("multi_line")
    if any(str(row.get(k) or "").strip() for row in lines for k in ("cbatch", "ctvbatch", "cavbatch")):
        out.add("batch")
    if any(row.get("serials") for row in lines):
        out.add("serials")
    if any(row.get("positions") for row in lines):
        out.add("positions")
    closers = ("ccloser", "cbcloser", "closer")
    if any(str(head.get(k) or "").strip() for k in closers) or any(
            str(row.get(k) or "").strip() for row in lines for k in closers):
        out.add("closed")
    if (response.get("state") or {}).get("verified") is True:
        out.add("verified")
    if any(k.startswith(("chdefine", "cbdefine")) and not _numeric_zero(v) and v != ""
           for row in [head, *lines] for k, v in row.items()):
        out.add("extradefine")
    return out


def differences(old: object, new: object, path: str = "") -> Iterator[tuple[str, str, str, str]]:
    """(类别, 路径, 旧值, 新值)。列表下标归并成 []；类别：missing / extra / value / type / count / order。"""
    if isinstance(old, dict) and isinstance(new, dict):
        yield from _dict_differences(old, new, path)
    elif isinstance(old, list) and isinstance(new, list):
        if len(old) != len(new):
            yield ("count", path + "[]", str(len(old)), str(len(new)))
        for a, b in zip(old, new):
            yield from differences(a, b, path + "[]")
    elif type(old) is not type(new):
        yield ("type", path, repr(old)[:60], repr(new)[:60])
    elif old != new:
        yield ("value", path, repr(old)[:60], repr(new)[:60])


def _dict_differences(old: dict, new: dict, path: str) -> Iterator[tuple[str, str, str, str]]:
    prefix = path + "." if path else ""
    for key in old:
        if key not in new:
            yield ("missing", prefix + key, repr(old[key])[:60], "")
        else:
            yield from differences(old[key], new[key], prefix + key)
    for key in new:
        if key not in old:
            yield ("extra", prefix + key, "", repr(new[key])[:60])
    if [k for k in old if k in new] != [k for k in new if k in old]:
        yield ("order", path or "(顶层)", "", "")


def compare_kind(old: list[dict], new: list[dict]) -> dict:
    """一个类型：张数、逐字节一致的张数、按（类别, 路径）归并的差异（张数和几个样例）、覆盖到的形态。"""
    after = {row["id"]: row for row in new}
    found: dict[tuple[str, str], dict] = {}
    covered: dict[str, int] = {}
    same = errors = 0
    for row in old:
        other = after.get(row["id"]) or {"error": "缺少"}
        errors += 1 if "error" in row else 0
        for name in traits(row.get("response") or {}):
            covered[name] = covered.get(name, 0) + 1
        if json.dumps(row, ensure_ascii=False) == json.dumps(other, ensure_ascii=False):
            same += 1
            continue
        for kind, path, a, b in set(differences(row, other)):
            item = found.setdefault((kind, path), {"docs": set(), "examples": []})
            item["docs"].add(row["id"])
            if len(item["examples"]) < _EXAMPLES:
                item["examples"].append(f"id={row['id']} {a} -> {b}")
    return {"docs": len(old), "same": same, "errors": errors, "covered": covered, "differences": found}


def report(results: dict[str, dict]) -> str:
    lines = ["| 类型 | 张数 | 一致 | 读取报错 | 覆盖 |", "| --- | --- | --- | --- | --- |"]
    for kind, got in results.items():
        covered = " ".join(f"{k}:{v}" for k, v in sorted(got["covered"].items()))
        lines.append(f"| {kind} | {got['docs']} | {got['same']} | {got['errors']} | {covered} |")
    for kind, got in results.items():
        for (what, path), item in sorted(got["differences"].items(), key=lambda pair: pair[0][1]):
            lines.append(f"- {kind} {what} `{path}`（{len(item['docs'])} 张）：" + "；".join(item["examples"]))
    return "\n".join(lines)


def _read(folder: Path) -> dict[str, list[dict]]:
    return {p.stem: json.loads(p.read_text(encoding="utf-8")) for p in sorted(folder.glob("*.json"))}


def _link(operator_file: str = "") -> Link:
    cfg = settings.conf()
    operator = load_operator(Path(operator_file or cfg.operator_file))
    client = U8CoClient(cfg.bridge_url, read_service_secret(Path(cfg.secret_file)), timeout=300)
    refusal = account_refusal(cfg, operator, client.health())
    if refusal:
        raise RuntimeError(refusal)
    today = datetime.now(ZoneInfo(cfg.timezone)).date().isoformat()
    return Link(client, U8Call(cfg.account, operator.year, operator.code, operator.password, today))


def dump(args: argparse.Namespace) -> int:
    chosen = [k for k in args.kinds.split(",") if k] or list(KINDS)
    earlier = _read(Path(args.ids)) if args.ids else None
    if earlier is not None:
        chosen = [k for k in earlier if not args.kinds or k in chosen]
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    with session_lock(False):
        link = _link(args.operator_file)
        for kind in chosen:
            ids = [r["id"] for r in earlier[kind]] if earlier is not None else spread(list_ids(link, kind), args.limit)
            rows = [load_one(link, kind, doc_id) for doc_id in ids]
            (out / (kind + ".json")).write_text(json.dumps(rows, ensure_ascii=False), encoding="utf-8")
            print(f"{kind}: {len(rows)} 张", flush=True)
    return 0


def diff(args: argparse.Namespace) -> int:
    old, new = _read(Path(args.old)), _read(Path(args.new))
    results = {kind: compare_kind(rows, new.get(kind) or []) for kind, rows in old.items()}
    print(report(results))
    return 1 if any(got["differences"] for got in results.values()) else 0


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="单据读取比对：两份桥的 vouchers/load 响应逐字段比较。")
    sub = parser.add_subparsers(dest="cmd", required=True)
    dumped = sub.add_parser("dump", help="读出一批单据写到目录")
    dumped.add_argument("--out", required=True)
    dumped.add_argument("--kinds", default="", help="逗号分隔，缺省全部读视图的类型")
    dumped.add_argument("--limit", type=int, default=200, help="每个类型最多几张（缺省 200，按编号均匀取）")
    dumped.add_argument("--ids", default="", help="按这个导出目录里的单据再读一遍")
    dumped.add_argument("--operator-file", default="", help="换一个操作员的凭证文件（如权限受限的），缺省取通道配置")
    compared = sub.add_parser("diff", help="比较两个导出目录")
    compared.add_argument("old")
    compared.add_argument("new")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    try:
        return dump(args) if args.cmd == "dump" else diff(args)
    except (RuntimeError, OSError, ValueError, U8CoError) as exc:
        print(f"不能运行（{type(exc).__name__}）：" + str(exc)[:300], file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
