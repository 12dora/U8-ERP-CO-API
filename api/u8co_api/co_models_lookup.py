"""只读路由的请求、响应模型：字段标签（meta/fields）、单据查询（vouchers/search）、
批量读取（vouchers/load_many、archives/get_many）。

响应只给最小的信封，条目是自由的 dict：查询参数 fields / compact 能作用在顶层的 head、lines、items 上
（items[].head、items[].lines、items[].fields 不裁剪，只裁剪 items 每一项的顶层键）。
"""

from __future__ import annotations

import datetime as dt
import re
from typing import Annotated, Any, Literal

from pydantic import AfterValidator, TypeAdapter, BaseModel, ConfigDict, Field, StrictBool, ValidationInfo, field_validator, model_validator

from u8co_api.co_gen_source import SourceType
from u8co_api.co_models import CoAuth, VoucherType
from u8co_api.co_models_arc_names import ReadArchiveName
from u8co_api.co_models_arc import ReadCode, check_exch_code, check_read_code
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_source import SOURCE_TYPE_DESC, SourceId, SourceKind, check_range_source

_ID_MAX = 2147483647
_BATCH_MAX = 20
_PARITY_MAX = 200
_CTRL = r"^[^\x00-\x1f\x7f]{1,60}$"
Word = Annotated[str, Field(pattern=_CTRL, description="1 到 60 个字符，不含控制字符")]
DocId = Annotated[int, Field(gt=0, le=_ID_MAX)]
_ID_AFTER = TypeAdapter(Annotated[int, Field(ge=0, le=_ID_MAX)])
_CURSOR = re.compile(r"^[\x21-\x7e]{1,512}$")


def _search_after(value: int | str, info: ValidationInfo) -> int | str:
    # 升序（缺省）的 after 是整数主键，写成数字字符串（"123"）照旧按整数收（同以前的 int 字段）。
    # order 为 desc 时 after 是上一页 next 给的游标文本（最长 512 个可见 ASCII 字符）；整数也放行，
    # 留给还没升级的桥（它不认识 order，去掉 order 重试后按主键续读）。桥会核对 after 配不配得上 order。
    if info.data.get("order") != "desc":
        return _ID_AFTER.validate_python(value)
    if isinstance(value, str) and _CURSOR.fullmatch(value) is None:
        raise ValueError("after 游标必须是 1 到 512 个可见 ASCII 字符")
    return _ID_AFTER.validate_python(value) if isinstance(value, int) else value


SearchAfter = Annotated[int | str, AfterValidator(_search_after)]
ORDER_DESC = (
    "排序。asc（缺省）按主键升序；desc 按单据日期降序、同日按主键降序，最新的单据在前。"
    "桥尚未升级时 desc 不生效，响应的 order_applied 为 false"
)
AFTER_DESC = (
    "上一页响应的 next，原样传回。asc 时是最后一个主键（整数），desc 时是游标文本（单据日期加主键，不透明），"
    "两种不能混用；换了 order 要从头读"
)

_DEFINE_OPS = ("eq", "like", "prefix")
_DEFINE_MAX = 120
DEFINE_KEYS = tuple(f"define{n}" for n in (1, 2, 3, 8, 9, 10, 11, 12, 13, 14))


def define_normalize(text: str) -> str:
    """与桥（VoucherSearchDefines.Normalize）相同：全角空格、不换行空格当半角空格，再去两端半角空格。"""
    return text.replace("\u3000", " ").replace("\u00a0", " ").strip(" ")


def _define_text(value: object) -> str:
    text = define_normalize(value) if isinstance(value, str) else ""
    if not 1 <= len(text) <= _DEFINE_MAX or any(ord(c) < 0x20 or ord(c) == 0x7F for c in text):
        raise ValueError(f"自定义项的值必须是 1 到 {_DEFINE_MAX} 个字符的字符串（规整后：全角空格、不换行空格当半角空格，去两端空格）")
    return text


def _define_spec(value: str | dict[str, Any]) -> str | dict[str, Any]:
    # 字符串等同 {"eq": …}；对象恰好一个键 eq / like / prefix。值原样转给桥（桥规整空格、转义 LIKE）。
    if isinstance(value, dict):
        if len(value) != 1 or next(iter(value)) not in _DEFINE_OPS:
            raise ValueError("必须是字符串或 {eq | like | prefix: 字符串}")
        _define_text(next(iter(value.values())))
        return value
    _define_text(value)
    return value


