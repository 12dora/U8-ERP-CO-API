"""U8 设置指纹（meta/settings_fingerprint）与单据画像（meta/parity_profile）的请求、响应模型。"""

from __future__ import annotations

import datetime as dt
from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_lookup import DocId

# 与 co/client/u8co_parity_profile.py、co/client/tests/fixtures/parity_sets.json 镜像一致。
PARITY_PROFILE_ROUTES = ("dispatch_from_order", "invoice_from_dispatch")
SETTINGS_FINGERPRINT_PARTS = (
    "sales-ref-views",
    "sales-extradefine-cols",
    "sales-voucher-templates",
    "sales-voucher-template-texts",
    "sales-voucher-defaults",
    "sa-voucher-field-config",
    "sa-refer-fill-config",
    "sa-voucher-cell-check",
    "sa-field-exch",
    "acc-options",
    "aa-agreement",
    "bank",
)

ParityProfileRoute = Literal["dispatch_from_order", "invoice_from_dispatch"]
SettingsFingerprintPart = Literal[
    "sales-ref-views",
    "sales-extradefine-cols",
    "sales-voucher-templates",
    "sales-voucher-template-texts",
    "sales-voucher-defaults",
    "sa-voucher-field-config",
    "sa-refer-fill-config",
    "sa-voucher-cell-check",
    "sa-field-exch",
    "acc-options",
    "aa-agreement",
    "bank",
]

_MAX_EXCLUDE_IDS = 5000
_MAX_DETAIL_LIMIT = 1000

SETTINGS_FP_SUMMARY = "账套设置指纹"
SETTINGS_FP_HELP = (
    "返回账套 U8 销售/应收应付设置与参照视图的各分块规范 SHA-256 指纹，不登录 U8、不传口令，只读账套允许调用。"
    "某分块读取失败时该项只有 part、label 和简短中文 error（没有 hash），其余分块照常返回。"
    "带 detail=true 与 part 时分页返回该分块的全列规范行（columns、key、scope、rows 为行数组等），"
    "用于变更比对和同步到测试通道；这是运维读取，只给信任项写了 stats: true 的调用方（且令牌有读或写权限），否则 403 forbidden。"
    "读取使用桥自己的数据库登录（不是某个操作员），只涉及设置类配置表、不含业务单据；开户银行分块只含编码与停用标志，不可复制。"
)

PARITY_PROFILE_SUMMARY = "生成单据画像"
PARITY_PROFILE_HELP = (
    "在服务器端按 SQL 统计窗口内手工单据的参照视图与目标表各列关系计数并分类（copy / own / mixed / unknown），"
    "返回单据画像 JSON 和生效后会停止照搬的列清单 skipped；exclude_ids 可排除外部系统已生单主键（最多 5000 个）。只读账套允许调用。"
)


def _real_date(value: str) -> str:
    try:
        dt.date.fromisoformat(value)
    except ValueError as exc:
        raise ValueError("日期无效") from exc
    return value


class SettingsFingerprintQuery(BaseModel):
    model_config = ConfigDict(extra="forbid")
    acc: str = Field(..., pattern=r"^\d{3}$", description="账套号，三位数字")
    detail: bool = Field(False, description="为 true 或 1 时分页返回单个分块的规范行")
    part: SettingsFingerprintPart | None = Field(None, description="分块标识（仅 detail=true 时必填）")
    offset: int | None = Field(None, ge=0, description="分页偏移（仅 detail=true 时可用，缺省 0）")
    limit: int | None = Field(None, ge=1, le=_MAX_DETAIL_LIMIT, description="每页行数（仅 detail=true 时可用，1 到 1000，缺省 500）")

    @model_validator(mode="after")
    def _combo(self) -> SettingsFingerprintQuery:
        if self.detail:
            if self.part is None:
                raise ValueError("detail 为 true 时必须指定 part")
            return self
        if self.part is not None:
            raise ValueError("未指定 detail=true 时不能传 part")
        if self.offset is not None or self.limit is not None:
            raise ValueError("未指定 detail=true 时不能传 offset 或 limit")
        return self


