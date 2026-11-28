"""通用报表 /v1/co/reports/uap/catalog、describe、run 的请求和响应。

桥用 U8 自己的报表组件取数。字段名与桥一致，响应放行桥多给的字段；run 的列名就是 U8 结果表的列名。
过滤项是否存在、是否必填、取值是否有效由桥按报表的过滤定义判断，这里只校验请求的形状。
"""

from __future__ import annotations

import math
from typing import Annotated, Any

from pydantic import BaseModel, Field, StrictBool, StrictFloat, StrictInt, StrictStr, field_validator

from u8co_api.co_doctext import PAGE, op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.co_models_reports import After, Word
from u8co_api.errors import FieldValueError

MAX_FILTERS = 100
MAX_CHOICES = 200
MAX_TEXT = 1000
_NAME_MAX = 100

# UAP_Report.ID、MappingMenuId 和视图 ID：去掉首尾空白后不能为空，不含控制字符。
UapName = Annotated[
    str,
    Field(max_length=_NAME_MAX, pattern=r"^[^\x00-\x1f\x7f-\x9f]*[^\s\x00-\x1f\x7f-\x9f][^\x00-\x1f\x7f-\x9f]*$"),
]
Sub = Annotated[str, Field(pattern=r"^[0-9A-Za-z_]{1,50}$")]
FilterScalar = StrictStr | StrictBool | StrictInt | StrictFloat
FilterValue = FilterScalar | list[FilterScalar]

_LOW_FREQUENCY = "低频接口，供临时查询长尾报表；常用报表请用专用的 reports/* 接口"
_VALUE_RULE = "值可以是字符串、数字、布尔值、字符串数组（多选）或区间 [起, 止]"
_NEXT = "下一页的 after。最后一页为 null"

CATALOG_SUMMARY = "通用报表目录"
CATALOG_HELP = op_doc(
    "列出当前账套里的 U8 报表。",
    ("用法", (PAGE, "可按子系统（sub）过滤，按名称、菜单编码或标识查找（q）")),
    (
        "规则",
        (
            _LOW_FREQUENCY,
            "runnable 为 true 的报表可以运行",
            "function_id 是运行该报表需要的 U8 查询功能权限号，不能确定时为 null",
            "readonly_verified 为 true 的报表可以在只读账套上运行",
        ),
    ),
)
DESCRIBE_SUMMARY = "通用报表说明"
DESCRIBE_HELP = op_doc(
    "给出一张报表的过滤项、视图和列。",
    ("用法", ("report 写报表标识或菜单编码", "view 缺省为报表的默认视图，只影响 columns")),
    (
        "规则",
        (
            _LOW_FREQUENCY,
            "filters 里 required 为 true 的项运行时必须给出",
            "range 为 true 的项传 [起, 止]，multi 为 true 的项可以传数组",
        ),
    ),
    ("错误", ("404 report_not_found：没有这张报表", "403 no_permission：缺少报表的查询功能权限")),
)
RUN_SUMMARY = "运行通用报表"
RUN_HELP = op_doc(
    "用 U8 自己的报表组件运行一张报表，分页返回结果。",
    (
        "用法",
        (
            "先用 reports/uap/describe 查过滤项",
            "filters 是 {过滤项名: 值}，" + _VALUE_RULE,
            PAGE + "；翻页时 report、view、filters 须与第一页一致",
        ),
    ),
    (
        "规则",
        (
            _LOW_FREQUENCY,
            "columns 的 name 是 U8 结果表的列名，rows 的每一行按 columns 的顺序排列",
            "相同条件在短时间内重复运行时复用同一份结果（cache_hit 为 true），expires_at 之后失效",
            "同一调用方在同一账套上一次只能运行一张报表，并有每分钟次数上限",
        ),
    ),
    (
        "错误",
        (
            "400 missing_filter（缺必填过滤项）、bad_filter（过滤项或取值无效）、cursor_mismatch（翻页条件改变）",
            "403 no_permission（缺功能权限）、report_not_verified（只读账套不开放该报表）",
            "404 report_not_found；409 或 422 report_not_runnable（该报表不能通过接口运行）",
            "429 rate_limited、503 u8_license_full：按 Retry-After 重试",
            "504 report_timeout：缩小过滤范围后重试；502 report_failed：U8 报表组件报错",
        ),
    ),
)


def check_filters(value: Any) -> Any:
    """过滤条件的形状。不是对象时原样返回，由类型校验报错。"""
    if not isinstance(value, dict):
        return value
    if len(value) > MAX_FILTERS:
        raise FieldValueError("filters", f"过滤项最多 {MAX_FILTERS} 个")
    for name, item in value.items():
        if not _name_ok(name):
            raise FieldValueError("filters", f"过滤项名称须为 1 到 {_NAME_MAX} 个字符，不含控制字符")
        if not _value_ok(item):
            raise FieldValueError("filters", f"过滤项 {name} 的值无效：{_VALUE_RULE}")
    return value


def _name_ok(name: object) -> bool:
    if not isinstance(name, str) or not name.strip() or len(name) > _NAME_MAX:
        return False
    return not any(ord(ch) < 32 or 127 <= ord(ch) <= 159 for ch in name)


def _value_ok(item: object) -> bool:
    if isinstance(item, list):
        return _choices_ok(item) or _range_ok(item)
    return _scalar_ok(item)


def _scalar_ok(item: object) -> bool:
    if isinstance(item, str):
        return len(item) <= MAX_TEXT
    if isinstance(item, int):  # 含布尔
        return True
    return isinstance(item, float) and math.isfinite(item)


