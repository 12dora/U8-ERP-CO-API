"""销售订单表头自定义项写入 /v1/co/vouchers/so_defines：按请求写 SO_SOMain 表头的文本型自定义项 cdefine1–16，
可选连带下游单据表头的同名列。

走专用受控 SQL，不走单据修改（vouchers/update）：已审核、已有下游单据的订单也能写。只写不清空；
写哪些列、什么值、哪些值算空都由调用方给出。
"""

from __future__ import annotations

import re
from typing import Annotated, Any, Literal

from pydantic import (
    AfterValidator,
    BaseModel,
    Field,
    SerializerFunctionWrapHandler,
    StrictBool,
    StrictStr,
    model_serializer,
    model_validator,
)

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import _ID_MAX, CoAuth
from u8co_api.co_models_arc_cus import check_text, has_control
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.errors import ApiError

# 请求值的上限。实际长度是自定义项档案（UserDef）的最大长度和列宽，由桥核对，超出 400；这里只挡明显离谱的输入。
_LIMIT = 120
_FIELDS_MAX = 16
_EMPTY_MAX = 8
_EMPTY_LEN = 20
_KEY = re.compile(r"cdefine([1-9]|1[0-6])\Z")
_SNAPSHOT_PATTERN = r"^[0-9a-f]{64}$"
_SNAPSHOT = re.compile(r"[0-9a-f]{64}\Z")
_RELATED_MAX = 50
_RELATED_ID_PATTERN = r"^[1-9][0-9]{0,9}$"
_RELATED_ID = re.compile(r"[1-9][0-9]{0,9}\Z")
_UFTS_PATTERN = r"^[0-9]{1,20}$"
_UFTS = re.compile(r"[0-9]{1,20}\Z")


def _omit_default(schema: dict[str, Any]) -> None:
    """OpenAPI 中标记字段可省略，但不暴露内部占位默认值。"""
    schema.pop("default", None)


def _related_versions_schema(schema: dict[str, Any]) -> None:
    """OpenAPI 中标记 related_versions 可省略、补全键名正则，不暴露内部占位默认值。"""
    schema.pop("default", None)
    schema["propertyNames"] = {"pattern": _RELATED_ID_PATTERN}


SO_DEFINES_HELP = op_doc(
    "将销售订单表头的文本自定义项 cdefine1–16 设为请求值，已审核、已有下游单据的订单亦可写入，可选连带下游单据表头。"
    "必须用 expect 给出当前值，只写不清空。"
)


def _target(value: str) -> str:
    """要写入的值：非空、首尾无空白、不含控制字符。"""
    if not value.strip():
        raise ValueError("值不能为空（本路由只写不清空）")
    return check_text(value, "值", _LIMIT)


def _current(value: str | None) -> str:
    # 当前值只核对，不要求写法合规（库里的值可以有首尾空白）；null 转成空串，免得被 API 的去空值逻辑丢掉。
    if value is None:
        return ""
    return check_text(value, "当前值", _LIMIT, trimmed=False)


Target = Annotated[StrictStr, AfterValidator(_target)]
Current = Annotated[StrictStr | None, AfterValidator(_current)]
RelatedUfts = Annotated[StrictStr, Field(pattern=_UFTS_PATTERN)]
CascadeMode = Literal["best_effort", "all_or_nothing"]


def _bad(field: str, message: str) -> ApiError:
    return ApiError(400, "bad_request", message, field=field)


def _tokens(values: object) -> set[str]:
    """empty_values 的各项去首尾空白后 1 到 20 个字符、不含控制字符；返回去空白后的集合。非字符串留给类型校验。"""
    tokens: set[str] = set()
    if not isinstance(values, list):
        return tokens
    for index, value in enumerate(values):
        if not isinstance(value, str):
            continue
        item = value.strip()
        if not 1 <= len(item) <= _EMPTY_LEN:
            raise _bad(f"empty_values.{index}", f"empty_values.{index} 去首尾空白后须为 1 到 {_EMPTY_LEN} 个字符")
        if has_control(item):
            raise _bad(f"empty_values.{index}", f"empty_values.{index} 不能含控制字符")
        tokens.add(item)
    return tokens


