"""存货核算制单 /v1/co/ia/voucher、取消制单 /v1/co/ia/voucher/delete 的请求和响应。

校验规则与桥的 IaVoucherReq 一致，响应放行桥多给的字段。
两条都是第二级写入：只对桥配置为测试账套（testAccounts）的账套开放。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, StrictInt, StrictStr, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag

_OUT = ConfigDict(extra="allow")
_ID_MAX = 2147483647
BILL_MAX = 100
PER_BILL_MAX = 10
_TYPE = r"^[0-9]{2,4}$"

VOUCHER_SUMMARY = "生成存货凭证"
VOUCHER_HELP = (
    "把已记账、未制单的出入库单据生成总账凭证（U8「存货核算 → 生成凭证」），可按 ids "
    "或 month 选单据。默认关闭，仅对测试账套开放；ids 中任一张不合格整笔 409，"
    "504 outcome_unknown 时先核对再重试。"
)
DELETE_SUMMARY = "取消存货核算制单"
DELETE_HELP = (
    "按外部业务号 pz_id 删除存货核算生成的凭证，并清掉单据上的凭证号。默认关闭，仅对测试账套开放；"
    "凭证已记账、已审核、已出纳签字或期间已结账时 409。"
)


class IaVoucherRef(BaseModel):
    model_config = ConfigDict(extra="forbid")
    type: StrictStr = Field(..., pattern=_TYPE, description="存货核算单据类型（cVouType），如 01、09、3201")
    id: StrictInt = Field(
        ..., ge=1, le=_ID_MAX, description="来源单据表头主键：出入库单 ID；24 / 30 为原采购入库单；20 / 21 为调整单"
    )


class CoIaVoucherIn(CoAuth):
    ids: list[IaVoucherRef] | None = Field(
        None, min_length=1, max_length=BILL_MAX, description="按单据选：[{type, id}]；与 month 二选一"
    )
    month: StrictInt | None = Field(
        None, ge=1, le=12, description="按月份选：登录年度该月已记账、未制单的单据；与 ids 二选一"
    )
    types: list[StrictStr] | None = Field(
        None, min_length=1, max_length=20, description="只和 month 一起用：只要这些单据类型；省略为全部支持的类型"
    )
    merge: Literal["per_bill", "all"] | None = Field(
        None, description="per_bill（缺省）：一张单据一张凭证，最多 10 张；all：全部合成一张凭证，最多 100 张"
    )
    sign: StrictStr | None = Field(
        None, min_length=1, max_length=2, description="凭证类别；省略取最近一张存货核算凭证的类别，没有时「转」或账套唯一的类别"
    )
    digest: StrictStr | None = Field(
        None, min_length=1, max_length=120, description="摘要，每行相同；省略取单据备注或单据类型名"
    )
    voucher_date: StrictStr | None = Field(
        None, pattern=r"^\d{4}-\d{2}-\d{2}$", description="制单日期；省略取登录日期（请求的 date），须在登录年度内"
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _shape(self) -> CoIaVoucherIn:
        if (self.ids is None) == (self.month is None):
            raise ValueError("ids（按单据）与 month（按月份）必须给且只能给一个")
        if self.ids is not None:
            if self.types is not None:
                raise ValueError("types 只能和 month 一起用")
            if len({(ref.type, ref.id) for ref in self.ids}) != len(self.ids):
                raise ValueError("ids 有重复的单据")
            if self.merge != "all" and len(self.ids) > PER_BILL_MAX:
                raise ValueError(f"逐张制单（merge=per_bill）一次最多 {PER_BILL_MAX} 张单据；更多请分批，或 merge=all")
        if self.types is not None and any(not t.isdigit() or not 2 <= len(t) <= 4 for t in self.types):
            raise ValueError("types 的每一项必须是存货核算单据类型编码（2 到 4 位数字）")
        if self.digest is not None and not self.digest.strip():
            raise ValueError("digest 不能为空白")
        return self

    def audit_ref(self) -> str:
        if self.month is not None:
            return f"month:{self.month}"
        return "ids:" + ",".join(f"{ref.type}-{ref.id}" for ref in self.ids or [])


class IaVoucherLineOut(BaseModel):
    model_config = _OUT
    entry: int = Field(description="分录号")
    account: str = Field(description="科目编码")
    digest: str = Field(description="摘要")
    debit: float = Field(description="借方金额")
    credit: float = Field(description="贷方金额")
    dept: str | None = Field(None, description="部门")
    person: str | None = Field(None, description="个人")
    customer: str | None = Field(None, description="客户")
    supplier: str | None = Field(None, description="供应商")
    item_class: str | None = Field(None, description="项目大类")
    item: str | None = Field(None, description="项目")
    bill_code: str | None = Field(None, description="该行的来源单号（凭证行 coutid，合并的行取最大的单号）")


class IaVoucherBillOut(BaseModel):
    model_config = _OUT
    type: str = Field(description="存货核算单据类型")
    id: int = Field(description="来源单据表头主键")
    code: str | None = Field(None, description="单据号")
    rows: int | None = Field(None, description="回写的存货明细账行数")


class IaVoucherOneOut(BaseModel):
    model_config = _OUT
    pz_id: str = Field(description="外部业务号（凭证 coutno_id = 存货明细账 cPZID），取消制单要用")
    making_system: str | None = Field(
        None, description="导入凭证时用的制单系统（IA，被拒时改用的 GL）；凭证上最终都写成 IA"
    )
    year: int = Field(description="会计年度")
    period: int = Field(description="会计期间")
    sign: str = Field(description="凭证类别")
    no: int = Field(description="凭证号")
    num: str | None = Field(None, description="凭证号文本，如 转-0172")
    date: str | None = Field(None, description="制单日期")
    bills: list[IaVoucherBillOut] = Field(description="本凭证覆盖的单据")
    lines: list[IaVoucherLineOut] = Field(description="凭证分录（回读）")


class CoIaVoucherOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已制单")
    acc: str | None = Field(None, description="账套号")
    merge: str | None = Field(None, description="per_bill 或 all")
    voucher_date: str | None = Field(None, description="制单日期")
    sign: str | None = Field(None, description="凭证类别")
    count: int | None = Field(None, description="生成的凭证张数")
    vouchers: list[IaVoucherOneOut] | None = Field(None, description="生成的凭证")
    skipped: list[dict[str, Any]] | None = Field(None, description="按月份选时跳过的单据：[{type, id, code, reason}]")
    pending: list[dict[str, Any]] | None = Field(
        None, description="按月份逐张制单超过一次 10 张时留到下次的单据：[{type, id}]，再调用一次（或按 ids）处理"
    )


class CoIaVoucherDeleteIn(CoAuth):
    pz_id: StrictStr = Field(
        ..., pattern=r"^[0-9]{4}IA[0-9]{13}$", description="存货核算凭证的外部业务号：4 位年度、IA、13 位数字"
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return self.pz_id


class IaVoucherKeyOut(BaseModel):
    model_config = _OUT
    year: int = Field(description="会计年度")
    period: int = Field(description="会计期间")
    sign: str = Field(description="凭证类别")
    no: int = Field(description="凭证号")


class CoIaVoucherDeleteOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已取消")
    acc: str | None = Field(None, description="账套号")
    pz_id: str | None = Field(None, description="已取消的外部业务号")
    deleted: bool | None = Field(None, description="凭证已删除")
    voucher: IaVoucherKeyOut | None = Field(None, description="删除的凭证")
