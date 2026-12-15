"""命令行：accounts copy|refresh|delete|cleanup|adopt|list|job。由 u8co_cli_assist 登记，u8co_cli 分派。

一律经 u8co-api 服务（/v1/co/accounts/*，Bearer 令牌 + account_ops 权限）调用，绝不直连桥。
桥重启后若尚无 U8 登录且未配 sql.json，接口会返回 503 unavailable（提示「需先有一次 U8 登录」）。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_accounts import AccountCopySpec, U8CoAccountsApiClient
from co.client.u8co_api_http import add_api_args, resolve_api_token, resolve_api_url


def add_commands(sub: Any) -> None:
    root = sub.add_parser("accounts", help="测试账套维护（经 u8co-api：复制、刷新、删除、清理、收编、列表与任务）", allow_abbrev=False)
    inner = root.add_subparsers(dest="accounts_command", required=True)
    _add_copy(inner)
    _add_refresh(inner)
    _add_delete(inner)
    _add_cleanup(inner)
    _add_adopt(inner)
    _api_cmd(inner, "list", "列出已标记测试账套")
    job = _api_cmd(inner, "job", "查询账套维护任务状态")
    job.add_argument("--id", required=True, dest="job_id", help="异步任务 id")


def _api_cmd(inner: Any, name: str, help_text: str) -> argparse.ArgumentParser:
    cmd = inner.add_parser(name, help=help_text, allow_abbrev=False)
    add_api_args(cmd)
    return cmd


def _add_copy(inner: Any) -> None:
    cmd = _api_cmd(inner, "copy", "从来源账套复制新建测试账套")
    cmd.add_argument("--source", required=True, help="来源账套号（3 位数字）")
    cmd.add_argument("--target", required=True, help="新建的目标测试账套号（3 位数字）")
    cmd.add_argument("--name", default=None, help="目标账套名称（可选）")
    cmd.add_argument("--dry-run", action="store_true", help="预演并回滚 UFSystem 事务，返回执行计划")
    cmd.add_argument("--keep-operator", action="append", dest="keep_operators", help="从桥配置的来源账套复制权限的操作员编码（可重复）")
    cmd.add_argument("--wait", action="store_true", help="等待异步任务完成后返回最终状态")


def _add_refresh(inner: Any) -> None:
    cmd = _api_cmd(inner, "refresh", "按标记来源刷新测试账套")
    cmd.add_argument("--target", required=True, help="目标测试账套号（3 位数字）")
    cmd.add_argument("--dry-run", action="store_true", help="预演并回滚 UFSystem 事务，返回执行计划")
    cmd.add_argument("--keep-operator", action="append", dest="keep_operators", help="保留目标账套权限的操作员编码（可重复）")
    cmd.add_argument("--wait", action="store_true", help="等待异步任务完成后返回最终状态")


def _add_delete(inner: Any) -> None:
    cmd = _api_cmd(inner, "delete", "删除带标记的测试账套（或按失败任务记录清理残留）")
    cmd.add_argument("--target", required=True, help="目标测试账套号（3 位数字）")
    cmd.add_argument("--dry-run", action="store_true", help="预演并回滚 UFSystem 删除事务，返回执行计划")
    cmd.add_argument("--wait", action="store_true", help="等待异步任务完成后返回最终状态")


def _add_cleanup(inner: Any) -> None:
    cmd = _api_cmd(inner, "cleanup", "按失败或中断的任务 id 精确清理残留产物")
    cmd.add_argument("--job-id", required=True, dest="job_id", help="失败或中断的维护任务 id")
    cmd.add_argument("--dry-run", action="store_true", help="预演拟清理产物并回滚，不实际删除")
    cmd.add_argument("--wait", action="store_true", help="等待异步清理任务完成后返回最终状态")


def _add_adopt(inner: Any) -> None:
    cmd = _api_cmd(inner, "adopt", "收编已有测试账套并写入桥标记（须经 msdb.restorehistory 校验）")
    cmd.add_argument("--target", required=True, help="目标测试账套号（3 位数字）")
    cmd.add_argument("--source", required=True, help="来源账套号（3 位数字）")
    cmd.add_argument("--confirm", required=True, help="确认目标账套号（须与 --target 完全一致）")


def run_accounts(parsed: argparse.Namespace) -> dict[str, Any]:
    api_url = resolve_api_url(parsed.api_url).geturl()
    token = resolve_api_token(parsed.token_file)
    client = U8CoAccountsApiClient(api_url, token)
    return _dispatch(client, parsed)


def _dispatch(client: U8CoAccountsApiClient, parsed: argparse.Namespace) -> dict[str, Any]:
    sub = parsed.accounts_command
    if sub == "list":
        return client.account_list()
    if sub == "job":
        return client.account_job(parsed.job_id)
    if sub == "adopt":
        return client.account_adopt(parsed.target, parsed.source, parsed.confirm)
    if sub == "copy":
        res = client.account_copy(
            AccountCopySpec(
                source=parsed.source,
                target=parsed.target,
                name=parsed.name,
                dry_run=parsed.dry_run,
                keep_operators=parsed.keep_operators,
            )
        )
        return _maybe_wait(client, res, parsed.wait)
    if sub == "refresh":
        return _maybe_wait(client, client.account_refresh(parsed.target, parsed.dry_run, parsed.keep_operators), parsed.wait)
    if sub == "delete":
        return _maybe_wait(client, client.account_delete(parsed.target, parsed.dry_run), parsed.wait)
    if sub == "cleanup":
        return _maybe_wait(client, client.account_cleanup(parsed.job_id, parsed.dry_run), parsed.wait)
    raise SystemExit("未知的 accounts 子命令")


def _maybe_wait(client: U8CoAccountsApiClient, res: dict[str, Any], wait: bool) -> dict[str, Any]:
    if wait and isinstance(res.get("job_id"), str):
        return client.account_wait(res["job_id"])
    return res
