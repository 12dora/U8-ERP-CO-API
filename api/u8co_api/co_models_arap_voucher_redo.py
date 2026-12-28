"""凭证重做（arap/voucher/redo）：按来源单据重拼应收应付生成的凭证，原号保存。校验规则与桥的 ArapVoucherRedoReq 一致。"""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, ConfigDict, Field, StrictBool, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap import ArapFlag
from u8co_api.co_models_arap_voucher import (
    ARAP_FLAG,
    INCOME_TYPES,
    ArapVoucherIncomeOut,
    IncomeAccounts,
    LineDigests,
    OppositeAccounts,
    VoucherDocType,
)
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.errors import FieldValueError

_OUT = ConfigDict(extra="allow")

REDO_SUMMARY = "重做应收应付凭证"
REDO_HELP = (
    "按来源单据重新生成凭证并原号保存，支持 8 类应收应付单据（现金、银行结算的收付款单和退款单除外）。凭证号、制单日期、外部业务号不变；只改请求给出的摘要、收入或对方科目和按行摘要，"
    "其余沿用原凭证，数量取自单据。rebuild: true 按当前制单规则整张重拼（不沿用原科目、摘要、辅助项和附单据数，允许合并原逐行拆分的往来行，"
    "正式提交须带 expect.rows_hash 与 expect.after_hash）。"
    "在 U8 客户端手工修改过的内容会被覆盖（见 hand_edited）。建议先 dry_run 核对分录，提交时带 expect.rows_hash。"
    "收到 504 时重新预演，再以新的 expect 和幂等键提交（repair: true 仅修复旧版遗留的凭证）。"
)


class RedoExpect(BaseModel):
    model_config = ConfigDict(extra="forbid")
    rows_hash: str = Field(..., pattern=r"^[0-9a-f]{64}$", description="预览返回的 rows_hash；与当前凭证不同时 409")
    after_hash: str | None = Field(
        None,
        pattern=r"^[0-9a-f]{64}$",
        description="仅 rebuild 模式使用（正式提交必填）：预览返回的 after_hash；按当前设置重拼的结果与预览不同时 409",
    )


class CoArapVoucherRedoIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    type: VoucherDocType = Field(..., description="凭证来源单据类型（须与 flag 同侧）")
    pz_id: str = Field(..., pattern=r"^(AR|AP)[0-9]{1,20}$", description="凭证的外部业务号（往来明细 cPZid = 凭证 coutno_id）")
    digest: str | None = Field(None, max_length=120, description="整张凭证的新摘要；省略时各单据沿用当前摘要")
    income_accounts: IncomeAccounts = None
    opposite_accounts: OppositeAccounts = None
    line_digests: LineDigests = None
    expect: RedoExpect | None = Field(None, description="预览时的凭证行摘要，防止提交前凭证或重拼结果被改")
    repair: StrictBool | None = Field(
        None,
        description="true：仅补完旧版导入器重做中断后来源列被清空的历史凭证（正常凭证不做修改），返回凭证现状；"
        "保存后中断的重做：重新预演后以新的 expect 和幂等键提交。不能与 digest、income_accounts、opposite_accounts、line_digests、expect、rebuild 同给",
    )
    rebuild: StrictBool | None = Field(
        None,
        description="true：按当前制单规则整张重拼（跳过沿用原凭证收入科目、摘要和附单据数，部门/业务员等辅助项同样按当前规则重置），"
        "往来分录改为按来源单据校验合计（允许合并原逐行拆分的往来行）；正式提交必须带 expect.rows_hash 和 expect.after_hash"
        "（先 dry_run 预览），不能与 repair 同给",
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _repair_alone(self) -> CoArapVoucherRedoIn:
        if self.pz_id[:2] != self.flag:
            raise FieldValueError("pz_id", "pz_id 与 flag 不一致（AR 开头是应收、AP 开头是应付）")
        if ARAP_FLAG[self.type] != self.flag:
            raise FieldValueError("type", f"type（{self.type}）与 flag（{self.flag}）不一致")
        if self.income_accounts is not None and self.type not in INCOME_TYPES:
            raise FieldValueError("income_accounts", "income_accounts 只用于销售发票、采购发票、应收单或应付单")
        if self.opposite_accounts is not None and self.type not in INCOME_TYPES:
            raise FieldValueError("opposite_accounts", "opposite_accounts 只用于销售发票、采购发票、应收单或应付单")
        if self.repair and self.rebuild:
            raise FieldValueError("repair", "repair 不能与 rebuild 同给")
        edits = (self.digest, self.income_accounts, self.opposite_accounts, self.line_digests, self.expect)
        if self.repair and any(value is not None for value in edits):
            raise FieldValueError(
                "repair", "repair 只补完上次中断的重做，不能同时给 digest、income_accounts、opposite_accounts、line_digests、expect"
            )
        self._check_rebuild_expect()
        return self

    def _check_rebuild_expect(self) -> None:
        if not self.rebuild:
            if self.expect is not None and self.expect.after_hash is not None:
                raise FieldValueError("expect.after_hash", "expect.after_hash 仅可与 rebuild: true 同时使用")
            return
        if self.dry_run:
            return
        if self.expect is None:
            raise FieldValueError("expect", "rebuild 正式提交必须带 expect.rows_hash 和 expect.after_hash（先用 dry_run 预览确认）")
        if self.expect.after_hash is None:
            raise FieldValueError("expect.after_hash", "rebuild 正式提交必须带 expect.after_hash（先用 dry_run 预览确认）")

    def audit_ref(self) -> str:
        return self.pz_id


class ArapVoucherRedoKeyOut(BaseModel):
    model_config = _OUT
    year: int = Field(description="会计年度")
    period: int = Field(description="会计期间")
    sign: str = Field(description="凭证类别")
    no: int = Field(description="凭证号（不变）")
    num: str | None = Field(None, description="凭证号，如 转-0172")
    date: str | None = Field(None, description="制单日期（不变）")
    pz_id: str = Field(description="外部业务号（不变）")


class ArapVoucherRedoRowOut(BaseModel):
    model_config = _OUT
    inid: int = Field(description="分录号")
    account: str = Field(description="科目编码")
    account_name: str | None = Field(None, description="科目名称")
    digest: str = Field(description="摘要")
    debit: float = Field(description="借方金额")
    credit: float = Field(description="贷方金额")
    qty: float = Field(description="数量（没有数量核算的科目为 0）")
    customer: str | None = Field(None, description="客户")
    supplier: str | None = Field(None, description="供应商")
    item: str | None = Field(None, description="项目")
    bill_code: str | None = Field(None, description="来源单据号（凭证行 coutid）")


class ArapVoucherRedoLineOut(BaseModel):
    model_config = _OUT
    id: int = Field(description="表体行主键（income_accounts、line_digests 的键）")
    inv_code: str = Field(description="存货编码")
    inv_name: str | None = Field(None, description="存货名称")
    amount: float = Field(description="本币无税金额")


class ArapVoucherRedoBillOut(BaseModel):
    model_config = _OUT
    type: str = Field(description="单据类型 sale_invoice")
    id: int = Field(description="单据主键")
    code: str | None = Field(None, description="单据号")
    vouch_type: str | None = Field(None, description="U8 单据类型代码，如 26、R0、48")
    digest: str | None = Field(None, description="该单据当前（重做前）的整张摘要；无法确定时为 null")
    lines: list[ArapVoucherRedoLineOut] = Field(default_factory=list, description="有收入或对方分录的表体行")


class ArapVoucherRedoPoolOut(BaseModel):
    model_config = _OUT
    lines: list[int] = Field(description="金额、数量相同的表体行")
    accounts: list[str] = Field(description="上述各行合计对应的收入科目（每行一个，按科目排序），无法区分各行对应的具体科目")


class CoArapVoucherRedoOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已重做（预演为 true 且 dry_run 为 true）")
    acc: str | None = Field(None, description="账套号")
    flag: str = Field(description="AR")
    type: str = Field(description="sale_invoice")
    pz_id: str = Field(description="外部业务号（不变）")
    voucher: ArapVoucherRedoKeyOut
    bills: list[ArapVoucherRedoBillOut] | None = Field(None, description="凭证的来源单据及其表体行（按往来分录的顺序）")
    current_accounts: dict[str, str] | None = Field(
        None, description="可确定的表体行现用科目 {行主键: 科目}（全部单据，不含 pooled_accounts 的行）；重做时未指定的行沿用"
    )
    pooled_accounts: list[ArapVoucherRedoPoolOut] | None = Field(
        None,
        description="金额、数量相同、分在几个科目上、无法逐行确定的表体行（不在 current_accounts 里）；都不指定时沿用原分录，"
        "给了其中一行时其余各行按 U8 科目设置取（列进 reset_lines）",
    )
    before: list[ArapVoucherRedoRowOut] = Field(description="重做前的凭证分录")
    after: list[ArapVoucherRedoRowOut] = Field(description="重做后的凭证分录（正式重做时已回读核对；repair 同 before）")
    hand_edited: bool = Field(description="凭证有 U8 客户端修改的痕迹（来源单据号为空或「单号 分录号」、来源列不是本凭证的）；重做会覆盖")
    rows_hash: str = Field(description="重做前分录的摘要，提交时放进 expect.rows_hash")
    after_hash: str | None = Field(None, description="重做后分录的摘要（预演按拼出的分录算，正式重做按回读，repair 同 rows_hash）")
    reset_lines: list[int] | None = Field(None, description="未指定且无法确定现用科目的行，按 U8 科目设置取")
    reset_digest_lines: list[int] | None = Field(
        None, description="未指定 line_digests 且无法确定现有按行摘要的行，改用整张摘要（凭证没有按行摘要时为空）"
    )
    repaired: bool | None = Field(None, description="本次先补完了上次中断的重做（已提交）")
    needs_repair: bool | None = Field(None, description="预演时发现上次重做中断，正式提交时会先补完")
    rebuild: bool | None = Field(None, description="请求带 rebuild: true 时返回 true")
    income_lines: list[ArapVoucherIncomeOut] | None = Field(None, description="各表体行的收入或对方分录（默认科目、实际科目、分录号）")