def _normalise(values: dict[Any, Any], label: str) -> dict[str, Any]:
    """键转成小写并核对：只收 cdefine1 … cdefine16，转换后不能重复。出错的 field 是 <label>.<小写键>。"""
    out: dict[str, Any] = {}
    for key, value in values.items():
        low = str(key).lower()
        if _KEY.fullmatch(low) is None:
            raise _bad(f"{label}.{low}", f"{label}.{low} 不是允许的列；只收 cdefine1 到 cdefine16")
        if low in out:
            raise _bad(f"{label}.{low}", f"{label}.{low} 重复（键不分大小写）")
        out[low] = value
    return out


def _check_fields(fields: dict[str, Any], tokens: set[str]) -> None:
    for key, value in fields.items():
        if isinstance(value, str) and value.strip() in tokens:
            raise _bad(f"fields.{key}", f"fields.{key} 的值在 empty_values 里，本路由只写不清空")


def _check_expect(fields: dict[str, Any], expect: dict[str, Any]) -> None:
    for key in fields:
        if key not in expect:
            raise _bad(f"expect.{key}", f"expect.{key} 必须给出（当前为空用 null 或空串）")
    for key in expect:
        if key not in fields:
            raise _bad(f"expect.{key}", f"expect.{key} 不在 fields 里")


def _check_related_versions(related: dict[str, str], target_id: int) -> None:
    if not 1 <= len(related) <= _RELATED_MAX:
        raise _bad("related_versions", f"related_versions 须为 1 到 {_RELATED_MAX} 项非空对象")
    for key, value in related.items():
        field = f"related_versions.{key}" if key else "related_versions"
        if _RELATED_ID.fullmatch(key) is None or int(key) > _ID_MAX:
            raise _bad(field, "related_versions 的键必须是正 32 位十进制销售订单主键（无前导 0）")
        if int(key) == target_id:
            raise _bad(field, "related_versions 的键不能是当前目标销售订单主键")
        if _UFTS.fullmatch(value) is None:
            raise _bad(field, "related_versions 的值必须是 1 到 20 位无符号十进制 ufts 字符串")


def _prepare(data: dict[str, Any]) -> dict[str, Any]:
    """先核对、规范化键（值的校验在其后，出错路径都用小写键）；empty_values 为 null 时按空列表。"""
    data = dict(data)
    if data.get("empty_values", ()) is None:
        data["empty_values"] = []
    tokens = _tokens(data.get("empty_values"))
    fields = data.get("fields")
    if isinstance(fields, dict):
        fields = data["fields"] = _normalise(fields, "fields")
        _check_fields(fields, tokens)
    expect = data.get("expect")
    if isinstance(expect, dict):
        expect = data["expect"] = _normalise(expect, "expect")
        if isinstance(fields, dict):
            _check_expect(fields, expect)
    return data


