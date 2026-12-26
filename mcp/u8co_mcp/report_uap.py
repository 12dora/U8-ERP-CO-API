"""通用报表工具 u8_report_uap：定义和请求体。一个工具，action 选 catalog、describe、run，
对应 API 的 reports/uap/*。登录由 app 注入；过滤项和取值由 API 与桥校验。
"""

from __future__ import annotations

NAME = "u8_report_uap"
# run 没给 limit 时的每页行数：结果列多，缺省取小一些。
RUN_LIMIT = 50
# action → 可以带的参数（year、date 总可以带）。
_ARGS = {
    "catalog": ("sub", "q", "after", "limit"),
    "describe": ("report", "view"),
    "run": ("report", "view", "filters", "after", "limit"),
}
_LOGIN_ARGS = ("year", "date")


class ArgsError(ValueError):
    """参数组合不对。args[0] 是中文说明，field 是参数名。"""

    def __init__(self, message: str, field: str):
        super().__init__(message)
        self.field = field


def _text(description: str) -> dict:
    return {"type": "string", "minLength": 1, "maxLength": 512, "description": description}


def _properties() -> dict:
    return {
        "action": {
            "type": "string",
            "enum": list(_ARGS),
            "description": "catalog 查报表目录；describe 看过滤项、视图和列；run 运行报表",
        },
        "report": _text("describe、run 必填：报表标识（目录的 id）或菜单编码"),
        "view": _text("describe、run：视图标识，缺省默认视图"),
        "filters": {
            "type": "object",
            "description": "run：{过滤项名: 值}，名称取自 describe；值为字符串、数字、布尔、字符串数组（多选）或 [起, 止]",
        },
        "sub": _text("catalog：子系统标识，如 SA、ST、IA、CA、MO、GL"),
        "q": _text("catalog：按报表名称、菜单编码或标识查找"),
        "after": _text("catalog、run：上一页的 next；run 翻页时 report、view、filters 保持不变"),
        "limit": {
            "type": "integer",
            "minimum": 1,
            "maximum": 1000,
            "description": f"每页条数。run 缺省 {RUN_LIMIT}、最多 1000；catalog 缺省 200、最多 500",
        },
        "year": _text("四位账套库年度，缺省取配置"),
        "date": _text("登录日期 yyyy-MM-dd，缺省今天"),
    }


def tool() -> dict:
    return {
        "name": NAME,
        "title": "U8 通用报表",
        "description": (
            "使用 U8 报表组件运行任意 U8 报表。低频使用：常用报表请用 u8_read 调用专用的 reports/* 路由。"
            "顺序：action=catalog 查找报表 → describe 查看过滤项 → run。返回的列名是 U8 的列名。"
            "同一时间仅可运行一张，并有每分钟次数上限；rate_limited 时按 retry_after 秒后重试。"
        ),
        "inputSchema": {
            "type": "object",
            "properties": _properties(),
            "required": ["action"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": True, "openWorldHint": True},
    }


def build_call(args: dict) -> tuple[str, dict]:
    """工具参数 → (API 路由, 不含登录的请求体)。"""
    action = args["action"]
    allowed = _ARGS[action] + _LOGIN_ARGS
    extra = sorted(set(args) - set(allowed) - {"action"})
    if extra:
        raise ArgsError(f"action={action} 不用参数 {', '.join(extra)}", extra[0])
    if "report" in allowed and "report" not in args:
        raise ArgsError(f"action={action} 要给 report", "report")
    body = {key: args[key] for key in allowed if key in args}
    if action == "run":
        body.setdefault("limit", RUN_LIMIT)
    return f"reports/uap/{action}", body
