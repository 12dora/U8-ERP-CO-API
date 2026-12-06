"""销售发票行税额拆分修正命令：voucher-tax-fix --type sale_invoice --id N --file lines.json。
lines.json 是数组，每项 {"id": 发票行 AutoID, "imoney": 新无税金额, "expect": {"imoney": 当前无税金额}}。
--dry-run、--idempotency-key 由 u8co_cli_assist 统一加。由 u8co_cli_gl_arc 并入。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth, _loads, _read_file
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_tax_fix import TAX_FIX_KINDS, TaxFix, TaxFixLine


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser("voucher-tax-fix")
    _add_auth(cmd)
    cmd.add_argument("--type", required=True, choices=TAX_FIX_KINDS)
    cmd.add_argument("--id", required=True, type=int)
    cmd.add_argument("--file", required=True)


def _fix_from(parsed: argparse.Namespace) -> TaxFix:
    data = _loads(_read_file(parsed.file), "行文件")
    if not isinstance(data, list):
        raise SystemExit("行文件必须是 JSON 数组")
    lines = []
    for index, item in enumerate(data):
        if not isinstance(item, dict) or set(item) != {"id", "imoney", "expect"}:
            raise SystemExit(f"第 {index + 1} 行必须是 {{id, imoney, expect}}")
        expect = item["expect"]
        if not isinstance(expect, dict) or set(expect) != {"imoney"}:
            raise SystemExit(f"第 {index + 1} 行的 expect 必须是 {{imoney}}")
        lines.append(TaxFixLine(item["id"], item["imoney"], expect["imoney"]))
    return TaxFix(parsed.type, tuple(lines))


def _cmd_tax_fix(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.voucher_tax_fix(call, _fix_from(parsed))


HANDLERS = {"voucher-tax-fix": _cmd_tax_fix}
