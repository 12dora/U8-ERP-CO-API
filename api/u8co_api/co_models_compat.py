"""兼容性自检 compat/status、compat/check 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

自检只读：服务器侧探测不登录 U8，库结构探测是 SELECT。发现差异只告警，不拦读写。
"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, ConfigDict, Field, StrictBool

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth

_FORBID = ConfigDict(extra="forbid")
_OUT = ConfigDict(extra="allow")

STATUS_SUMMARY = "U8 兼容性自检状态"
CHECK_SUMMARY = "U8 兼容性自检（立即检查）"

_SUMMARY_HELP = (
    "整体状态：pending（服务器侧探测还没跑完）、unknown（探测失败）、drift（任一处与已接受的基线不同）、"
    "no_baseline（还没有基线）、ok"
)

_READ_FORM = (
    "桥把当前环境的 COM 签名、组件与程序集文件、EAI 报文文件、已装补丁和账套库结构，与上次接受的基线比较，"
    "给出每一项的差异；只告警，不拦任何读写"
)

STATUS_HELP = op_doc(
    "读取桥最近一次兼容性自检的结果，不登录 U8。",
    ("用法", (_READ_FORM, "请求体只有可选的 detail；为 true 时另给 inventory（各范围当前的清单；响应过大时桥省略账套库的清单并带 inventory_truncated）")),
    (
        "规则",
        (
            "不需要账套和口令，桥不登录 U8，不占许可点数",
            "服务器侧探测在桥启动时和每隔 compatIntervalMinutes 分钟各跑一次；账套库结构在每个账套库当天第一次业务登录时顺带探测",
            "changes 最多 200 条，超出时 changes_truncated 为 true（服务器范围的标志，与本调用方看得到几条无关）",
            "基线由运维在桥上用命令 --compat-accept 接受，不会自动更新",
            "配了按账套分流的桥（U8CO_BRIDGE_ROUTES_FILE）时只查缺省桥",
        ),
    ),
    (
        "权限",
        (
            "任何有读权限的调用方；服务器范围的各段和 summary 都能看",
            "databases、账套库范围的 changes 和 inventory 里的账套库清单只含调用方被授权的账套的库：除 UFSystem 外，"
            "每个库都要有明确的 acc 且在调用方被授权的账套里，没有 acc 的库不给",
            "UFSystem 是服务器范围的系统库，按库名（不分大小写）认，不看桥附带的 acc；调用方至少被授权一个账套即可见，"
            "响应里它的 acc、year 一律为 null",
        ),
    ),
    ("错误", ("桥不可达：503 unavailable",)),
)

CHECK_HELP = op_doc(
    "立即做一次兼容性自检，含本账套库的结构探测。",
    ("用法", (_READ_FORM, "请求体同其他读路由：账套、操作员、口令，可选 year、date")),
    (
        "规则",
        (
            "与普通读请求一样登录一次 U8，占一个许可点数",
            "结果同 compat/status，但账套库（databases、账套库范围的 changes）只含这次登录的账套的库和服务器范围的库",
            "只读账套也可调用，不要求写入策略放行，不带幂等键",
        ),
    ),
    ("权限", ("操作员须是该账套的账套主管，否则 403",)),
    ("错误", ("探测超过预算：503 busy_timeout，可以稍后重试",)),
)


class CompatBaseline(BaseModel):
    model_config = _OUT
    accepted_at: str | None = Field(None, description="基线被接受的时间（UTC，ISO 8601）")
    note: str | None = Field(None, description="接受基线时写的备注")


class CompatSection(BaseModel):
    model_config = _OUT
    name: str | None = Field(None, description="范围：signatures、components、assemblies、eai、patches")
    status: str | None = Field(None, description="ok、drift、new（没有基线）、unknown（探测失败或还没跑）")
    items: int | None = Field(None, description="当前清单的条数")
    changes: int | None = Field(None, description="与基线不同的条数")
    error: str | None = Field(None, description="探测失败的原因；没有为 null")


class CompatDatabase(BaseModel):
    model_config = _OUT
    key: str | None = Field(None, description="账套库名，如 UFDATA_801_2024 或 UFSystem")
    acc: str | None = Field(None, description="探测时登录的账套号；UFSystem 一律为 null")
    year: int | str | None = Field(None, description="探测时登录的年度；UFSystem 一律为 null")
    checked_at: str | None = Field(None, description="探测时间（UTC，ISO 8601）")
    status: str | None = Field(None, description="ok、drift、new、unknown")
    objects: int | None = Field(None, description="探测到的表、视图、存储过程和函数个数")
    changes: int | None = Field(None, description="与基线不同的条数")
    error: str | None = Field(None, description="探测失败的原因；没有为 null")


class CompatChange(BaseModel):
    model_config = _OUT
    scope: str | None = Field(None, description="范围名；账套库为 db:<库名>")
    key: str | None = Field(None, description="条目键")
    change: str | None = Field(None, description="added、removed、changed")
    before: Any = Field(None, description="基线里的值；added 时为 null")
    after: Any = Field(None, description="现在的值；removed 时为 null")


class CompatOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="总是 true")
    summary: str | None = Field(None, description=_SUMMARY_HELP)
    checked_at: str | None = Field(None, description="最近一次服务器侧探测完成的时间（UTC，ISO 8601）；还没有为 null")
    baseline: CompatBaseline | None = Field(None, description="已接受的基线；还没有基线为 null")
    sections: list[CompatSection] = Field(default_factory=list, description="服务器侧各范围的状态")
    databases: list[CompatDatabase] = Field(default_factory=list, description="已探测过的账套库")
    changes: list[CompatChange] = Field(default_factory=list, description="差异明细，按范围、键排序，最多 200 条")
    changes_truncated: bool = Field(False, description="桥的差异多于 200 条，只给了前 200 条（服务器范围的标志，与调用方看得到几条无关）")
    inventory: dict[str, dict[str, Any] | None] | None = Field(
        None, description="detail 为 true 时：范围 → 键 → 当前值；探测失败或还没跑的范围为 null"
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
