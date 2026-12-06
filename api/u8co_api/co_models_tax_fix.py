"""销售发票行税额拆分修正 /v1/co/vouchers/tax_fix：按调用方给的无税金额改发票行的无税金额与税额，价税合计不变。

走专用受控 SQL，不走单据修改（vouchers/update）：U8 按无税金额重算时会改单价，这条路由只改金额拆分。
金额由调用方决定；桥只校验状态、expect 与取值范围，安全地写入并回读。
"""

from __future__ import annotations

from decimal import Decimal
from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import _ID_MAX, CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Amount, Scalar

MAX_LINES = 200

TAX_FIX_HELP = op_doc(
    "修正蓝字销售发票行的无税金额与税额：无税金额按请求写入，税额 = 价税合计 − 无税金额；"
    "数量、价税合计、各单价不变。",
    (
        "用法",
        (
            "type 目前只收 sale_invoice；id 是销售发票主键（SBVID）",
            "lines 1 到 200 行，每行 {id, imoney, expect: {imoney}}：id 是发票行主键（SaleBillVouchs.AutoID），"
            "不能重复，必须属于这张发票；imoney 是新的无税金额；expect.imoney 是调用方读到的当前无税金额；"
            "金额是有限数，绝对值不超过 1000000000000，最多两位小数",
            "dry_run 为 true 时在事务里跑完全部检查并给出逐行计划（detail.lines），不写库（validate）",
            "写入建议带 Idempotency-Key 头（dry_run 不能带）",
        ),
    ),
    (
        "规则",
        (
            "只修蓝字、未作废（cInvalider 为空）的发票；发票未应收审核（cVerifier 为空），没有任何应收明细（Ar_Detail），"
            "表体没有凭证线索号 cClue、凭证号 cPZNum；"
            "已复核（cChecker）与未复核都可以",
            "价税合计为正时 0 ≤ imoney ≤ 价税合计；为负时对称；为 0 时只能是 0",
            "每行写 iMoney = imoney、iTax = iSum − imoney、iNatMoney = round(imoney × 表头汇率, 2)（汇率 1 时等于 imoney）、"
            "iNatTax = iNatSum − iNatMoney",
            "不动：数量、价税合计、本币价税合计、各单价（含报价）、折扣、扣率、累计收款和表头各列",
            "按汇率算出的本币无税金额也须在 0 与本币价税合计之间",
            "四列都已是目标值的行不写；全部如此时不核对 expect，changed=false（同一请求重发即如此）",
            "有行要写时，每一行（含已是目标值的行）的 expect.imoney 都必须等于当前无税金额（两位小数）",
            "表头只做备注 cMemo 自赋值以推进 ufts（带读到的 ufts 条件，未命中 409）",
            "同一事务，发票表头行锁 UPDLOCK、ROWLOCK，单据锁与 vouchers/update 修改销售发票相同；写后在同一事务里回读，"
            "不一致回滚并返回 504",
            "响应 lines 逐行给出 id、changed、before、after（imoney、itax、inatmoney、inattax）",
            "写入分类 (销售发票 sale_invoice, tax_fix)，规则键 write:voucher:sale_invoice:tax_fix:<发票类型>："
            "放行 vouchers/update 不连带放行本路由；只读账套上仅当只读例外 type=vouchers、op=tax_fix "
            "且账套、操作员命中才穿过闸门",
            "功能权限：专用发票（26）「修改」SA03030202，普通发票（27）「修改」SA03030302；"
            "数据权限按发票表头的客户、部门、业务员、销售类型",
        ),
    ),
    (
        "错误",
        (
            "400 bad_request：请求不合法；某行不属于这张发票（field 为 lines.N.id）；imoney 或按汇率算出的本币无税金额超出范围"
            "（field 为 lines.N.imoney）",
            "404 not_found：销售发票不存在",
            "409 state_mismatch：红字发票、已作废、已应收审核、已有应收明细（已应收审核或已制单）、表体已有凭证线索号或凭证号、"
            "表头汇率无效、发票类型不支持，或表头在读取后已被修改；消息写明当前状态",
            "409 expect_mismatch：有行要写时，某行的 expect.imoney 与当前值不符（消息列出各行的期望值与实际值）",
            "504 outcome_unknown：写后回读不一致，先 vouchers/load 核对再决定是否重试",
        ),
    ),
)


def _cents(value: float, where: str) -> float:
    if Decimal(str(value)).as_tuple().exponent < -2:
        raise ValueError(f"{where} 最多两位小数")
    return value


class TaxFixExpect(BaseModel):
    model_config = ConfigDict(extra="forbid")
    imoney: Amount = Field(..., description="当前无税金额，最多两位小数")

    @field_validator("imoney")
    @classmethod
    def _imoney(cls, value: float) -> float:
        return _cents(value, "expect.imoney")


class TaxFixLineIn(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: int = Field(..., gt=0, le=_ID_MAX, strict=True, description="发票行主键 SaleBillVouchs.AutoID")
    imoney: Amount = Field(..., description="新的无税金额，最多两位小数")
    expect: TaxFixExpect = Field(..., description="当前值：{imoney}")

    @field_validator("imoney")
    @classmethod
    def _imoney(cls, value: float) -> float:
        return _cents(value, "imoney")


class VoucherTaxFixIn(CoAuth):
    type: Literal["sale_invoice"] = Field(..., description="单据类型，目前只收 sale_invoice")
    id: int = Field(..., gt=0, le=_ID_MAX, description="销售发票主键（SaleBillVouch.SBVID），1 到 2147483647")
    lines: list[TaxFixLineIn] = Field(
        ...,
        min_length=1,
        max_length=MAX_LINES,
        description="要改的行：1 到 200 行，id 不重复",
        examples=[[{"id": 900000011, "imoney": 1000.01, "expect": {"imoney": 1000.00}}]],
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"sale_invoice:{self.id}"

    @field_validator("lines")
    @classmethod
    def _unique(cls, value: list[TaxFixLineIn]) -> list[TaxFixLineIn]:
        ids = [line.id for line in value]
        if len(set(ids)) != len(ids):
            raise ValueError("lines 的 id 不能重复")
        return value


class VoucherTaxFixOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    type: Scalar = Field(None, description="单据类型")
    id: Scalar = Field(None, description="销售发票主键")
    code: Scalar = Field(None, description="发票号")
    changed: bool | None = Field(None, description="是否写了；请求的行都已是目标值时为 false")
    lines: list[dict[str, Any]] | None = Field(
        None,
        description="逐行结果：id、changed、before、after（imoney、itax、inatmoney、inattax）",
    )