class VoucherSoDefinesIn(CoAuth):
    type: Literal["sale_order"] = Field(..., description="单据类型，目前只收 sale_order（销售订单）")
    id: int = Field(..., gt=0, le=_ID_MAX, description="销售订单主键（SO_SOMain.ID），1 到 2147483647")
    empty_values: list[StrictStr] = Field(
        default_factory=list,
        max_length=_EMPTY_MAX,
        description="可选（null 同空列表），除 NULL 与空白外另按空值处理的取值，最多 8 项，"
        "每项去首尾空白后 1 到 20 个字符",
        examples=[["-"]],
    )
    fields: dict[str, Target] = Field(
        min_length=1,
        max_length=_FIELDS_MAX,
        description="要写入的表头自定义项 cdefine1–16 → 值，1 到 16 项；键不分大小写；值非空、首尾无空白、"
        "不含控制字符、不等于 empty_values 的任何一项",
        examples=[{"cdefine1": "DEMO-001", "cdefine2": "文本A"}],
    )
    expect: dict[str, Current] = Field(
        description="fields 每一列的当前值，键集合与 fields 相同；null、空串、空白和 empty_values 的值都表示当前为空",
        examples=[{"cdefine1": None, "cdefine2": "文本B"}],
    )
    cascade: StrictBool = Field(
        False,
        description="为 true 时在同一事务中将请求的列同步写入下游发货单 / 退货单、销售出库单及销售发票表头",
    )
    cascade_mode: CascadeMode = Field(
        "best_effort",
        description="cascade=true 时的连带模式：best_effort（缺省，无法更新的下游跳过）或 "
        "all_or_nothing（任一下游将被跳过，或任一下游列值既不等于 expect 也不等于目标值时整笔回滚 409）；"
        "仅在 cascade=true 时允许传入",
    )
    cascade_snapshot: StrictStr = Field(
        default="",
        pattern=_SNAPSHOT_PATTERN,
        json_schema_extra=_omit_default,
        description="可选（仅 cascade_mode=all_or_nothing 时允许传入，不能为 null），传入上次 dry_run 返回的 64 位小写十六进制 "
        "cascade_snapshot；若订单或下游单据集合在预演后发生变化则整笔回滚并返回 409 cascade_changed",
    )
    related_versions: dict[StrictStr, RelatedUfts] = Field(
        default_factory=dict,
        min_length=1,
        max_length=_RELATED_MAX,
        json_schema_extra=_related_versions_schema,
        description="可选（仅 cascade_mode=all_or_nothing 时允许传入，不能为 null），由调用方按需给出的关联销售订单行版本映射 "
        "{订单主键字符串: 无符号十进制 ufts 字符串（1 到 20 位数字）}，1 到 50 项，键须为正 32 位十进制整数（无前导 0、不含当前目标订单）；"
        "任一关联订单不存在或 ufts 不符时整笔回滚并返回 409 cascade_changed（dry_run 与正式写入一致），绝不修改关联订单",
        examples=[{"1000124": "662316"}],
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"sale_order:{self.id}"

    @model_serializer(mode="wrap")
    def _drop_defaults(self, handler: SerializerFunctionWrapHandler) -> dict[str, Any]:
        # cascade 只在为 true 时、cascade_mode 只在为 all_or_nothing 时、
        # cascade_snapshot / related_versions 只在传入时、empty_values 只在非空时转给桥。
        data = handler(self)
        if not data.get("cascade"):
            data.pop("cascade", None)
        if data.get("cascade_mode") != "all_or_nothing":
            data.pop("cascade_mode", None)
        if not data.get("cascade_snapshot"):
            data.pop("cascade_snapshot", None)
        if not data.get("related_versions"):
            data.pop("related_versions", None)
        if not data.get("empty_values"):
            data.pop("empty_values", None)
        return data

    @model_validator(mode="before")
    @classmethod
    def _keys_first(cls, data: Any) -> Any:
        return _prepare(data) if isinstance(data, dict) else data

    @model_validator(mode="after")
    def _check_cascade_mode(self) -> VoucherSoDefinesIn:
        if "cascade_mode" in self.model_fields_set and not self.cascade:
            raise _bad("cascade_mode", "cascade_mode 只能在 cascade=true 时使用")
        all_or_nothing = self.cascade and self.cascade_mode == "all_or_nothing"
        if "cascade_snapshot" in self.model_fields_set:
            if not all_or_nothing:
                raise _bad("cascade_snapshot", "cascade_snapshot 只能在 cascade_mode=all_or_nothing 时使用")
            if _SNAPSHOT.fullmatch(self.cascade_snapshot) is None:
                raise _bad("cascade_snapshot", "cascade_snapshot 必须是 64 位小写十六进制串")
        if "related_versions" in self.model_fields_set:
            if not all_or_nothing:
                raise _bad("related_versions", "related_versions 只能在 cascade_mode=all_or_nothing 时使用")
            _check_related_versions(self.related_versions, self.id)
        return self


class VoucherSoDefinesOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    type: Scalar = Field(None, description="单据类型")
    id: Scalar = Field(None, description="销售订单主键")
    code: Scalar = Field(None, description="销售订单号")
    changed: bool | None = Field(None, description="订单表头是否已修改；请求的列均已等于目标值时为 false")
    current: dict[str, Scalar] | None = Field(None, description="写后回读的请求各列（小写 cdefineN）；空为 null")
    cascade: list[dict[str, Any]] | None = Field(
        None,
        description="cascade=true 时的下游单据：type、id、code、result（updated / unchanged / skipped）、"
        "reason（mixed_sources / locked）、before（改前的值）",
    )
    cascade_snapshot: str = Field(
        default="",
        pattern=_SNAPSHOT_PATTERN,
        json_schema_extra=_omit_default,
        description="dry_run=true 且 cascade_mode=all_or_nothing 时预演返回的 64 位小写十六进制快照摘要；正式写入不返回",
    )
    ufts: Scalar = Field(None, description="订单行版本（写后）")