# 对象的值写成 Any：值不是字符串时也由 _define_spec 报错，field 停在 defines.<键>（不带联合类型的成员标签）。
DefineSpec = Annotated[str | dict[str, Any], AfterValidator(_define_spec)]

FIELDS_SUMMARY = "查询字段标签"
FIELDS_HELP = (
    "返回单据、档案或总账凭证的可写字段及标签，以及本账套的自定义项设置，要登录（各账套的单据模板不同）。"
    "type、archive、gl、user_defines 只能给一个；单据的 op 为 create（缺省）、update 或 generate，generate 要给 source。"
)

SEARCH_SUMMARY = "查询单据"
SEARCH_HELP = (
    "按条件查某类单据的表头，取数、数据权限和按主键续读与 vouchers/list 相同。"
    "可按单据编号、往来单位、仓库、存货、核销状态、表头自定义项筛选，order 为 desc 时最新的在前。"
)

LOAD_MANY_SUMMARY = "批量读取单据"
LOAD_MANY_HELP = (
    "一次读同一类型的 1 到 20 张单据，只登录一次；单张失败不影响其它。"
    "U8 组件读取的类型一次最多 5 张，超过返回 400。"
)

GET_MANY_SUMMARY = "批量读取档案"
GET_MANY_HELP = "按编码批量读取同一档案的 1 到 20 条，单条失败不影响其它；编码写法同 archives/get，不能重复。"

PARITY_SUMMARY = "校验单据一致性"
PARITY_HELP = (
    "按类型和主键批量执行只读一致性校验（1 到 200 张），与写后校验共用同一套 U8 规则。"
    "只读账套允许调用，权限同 vouchers/load；不存在或无数据权限的主键列在 missing。"
)

FieldsOp = Literal["create", "update", "generate"]
# 与 u8co_kinds.PARITY_KINDS 同一名单（API 一侧镜像，夹具 co/client/tests/fixtures/parity_sets.json）。
ParityType = Literal["sale_order", "dispatch", "sale_return", "sale_invoice"]


def _unique(values: list, what: str) -> None:
    if len(set(values)) != len(values):
        raise ValueError(f"{what} 不能重复")


def _real_date(value: str | None) -> str | None:
    if value is not None:
        try:
            dt.date.fromisoformat(value)
        except ValueError as exc:
            raise ValueError("日期无效") from exc
    return value


class MetaFieldsIn(CoAuth):
    model_config = ConfigDict(serialize_by_alias=True)

    type: VoucherType | None = Field(None, description="单据类型（与 vouchers/load 相同）。与 archive、gl 三选一")
    archive: ReadArchiveName | None = Field(None, description="档案类型。与 type、gl 三选一")
    gl: Literal[True] | None = Field(None, description="true 表示总账凭证。与 type、archive 三选一")
    user_defines: Literal[True] | None = Field(None, description="true 表示自定义项设置。与 type、archive、gl 只能给一个")
    define_class: str | None = Field(
        None,
        alias="class",
        min_length=1,
        max_length=12,
        description="只给 user_defines：U8 的自定义项类别名（如 单据头），省略时列全部类别",
    )
    values: StrictBool | None = Field(None, description="只给 user_defines：为 true 时各项带档案值（需要自定义项档案查询权限）")
    op: FieldsOp | None = Field(None, description="单据的操作：create（缺省）、update 或 generate。只能和 type 一起给")
    source: SourceType | None = Field(None, description="来源单据类型。op 为 generate 时必填，其它情况不能给")

    @model_validator(mode="after")
    def _one_target(self) -> MetaFieldsIn:
        chosen = [name for name in ("type", "archive", "gl", "user_defines") if getattr(self, name) is not None]
        if len(chosen) != 1:
            raise ValueError("type、archive、gl、user_defines 必须且只能给一个")
        if self.user_defines is None and (self.define_class is not None or self.values is not None):
            raise ValueError("class、values 只能和 user_defines 一起给")
        if self.type is None and (self.op is not None or self.source is not None):
            raise ValueError("op、source 只能和 type 一起给")
        if (self.op == "generate") != (self.source is not None):
            raise ValueError("op 为 generate 时必须给 source，其它操作不能给 source")
        return self

    def audit_ref(self) -> str:
        if self.type is not None:
            op = self.op or "create"
            return f"{self.type}:{op}" + (f":{self.source}" if self.source else "")
        if self.user_defines:
            return "user_defines"
        return f"archive:{self.archive}" if self.archive is not None else "gl"


class MetaFieldsOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到字段")
    type: Scalar = Field(None, description="单据类型（按单据查时）")
    archive: Scalar = Field(None, description="档案类型（按档案查时）")
    gl: bool | None = Field(None, description="总账凭证时为 true")
    op: Scalar = Field(None, description="单据的操作")
    source: Scalar = Field(None, description="来源单据类型（generate）")
    vt_id: int | None = Field(None, description="单据：取标签用的单据模板号；没有模板时省略")
    card: Scalar = Field(None, description="单据：单据模板的卡片号")
    vt_source: Literal["fixed", "user_default", "card_default", "none"] | None = Field(
        None,
        description="单据：模板来源。fixed 桥内置模板，或卡片无缺省模板时的 U8 出厂模板，user_default 操作员缺省模板，"
        "card_default 该卡片的系统缺省模板（vouchers.DEF_ID），none 没有模板（label、type 都为 null）",
    )
    head: list[dict[str, Any]] | None = Field(
        None,
        description="单据、总账凭证的表头字段：name、label、type、required，另可有 max_length、enum（code、name）",
    )
    lines: list[dict[str, Any]] | None = Field(None, description="单据、总账凭证的明细字段，键同 head")
    cash_flow: list[dict[str, Any]] | None = Field(None, description="总账凭证的现金流量字段，键同 head")
    fields: list[dict[str, Any]] | None = Field(
        None, description="档案的字段：name、label、type（总是 null）、required"
    )
    fields_revision: Scalar = Field(None, description="返回的字段列表的 SHA-256（十六进制）")
    user_defines: list[dict[str, Any]] | None = Field(
        None, description="自定义项设置：id、class、item、field、title、type、长度与校验、取值来源；values 为档案值"
    )


class VoucherSearchIn(CoAuth):
    type: VoucherType = Field(..., description="单据类型，与 vouchers/list 相同")
    code_like: str | None = Field(
        None,
        pattern=r"^[^\x00-\x1f\x7f]{1,40}$",
        description="U8 单据编号包含这段文字，销售发票同时匹配数电/金税发票号，1 到 40 个字符",
    )
    partner: Word | None = Field(None, description="客户或供应商编码（收付款单、应收应付单是往来单位）")
    dept: Word | None = Field(None, description="部门编码；生产订单按行上的生产部门")
    person: Word | None = Field(None, description="业务员编码")
    warehouse: Word | None = Field(None, description="表头仓库编码；生产订单按行上的预入仓库")
    maker: Word | None = Field(None, description="制单人")
    inventory: Word | None = Field(None, description="存货编码：明细里有这个存货的单据")
    source_type: SourceKind | None = Field(None, description=SOURCE_TYPE_DESC)
    source_id: SourceId | None = Field(None, description="来源单据主键")
    source_code: Word | None = Field(None, description="来源单据编号")
    date_from: str | None = Field(None, pattern=DATE, description="单据日期下限，yyyy-MM-dd，含当天")
    date_to: str | None = Field(None, pattern=DATE, description="单据日期上限，yyyy-MM-dd，含当天")
    verified: StrictBool | None = Field(None, description="true 只要已审核，false 只要未审核")
    closed: StrictBool | None = Field(None, description="true 只要已关闭，false 只要未关闭")
    settled: StrictBool | None = Field(
        None,
        description="true 只要已核销，false 只要未核销。仅销售发票、应收单、应付单，其他类型 400；销售发票无权看金额字段时 403",
    )
    order: Literal["asc", "desc"] | None = Field(None, description=ORDER_DESC)
    after: SearchAfter | None = Field(None, description=AFTER_DESC)
    limit: int | None = Field(None, ge=1, le=200, description="每页条数，1 到 200，缺省 50")
    defines: dict[str, DefineSpec] | None = Field(
        None,
        min_length=1,
        max_length=4,
        description="表头文本自定义项条件，1 到 4 个键（define1–3、define8–14），之间为 AND；值是字符串或 {eq | like | prefix: 字符串}",
        examples=[{"define1": "DEMO-001"}, {"define1": {"prefix": "DEMO-"}, "define10": {"like": "示例"}}],
    )

    @field_validator("date_from", "date_to")
    @classmethod
    def _date(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> VoucherSearchIn:
        check_range_source(self)
        return self

    def audit_ref(self) -> str:
        return self.type


class VoucherSearchOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否查到列表")
    type: Scalar = Field(None, description="单据类型")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="单据表头，条目同 vouchers/list；有往来单位列的类型另有 partner_name，请求带 defines 时另有 defines（各键的表头值）",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页省略")
    order: Scalar = Field(None, description="桥按 desc 排序时为 desc；升序时省略")
    order_applied: bool | None = Field(
        None,
        description="请求传入 order 时返回。true 表示按请求顺序排序；false 表示桥不支持 order，列表仍按最旧在前排序，继续读取时请省略 order",
    )


class LoadManyIn(CoAuth):
    type: VoucherType = Field(..., description="单据类型，与 vouchers/load 相同")
    ids: list[DocId] = Field(
        ...,
        min_length=1,
        max_length=_BATCH_MAX,
        description="单据主键，1 到 20 个，不能重复（U8 组件读取的类型最多 5 个）",
    )

    @field_validator("ids")
    @classmethod
    def _distinct(cls, value: list[int]) -> list[int]:
        _unique(value, "ids")
        return value

    def audit_ref(self) -> str:
        return f"{self.type}:" + ",".join(str(item) for item in self.ids)


class LoadManyOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="请求是否完成（单张失败不影响）")
    type: Scalar = Field(None, description="单据类型")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="按请求顺序：vouchers/load 的响应体，或 {id, error: {code, message}}",
    )
    masked_fields: list[str] | None = Field(
        None, description="各项 masked_fields 的并集（字段权限）。没有被遮蔽的字段时省略"
    )


