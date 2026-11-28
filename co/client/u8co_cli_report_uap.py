"""命令行：通用报表（U8 报表组件，低频）。由 u8co_cli_reports 并入。

report-uap catalog [--sub SA] [--q 名称] [--after X] [--limit N]
report-uap describe --report <报表标识或菜单编码> [--view ID]
report-uap run --report <…> [--view ID] [--filter 名=值]... [--all-pages] [--format json|csv]
三个子命令都另带 --acc --year --operator --date。

--filter 可重复：名=值；名=起..止 为区间（任一端可空）；名=a,b 为多选。
--format csv 输出表头（U8 列名）和数据行；还有下一页时在标准错误给出 --after。
"""

from __future__ import annotations

import argparse
import csv
import io
import sys
from typing import Any

from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_reports_uap import UapCatalogQuery, UapRunQuery


def add_commands(sub: Any) -> None:
    top = sub.add_parser("report-uap", help="通用报表（低频；常用报表用 report-* 专用命令）")
    inner = top.add_subparsers(dest="uap_command", required=True)
    catalog = inner.add_parser("catalog", help="报表目录")
    _add_auth(catalog)
    catalog.add_argument("--sub", default="", help="子系统标识，如 SA、IA")
    catalog.add_argument("--q", default="", help="按名称、菜单编码或标识查找")
    _page(catalog)
    describe = inner.add_parser("describe", help="过滤项、视图和列")
    _add_auth(describe)
    _report_args(describe)
    run = inner.add_parser("run", help="运行报表")
    _add_auth(run)
    _report_args(run)
    _run_args(run)


def _page(cmd: argparse.ArgumentParser) -> None:
    cmd.add_argument("--after", default="", help="上一页的 next")
    cmd.add_argument("--limit", type=int)


def _report_args(cmd: argparse.ArgumentParser) -> None:
    cmd.add_argument("--report", required=True, help="报表标识或菜单编码")
    cmd.add_argument("--view", default="", help="视图标识，缺省默认视图")


def _run_args(cmd: argparse.ArgumentParser) -> None:
    cmd.add_argument(
        "--filter", action="append", metavar="NAME=VALUE", help="过滤条件，可重复；起..止 为区间，a,b 为多选"
    )
    cmd.add_argument("--all-pages", action="store_true", help="按 next 读完所有页后一起输出")
    cmd.add_argument("--format", choices=("json", "csv"), default="json")
    _page(cmd)


def parse_filters(items: list[str] | None) -> dict[str, Any] | None:
    if items is None:
        return None
    filters: dict[str, Any] = {}
    for item in items:
        name, found, text = item.partition("=")
        if not found or not name:
            raise SystemExit("--filter 要写成 名=值")
        if name in filters:
            raise SystemExit(f"过滤项 {name} 重复；多选写成 名=a,b")
        filters[name] = _filter_value(text)
    return filters


def _filter_value(text: str) -> Any:
    low, found, high = text.partition("..")
    if found:
        return [low, high]
    return text.split(",") if "," in text else text


def to_csv(result: dict[str, Any]) -> str:
    """表头是 U8 列名；null 为空单元格，布尔写 true / false。"""
    out = io.StringIO()
    writer = csv.writer(out, lineterminator="\n")
    writer.writerow([column.get("name") for column in result.get("columns") or []])
    for row in result.get("rows") or []:
        writer.writerow([_cell(value) for value in row])
    return out.getvalue()


def _cell(value: object) -> object:
    if value is None:
        return ""
    if isinstance(value, bool):
        return "true" if value else "false"
    return value


def _run(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any] | str:
    query = UapRunQuery(parsed.report, parsed.view, parse_filters(parsed.filter), parsed.after, parsed.limit)
    run = client.report_uap_run_all if parsed.all_pages else client.report_uap_run
    result = run(call, query)
    if parsed.format != "csv":
        return result
    if result.get("next"):
        print(f"还有下一页：--after {result['next']}（或加 --all-pages）", file=sys.stderr)
    return to_csv(result)


def _cmd_uap(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any] | str:
    if parsed.uap_command == "catalog":
        query = UapCatalogQuery(parsed.sub, parsed.q, parsed.after, parsed.limit)
        return client.report_uap_catalog(call, query)
    if parsed.uap_command == "describe":
        return client.report_uap_describe(call, parsed.report, parsed.view)
    return _run(client, call, parsed)


HANDLERS = {"report-uap": _cmd_uap}