class SettingsFingerprintItem(BaseModel):
    model_config = PASS
    part: str = Field(description="稳定的分块 kebab 标识")
    label: str = Field(description="分块中文名称")
    hash: str | None = Field(None, description="规范有序行转储的 SHA-256（十六进制小写）；读取失败的分块没有")
    items: int | None = Field(None, description="该分块的条目数；读取失败的分块没有")
    error: str | None = Field(None, description="读取失败的简短中文原因；有它就没有 hash")


class SettingsFingerprintScope(BaseModel):
    model_config = PASS
    column: str = Field(description="限定范围的列")
    values: list[Any] = Field(description="该列的取值（复制时先删这些取值的行再插入）")


class SettingsFingerprintOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="总是 true")
    acc: str = Field(description="账套号")
    parts: list[SettingsFingerprintItem] | None = Field(None, description="摘要模式：各分块指纹列表")
    part: Scalar = Field(None, description="明细模式：分块标识")
    label: Scalar = Field(None, description="明细模式：分块中文名称")
    hash: Scalar = Field(None, description="明细模式：该分块全量规范行转储的 SHA-256")
    items: int | None = Field(None, description="明细模式：总条目数")
    table: str | None = Field(None, description="明细模式：底层表名；结构分块为空串")
    db: str | None = Field(None, description="明细模式：表所在库（data 为账套库）")
    copyable: bool | None = Field(None, description="明细模式：行能否整行复制到测试通道；结构分块和开户银行为 false")
    replace: str | None = Field(None, description="明细模式：复制方式 scope（按 scope 范围替换）、key（按键替换）、table（整表替换）；不可复制为空串")
    columns: list[str] | None = Field(None, description="明细模式：底层表的全部可读列（不含计算列、时间戳列），与 rows 同序；结构分块为结构列名")
    key: list[str] | None = Field(None, description="明细模式：主键列（没有主键时为声明的自然键，可能为空）")
    identity: str | None = Field(None, description="明细模式：标识列名，没有为空串（复制时需 IDENTITY_INSERT）")
    scope: list[SettingsFingerprintScope] | None = Field(None, description="明细模式：复制范围，没有限定为空数组")
    rows: list[list[Any]] | None = Field(None, description="明细模式：当前页行数组，与 columns 同序，值为文本或 null")
    offset: int | None = Field(None, description="明细模式：当前分页偏移")
    limit: int | None = Field(None, description="明细模式：当前分页大小")
    total: int | None = Field(None, description="明细模式：总行数")
    has_more: bool | None = Field(None, description="明细模式：是否还有下一页")


class ParityProfileIn(CoAuth):
    route: ParityProfileRoute = Field(..., description="生单路径：dispatch_from_order 或 invoice_from_dispatch")
    date_from: str = Field(..., pattern=DATE, description="窗口起始单据日期（含），yyyy-MM-dd")
    date_to: str = Field(..., pattern=DATE, description="窗口截止单据日期（含），yyyy-MM-dd")
    exclude_ids: list[DocId] | None = Field(
        None,
        max_length=_MAX_EXCLUDE_IDS,
        description="可选：排除的目标单据主键列表（如外部系统已生成的单据），最多 5000 个",
    )

    @field_validator("date_from", "date_to")
    @classmethod
    def _date(cls, value: str) -> str:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> ParityProfileIn:
        if self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        return self

    def audit_ref(self) -> str:
        return f"{self.route}:{self.date_from}..{self.date_to}"


class ParityProfileOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否完成统计")
    route: Scalar = Field(None, description="生单路径")
    window: dict[str, str] | None = Field(None, description="统计窗口 {date_from, date_to}")
    n_docs: int | None = Field(None, description="窗口内纳入统计的手工单据张数")
    columns: dict[str, dict[str, Any]] | None = Field(
        None,
        description=(
            "各列画像（head.<col> / body.<col> → {class: copy|own|mixed|unknown, counts: {SAME,DIFF,TARGET_NULL,SOURCE_NULL,BOTH_NULL}}）；"
            "copy 为 SAME ≥ 99%，own 为 SAME ≤ 1%，其余为 mixed，样本不足 30 为 unknown"
        ),
    )
    skipped: list[str] | None = Field(
        None, description="画像生效后生单会停止照搬的列（head.<col> / body.<col>，已排除受保护的列），供确认画像的人核对"
    )