class GetManyIn(CoAuth):
    archive: ReadArchiveName = Field(..., description="档案类型，取值见枚举；各类型的编码写法和字段见档案接口页")
    codes: list[ReadCode] = Field(
        ...,
        min_length=1,
        max_length=_BATCH_MAX,
        description="档案编码，1 到 20 个，不区分大小写不能重复，写法同 archives/get 的 code",
    )

    @field_validator("codes")
    @classmethod
    def _codes(cls, value: list[str], info: ValidationInfo) -> list[str]:
        # U8 的编码比较不区分大小写，桥也按不区分大小写拒绝重复。
        _unique([code.upper() for code in value], "codes")
        archive = info.data.get("archive")
        for index, code in enumerate(value):
            label = f"codes.{index}"
            if archive == "exchange_rate":
                # 与 archives/get 相同：汇率也可以写 <币种>:<yyyy-mm-dd>。
                check_exch_code(code, label, True)
            elif archive is not None:
                check_read_code(archive, code, label)
        return value

    def audit_ref(self) -> str:
        return f"{self.archive}:{len(self.codes)}"


class GetManyOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="请求是否完成（单条失败不影响）")
    archive: Scalar = Field(None, description="档案")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="按请求顺序：archives/get 的响应体，或 {code, error: {code, message}}",
    )


class VoucherParityIn(CoAuth):
    type: ParityType = Field(..., description="单据类型：sale_order、dispatch、sale_return、sale_invoice")
    ids: list[DocId] = Field(
        ...,
        min_length=1,
        max_length=_PARITY_MAX,
        description="单据主键，1 到 200 个，不能重复",
    )

    @field_validator("ids")
    @classmethod
    def _distinct(cls, value: list[int]) -> list[int]:
        _unique(value, "ids")
        return value

    def audit_ref(self) -> str:
        return f"{self.type}:{len(self.ids)}"


class VoucherParityOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否完成校验")
    type: Scalar = Field(None, description="单据类型")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每张单据的校验结果：{id, code, version, violations: [{rule, column, row, expected, actual}], warnings: [...]}；"
        "无权查看的单号和违规项的 expected、actual 为 null，字段名列在 masked_fields",
    )
    missing: list[int] | None = Field(
        None,
        description="不存在、不属于该类型或无记录级数据权限的单据主键",
    )
