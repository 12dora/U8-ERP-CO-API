"""incoming 方式的经营管理查询：经身份绑定服务以调用者本人的 U8 操作员执行。"""

from __future__ import annotations

from typing import TYPE_CHECKING

from u8co_mcp import mgmt, person
from u8co_mcp.app_errors import ToolFailure, local_failure
from u8co_mcp.config import read_secret_file

if TYPE_CHECKING:
    from u8co_mcp.app import App


def mgmt_as_person(app: App, name: str, args: dict, granted: frozenset[str] | None) -> dict:
    """一次请求经身份绑定服务以调用者本人的 U8 操作员查询全部账套；多账套全有或全无，
    身份绑定服务任一账套不通过就整体失败，本服务不按账套拆分、不拼接结果。"""
    assert app.config is not None and app.config.mgmt is not None and app.api is not None
    proxy = app.config.mgmt.person_proxy
    if proxy is None or not app.incoming:
        # 配置解析已保证 incoming 必有 person_proxy；这里再兜底，绝不退回共用登录。
        raise local_failure("config_error", "经营管理查询没有配置身份绑定服务（mgmt.person_proxy）")
    try:
        route, accs, body = mgmt.person_request(app.config.mgmt, name, args, granted)
    except mgmt.MgmtArgsError as exc:
        raise local_failure("bad_arguments", str(exc), field=exc.field) from None
    service_token = read_secret_file(proxy.token_file, "身份绑定服务令牌")
    app.secrets.add(service_token)
    tokens = (service_token, app.tokens.token())
    try:
        return person.call(proxy, app.api.send, tokens, (accs, route, body))
    except person.ProxyFailure as failure:
        error = {k: app.clean(v) if isinstance(v, str) else v for k, v in failure.payload["error"].items()}
        raise ToolFailure({"status": failure.payload["status"], "error": dict(error, accounts=accs)}) from None
