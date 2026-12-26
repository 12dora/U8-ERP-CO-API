"""写入操作的权限自检（perm/check_operations）的请求、响应模型。"""

from __future__ import annotations

from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field, StringConstraints

from u8co_api.co_models import OperatorCode

CHECK_SUMMARY = "检查操作员是否有写入操作所需的功能权限"
CHECK_HELP = (
    "检查 U8 操作员是否持有写入操作所需的功能权限，只列缺权限和没有登记依据的操作。桥须开启 permCheckOperations（缺省关闭，403 feature_disabled）。"
    "请求字段都可省略：省略时检查只读例外已开放的全部操作及其操作员。不要操作员口令，不登录 U8，也不拦写入。"
)
_OUT = ConfigDict(extra="allow")
_Acc = Annotated[str, StringConstraints(pattern=r"^\d{3}$")]
_OperationId = Annotated[str, StringConstraints(min_length=1, max_length=120)]


class PermCheckIn(BaseModel):
    model_config = ConfigDict(extra="forbid")
    year: int | None = Field(None, ge=1990, le=2099, description="权限年度；省略时取当前年度", examples=[2026])
    accounts: list[_Acc] | None = Field(
        None, min_length=1, max_length=32, description="账套号；省略时是调用方可用的全部账套", examples=[["801"]]
    )
    operators: list[OperatorCode] | None = Field(
        None,
        min_length=1,
        max_length=200,
        description="操作员编码；省略时取只读例外的 operators，按 callers 开放的取该信任项 operators.allow",
        examples=[["op001"]],
    )
    operations: list[_OperationId] | None = Field(
        None,
        min_length=1,
        max_length=600,
        description="操作编号；省略时为只读例外已开放的操作。同时提供 operators 时可检查尚未开放的操作",
        examples=[["vouchers/create:sale_order"]],
    )


class PermCode(BaseModel):
    model_config = _OUT
    code: str = Field(description="U8 功能权限编码")
    title: str | None = Field(None, description="U8 授权目录中的名称；仅对单一子类型需要的前置标注子类型（如专用发票）；无法读取时省略")


class PermNeed(BaseModel):
    model_config = _OUT
    any_of: list[PermCode] = Field(description="持有其中任一即可")
    source: Literal["bridge", "u8"] = Field(description="bridge：桥始终检查；u8：按 U8 按钮权限登记，桥的 writePermission 为 enforce 时检查")


class PermOperation(BaseModel):
    model_config = _OUT
    id: str = Field(description="操作编号")
    missing: list[PermNeed] = Field(description="缺的权限，每项都要补")


class PermOperator(BaseModel):
    model_config = _OUT
    operator: str = Field(description="操作员编码")
    user: Literal["active", "disabled", "missing"] = Field(description="操作员状态：在用、已停用、不存在")
    supervisor: bool = Field(description="是否账套主管（功能权限不受限）")
    operations: list[PermOperation] = Field(description="缺功能权限的操作；不缺时为空")


class PermAccount(BaseModel):
    model_config = _OUT
    acc: str = Field(description="账套号")
    operators: list[PermOperator] = Field(description="检查过的操作员")
    undeclared: list[str] | None = Field(None, description="没有登记依据的操作编号，须人工确认；没有时省略")


class PermUnscoped(BaseModel):
    model_config = _OUT
    accounts: list[str] = Field(description="账套号")
    caller: str | None = Field(None, description="按调用系统开放时的信任项 name；省略表示这些操作没有例外开放")
    operations: list[str] = Field(description="没有检查的操作编号")


class PermCheckOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="总是 true，不表示权限齐全")
    year: int = Field(description="权限年度")
    accounts: list[PermAccount] = Field(description="各账套的结果")
    unscoped: list[PermUnscoped] | None = Field(None, description="没有操作员可查的操作，须在请求里给 operators；没有时省略")
