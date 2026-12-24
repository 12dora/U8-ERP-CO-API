"""每日设置监视里的操作员权限自检：只读例外已开放的写入操作，操作员不存在、已停用或缺 U8 功能权限时推 down。

调 u8co-api 的 perm/check_operations（只读，不登录 U8）。监视配置没写 perm_check 时不做。一个操作员都没检查到也推 down。
不记状态：有问题每次都报，处理后自动恢复。
"""

from __future__ import annotations

from co.client.u8co_api_http import ApiEndpoint, resolve_api_token, resolve_api_url
from co.client.u8co_errors import U8CoError
from co.client.u8co_perm_check import check_operations, problem_lines
from co.e2e.settings_watch_conf import PermCheckConf

_SHOW = 3


def fetch(conf: PermCheckConf) -> dict:
    """调一次接口；失败抛 RuntimeError，消息不带地址和令牌。"""
    try:
        return check_operations(ApiEndpoint(resolve_api_url(conf.api_url), resolve_api_token(conf.token_file)))
    except U8CoError as exc:
        raise RuntimeError(f"u8co-api 返回 {exc.status} {exc.code}") from None
    except SystemExit:  # 原文带本机路径，不推给监控
        raise RuntimeError("API 地址或访问令牌文件不可用") from None


def verdict(ops, conf: PermCheckConf) -> tuple[str, str]:
    """(up / down, 消息)。没有登记依据的操作不算问题，用命令行 perm-check 查看。"""
    try:
        lines = problem_lines(ops.permissions(conf))
    except (RuntimeError, ValueError, KeyError, TypeError) as exc:
        return "down", "操作员权限自检失败：" + (str(exc)[:100] or type(exc).__name__)
    if not lines:
        return "up", "操作员权限无缺失"
    more = f" 等 {len(lines)} 项" if len(lines) > _SHOW else ""
    return "down", "操作员权限自检有问题：" + "；".join(lines[:_SHOW]) + more
