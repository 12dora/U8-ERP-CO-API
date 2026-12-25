"""账套清单（GET meta/accounts）：调用方可用的账套及其名称、启用年度、本位币、会计期间和是否只读。"""

from __future__ import annotations

from collections.abc import Callable
from typing import Any

from fastapi import APIRouter, Depends, Request
from pydantic import BaseModel, ConfigDict, Field

from u8co_api.auth import Caller
from u8co_api.co_access import access_note, access_of
from u8co_api.co_service import bridge_of, ensure_co, is_read_only_account, read_unlogged, remember_user
from u8co_api.co_table import TAG_CO
from u8co_api.deps import current_caller as _caller

META_ACCOUNTS_ACTION = "co:meta/accounts"
META_ACCOUNTS_PATH = "/v1/co/meta/accounts"
META_ACCOUNTS_SUMMARY = "账套清单"
META_ACCOUNTS_HELP = (
    "列出调用方可用的账套：账套号、名称、启用年度、本位币、各年度的会计期间起止日期、是否只读。不需要账套和口令。"
    "只列本服务、令牌和桥三方都允许的账套。"
)


class MetaAccountsOut(BaseModel):
    model_config = ConfigDict(extra="allow")

    ok: bool = Field(description="是否读到账套清单")
    accounts: list[dict[str, Any]] = Field(
        description="每项含 acc、name、first_year、currency、read_only、years（每年含 year 和 periods：period、begin、end）"
    )


def register_meta_accounts(router: APIRouter, errors: dict, slot: Callable) -> None:
    router.add_api_route(
        META_ACCOUNTS_PATH,
        co_meta_accounts,
        methods=["GET"],
        response_model=MetaAccountsOut,
        responses=errors,
        summary=META_ACCOUNTS_SUMMARY,
        description=META_ACCOUNTS_HELP + "\n\n" + access_note(META_ACCOUNTS_ACTION),
        tags=[TAG_CO],
        operation_id="coMetaAccounts",
        dependencies=[Depends(slot)],
        openapi_extra={"x-u8co-access": access_of(META_ACCOUNTS_ACTION)},
    )


def co_meta_accounts(request: Request, caller: Caller = Depends(_caller)) -> dict[str, Any]:
    request.state.audit_action = META_ACCOUNTS_ACTION
    remember_user(request)
    ensure_co(request, caller, META_ACCOUNTS_ACTION)
    settings = request.app.state.settings
    allowed = [acc for acc in settings.accounts if caller.accounts is None or acc in caller.accounts]
    request.state.accs = allowed
    found: dict[str, dict[str, Any]] = {}
    for bridge, accounts in _by_bridge(request, allowed):
        result = read_unlogged(lambda: bridge.account_sets(accounts), "账套清单")
        for row in result.get("accounts") or []:
            # 桥只应返回问到的账套；多出的一律丢掉。
            if row.get("acc") in accounts:
                read_only = bool(row.get("read_only")) or is_read_only_account(settings, row["acc"])
                found[row["acc"]] = {**row, "read_only": read_only}
    request.state.outcome = "ok"
    return {"ok": True, "accounts": [found[acc] for acc in sorted(found)]}


def _by_bridge(request: Request, allowed: list[str]) -> list[tuple[Any, list[str]]]:
    """按服务各账套的桥分组（分流文件）。"""
    groups: dict[int, tuple[Any, list[str]]] = {}
    for acc in allowed:
        bridge = bridge_of(request, acc)
        groups.setdefault(id(bridge), (bridge, []))[1].append(acc)
    return list(groups.values())