def _choices_ok(items: list) -> bool:
    return 1 <= len(items) <= MAX_CHOICES and all(isinstance(one, str) and _scalar_ok(one) for one in items)


def _range_ok(items: list) -> bool:
    return len(items) == 2 and all(not isinstance(one, bool) and _scalar_ok(one) for one in items)


class ReportUapCatalogIn(CoAuth):
    sub: Sub | None = Field(None, description="子系统标识，如 SA、ST、IA、CA、MO、GL。缺省全部")
    q: Word | None = Field(None, description="按报表名称、菜单编码或报表标识查找，1 到 60 个字符")
    after: After | None = Field(None, description="上一页响应的 next，原样传回")
    limit: StrictInt | None = Field(None, ge=1, le=500, description="每页条数，1 到 500，缺省 200")


class _UapReportIn(CoAuth):
    report: UapName = Field(..., description="报表标识（目录的 id）或菜单编码（menu）")
    view: UapName | None = Field(None, description="视图标识（说明接口 views 的 id）。缺省为默认视图")

    def audit_ref(self) -> str:
        return self.report


class ReportUapDescribeIn(_UapReportIn):
    pass


class ReportUapRunIn(_UapReportIn):
    filters: dict[str, FilterValue] | None = Field(
        None,
        description=f"过滤条件 {{过滤项名: 值}}，最多 {MAX_FILTERS} 项；{_VALUE_RULE}。"
        f"数组最多 {MAX_CHOICES} 项，字符串最长 {MAX_TEXT} 个字符",
    )
    after: After | None = Field(None, description="上一页响应的 next，原样传回")
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页行数，1 到 1000，缺省 200")
    verify_readonly: StrictBool | None = Field(
        None, description="核对用：运行前后比对账套库的写入计数，结果见 readonly_check。只限桥的测试账套，不走缓存"
    )

    @field_validator("filters", mode="before")
    @classmethod
    def _filters(cls, value: Any) -> Any:
        return check_filters(value)


class UapReportOut(BaseModel):
    model_config = PASS
    id: Scalar = Field(None, description="报表标识")
    menu: Scalar = Field(None, description="菜单编码")
    sub: Scalar = Field(None, description="子系统标识")
    name: Scalar = Field(None, description="报表名称")
    class_name: Scalar = Field(None, description="U8 报表组件名")
    function_id: Scalar = Field(None, description="查询功能权限号")
    readonly_verified: Scalar = Field(None, description="是否可以在只读账套上运行")


class UapCatalogItemOut(UapReportOut):
    has_class: Scalar = Field(None, description="是否有报表组件")
    runnable: Scalar = Field(None, description="能否通过接口运行")


class UapFilterOut(BaseModel):
    model_config = PASS
    name: Scalar = Field(None, description="过滤项名，运行时用作 filters 的键")
    caption: Scalar = Field(None, description="显示名称")
    type: Scalar = Field(None, description="date、enum、period、ref、text、number 或 bool")
    ref_type: Scalar = Field(None, description="U8 参照类型")
    range: Scalar = Field(None, description="是否按区间 [起, 止] 传值")
    required: Scalar = Field(None, description="是否必填")
    default: Scalar = Field(None, description="缺省值")
    multi: Scalar = Field(None, description="是否可以多选")
    options: list[dict[str, Any]] | None = Field(None, description="可选值 value、label；没有固定可选值时为 null")


class UapViewOut(BaseModel):
    model_config = PASS
    id: Scalar = Field(None, description="视图标识")
    name: Scalar = Field(None, description="视图名称")
    default: Scalar = Field(None, description="是否默认视图")


class UapColumnOut(BaseModel):
    model_config = PASS
    name: Scalar = Field(None, description="U8 结果表列名")
    caption: Scalar = Field(None, description="显示名称")
    type: Scalar = Field(None, description="string、number、date、datetime、bool 或 binary")


class UapTimingOut(BaseModel):
    model_config = PASS
    login_wait_ms: Scalar = Field(None, description="等待 U8 登录的毫秒数")
    getsql_ms: Scalar = Field(None, description="报表组件取数的毫秒数")
    read_ms: Scalar = Field(None, description="读取本页的毫秒数")


class ReportUapCatalogOut(BaseModel):
    model_config = PASS
    ok: bool
    items: list[UapCatalogItemOut] | None = None
    next: Scalar = Field(None, description=_NEXT)


class ReportUapDescribeOut(BaseModel):
    model_config = PASS
    ok: bool
    report: UapReportOut | None = None
    filters: list[UapFilterOut] | None = None
    views: list[UapViewOut] | None = None
    columns: list[UapColumnOut] | None = Field(None, description="所选视图的列")


class ReportUapRunOut(BaseModel):
    model_config = PASS
    ok: bool
    report: UapReportOut | None = None
    view: Any = Field(None, description="本次使用的视图")
    columns: list[UapColumnOut] | None = None
    rows: list[list[Any]] | None = Field(
        None,
        description="结果行，每行按 columns 的顺序排列。日期 yyyy-MM-dd，日期时间 yyyy-MM-ddTHH:mm:ss，金额和数量为数字",
    )
    total: Scalar = Field(None, description="结果总行数")
    next: Scalar = Field(None, description=_NEXT)
    cache_hit: Scalar = Field(None, description="是否复用了上一次运行的结果")
    readonly_check: dict[str, Any] | None = Field(None, description="verify_readonly 时返回：运行前后的写入计数与 ok")
    expires_at: Scalar = Field(None, description="本次结果的失效时间")
    where: Scalar = Field(None, description="U8 生成的查询条件，只在桥开启调试时给出")
    timing: UapTimingOut | None = Field(None, description="耗时分解（毫秒）")
