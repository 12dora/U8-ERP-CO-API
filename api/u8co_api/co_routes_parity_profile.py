"""U8 设置指纹（GET meta/settings_fingerprint）与单据画像（POST meta/parity_profile）路由。"""

from __future__ import annotations

from collections.abc import Callable
from typing import Annotated, Any

from fastapi import APIRouter, Depends, Query, Request

from u8co_api.auth import Caller
from u8co_api.co_access import access_note, access_of, may_read_stats
from u8co_api.co_models_parity_profile import (
    PARITY_PROFILE_HELP,
    PARITY_PROFILE_SUMMARY,
    SETTINGS_FP_HELP,
    SETTINGS_FP_SUMMARY,
    ParityProfileIn,
    ParityProfileOut,
    SettingsFingerprintOut,
    SettingsFingerprintQuery,
)
from u8co_api.co_service import allow_acc, bridge_of, ensure_co, read_unlogged, remember_user
from u8co_api.co_table import TAG_CO, CoRoute
from u8co_api.deps import current_caller as _caller
from u8co_api.errors import forbidden

SETTINGS_FP_ACTION = "co:meta/settings_fingerprint"
SETTINGS_FP_PATH = "/v1/co/meta/settings_fingerprint"

PARITY_PROFILE_ROUTES_TABLE = (
    CoRoute(
        "/v1/co/meta/parity_profile",
        "/v1/meta/parity_profile",
        ParityProfileIn,
        ParityProfileOut,
        PARITY_PROFILE_SUMMARY,
        PARITY_PROFILE_HELP,
        "coMetaParityProfile",
        "co:meta/parity_profile",
        TAG_CO,
    ),
)


def register_settings_fingerprint(router: APIRouter, errors: dict, slot: Callable) -> None:
    router.add_api_route(
        SETTINGS_FP_PATH,
        co_settings_fingerprint,
        methods=["GET"],
        response_model=SettingsFingerprintOut,
        responses=errors,
        summary=SETTINGS_FP_SUMMARY,
        description=SETTINGS_FP_HELP + "\n\n" + access_note(SETTINGS_FP_ACTION),
        tags=[TAG_CO],
        operation_id="coMetaSettingsFingerprint",
        dependencies=[Depends(slot)],
        response_model_exclude_none=True,
        openapi_extra={"x-u8co-access": access_of(SETTINGS_FP_ACTION)},
    )


def co_settings_fingerprint(
    request: Request,
    query: Annotated[SettingsFingerprintQuery, Query()],
    caller: Caller = Depends(_caller),
) -> dict[str, Any]:
    return run_settings_fingerprint(request, caller, query)


def run_settings_fingerprint(request: Request, caller: Caller, query: SettingsFingerprintQuery) -> dict[str, Any]:
    request.state.accs = [query.acc]
    request.state.audit_action = SETTINGS_FP_ACTION
    remember_user(request)
    ensure_co(request, caller, SETTINGS_FP_ACTION)
    # 明细是运维读取（全列设置行），只认信任项的 stats: true；摘要只给哈希，按普通读处理。
    if query.detail and not may_read_stats(caller.write, caller.read, caller.stats):
        raise forbidden("无权读取设置明细")
    allow_acc(request.app.state.settings, caller, query.acc)
    bridge = bridge_of(request, query.acc)
    params = _detail_params(query)
    return read_unlogged(lambda: bridge.settings_fingerprint(query.acc, params), "账套设置指纹")


def _detail_params(query: SettingsFingerprintQuery) -> dict[str, Any] | None:
    if not query.detail:
        return None
    params: dict[str, Any] = {"detail": True, "part": query.part}
    if query.offset is not None:
        params["offset"] = query.offset
    if query.limit is not None:
        params["limit"] = query.limit
    return params
