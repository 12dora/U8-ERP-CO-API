"""兼容性自检 compat/status、compat/check 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

自检只读：服务器侧探测不登录 U8，库结构探测是 SELECT。发现差异只告警，不拦读写。
"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, ConfigDict, Field, StrictBool

from u8co_api.co_models import CoAuth

_FORBID = ConfigDict(extra="forbid")
_OUT = ConfigDict(extra="allow")

STATUS_SUMMARY = "查看兼容性自检状态"
CHECK_SUMMARY = "立即做兼容性自检"

_SUMMARY_HELP = (
    "整体状态，按 pending、drift、unknown、no_baseline、ok 的顺序取第一个成立的；只按服务器范围和调用方可见的账套库计算。"
    "drift 表示与已接受的基线或之后自动记录的内容不同；unknown 表示服务器侧探测失败或自检的文件读写不了"
)
_ERROR_HELP = "探测失败的原因、自检的文件读写不了的原因，或基线不能比较的原因；没有为 null"

STATUS_HELP = (
    "读取桥最近一次兼容性自检的结果，不登录 U8、不占许可点数，只告警不拦读写。"
    "请求体只有可选的 detail；databases 与差异只含调用方被授权的账套的库。"
)

CHECK_HELP = (
    "立即做一次兼容性自检，含本账套库的结构探测，登录一次 U8。"
    "操作员须是该账套的账套主管，否则 403；探测超时返回 503 busy_timeout。"
)


class CompatBaseline(BaseModel):
    model_config = _OUT
    accepted_at: str | None = Field(None, description="基线被接受的时间（UTC，ISO 8601）")
    note: str | None = Field(None, description="接受基线时写的备注")


class CompatSection(BaseModel):
    model_config = _OUT
    name: str | None = Field(None, description="范围：signatures、components、assemblies、eai、patches")
    status: str | None = Field(
        None,
        description="ok、drift（有差异；最近一次探测失败时按最近一次成功的结果判断）、new（已接受的基线里没有这个范围，"
        "也没有与自动记录不同的地方；没有可比的基线时不自动记录，COM 签名不匹配或缺失仍是 drift）、unknown（探测失败或尚未执行）",
    )
    items: int | None = Field(None, description="当前清单的条数")
    changes: int | None = Field(None, description="与基线或自动记录不同的条数")
    error: str | None = Field(None, description=_ERROR_HELP)


class CompatDatabase(BaseModel):
    model_config = _OUT
    key: str | None = Field(None, description="账套库名，如 UFDATA_801_2024 或 UFSystem")
    acc: str | None = Field(None, description="探测时登录的账套号；UFSystem 一律为 null")
    year: int | str | None = Field(None, description="探测时登录的年度；UFSystem 一律为 null")
    checked_at: str | None = Field(None, description="最近一次成功探测的时间（UTC，ISO 8601）；从未成功为 null")
    status: str | None = Field(None, description="ok、drift、new、unknown，含义同 sections")
    objects: int | None = Field(None, description="探测到的表、视图、存储过程和函数个数")
    changes: int | None = Field(None, description="与基线或自动记录不同的条数")
    error: str | None = Field(None, description=_ERROR_HELP)


class CompatChange(BaseModel):
    model_config = _OUT
    scope: str | None = Field(None, description="范围名；账套库为 db:<库名>")
    key: str | None = Field(None, description="条目键")
    change: str | None = Field(None, description="added、removed、changed")
    before: Any = Field(None, description="基线或自动记录里的值；added 时为 null")
    after: Any = Field(None, description="当前值；removed 时为 null")


class CompatOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="总是 true")
    summary: str | None = Field(None, description=_SUMMARY_HELP)
    checked_at: str | None = Field(None, description="最近一次各节都成功的服务器侧探测的时间（UTC，ISO 8601）；尚无时为 null")
    baseline: CompatBaseline | None = Field(None, description="已接受的基线；尚无基线时为 null")
    sections: list[CompatSection] = Field(default_factory=list, description="服务器侧各范围的状态")
    databases: list[CompatDatabase] = Field(default_factory=list, description="已探测过的账套库")
    recorded: int | None = Field(None, description="接受基线之后自动记录的条目数，重新接受基线后归零；没有可比的基线时为 0")
    changes: list[CompatChange] = Field(default_factory=list, description="差异明细，按范围、键排序，最多 200 条")
    changes_truncated: bool = Field(False, description="桥的差异多于 200 条，只给了前 200 条（服务器范围的标志，与调用方看得到几条无关）")
    inventory: dict[str, dict[str, Any] | None] | None = Field(
        None, description="detail 为 true 时：范围 → 键 → 当前值；探测失败或尚未执行的范围为 null"
    )
    inventory_truncated: bool | None = Field(
        None, description="桥因响应过大省略了所有账套库的清单时为 true（只有 detail 为 true 时才有）"
    )


class CompatStatusIn(BaseModel):
    """compat/status 的请求体：不带账套和口令。"""

    model_config = _FORBID
    detail: StrictBool = Field(False, description="true 时响应另带 inventory（各范围当前的清单；响应过大时省略账套库的清单，inventory_truncated 为 true）")


class CompatCheckIn(CoAuth):
    """compat/check 的请求体：与其他读路由相同。"""
