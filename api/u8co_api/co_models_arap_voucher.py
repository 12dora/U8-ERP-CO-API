"""应收 / 应付制单（arap/voucher）和取消制单（arap/voucher/delete）。校验规则与桥的 ArapVoucherReq 一致。"""

from __future__ import annotations

import re
from typing import Annotated, Literal

from pydantic import AfterValidator, BaseModel, ConfigDict, Field, StrictBool, StrictInt, StrictStr, model_validator

from u8co_api.co_line_cap import VOUCHER_LINES_MAX
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap import INVOICE_TYPES, ArapFlag
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.errors import FieldValueError

# 响应模型保留桥多给的字段（co/bridge/CHECKLIST.md「响应与错误码」）。
_OUT = ConfigDict(extra="allow")
_ID_MAX = 2147483647
_MERGE_MAX = 20
CASH_ITEMS_MAX = 20
_ACCOUNT_MAX = 40
_ITEM_MAX = 20
INCOME_ACCOUNTS_MAX = VOUCHER_LINES_MAX
LINE_DIGESTS_MAX = VOUCHER_LINES_MAX
DIGEST_MAX = 120
_LINE_ID = re.compile(r"^[1-9][0-9]{0,9}\Z")

VoucherDocType = Literal[
    "sale_invoice", "purchase_invoice", "ar_receipt", "ap_payment", "ar_bill", "ap_bill", "ar_refund", "ap_refund"
]
ARAP_FLAG = {
    "sale_invoice": "AR",
    "ar_receipt": "AR",
    "ar_bill": "AR",
    "ar_refund": "AR",
    "purchase_invoice": "AP",
    "ap_payment": "AP",
    "ap_bill": "AP",
    "ap_refund": "AP",
}

VOUCHER_SUMMARY = "生成往来凭证"
VOUCHER_HELP = (
    "为已审核的单据（id）生成一张总账凭证，ids 可把同侧 2 到 20 张单据合并成一张；手工编号账套可用 no 指定该期间和类别下的空闲凭证号。"
    "支持发票（现结 XJ 仅测试账套）、收付款单、退款单、应收应付单及外币与红字单据；收到 504 outcome_unknown "
    "时先在总账核对，不要直接重试。"
)
DELETE_SUMMARY = "取消应收 / 应付制单"
DELETE_HELP = (
    "按外部业务号 pz_id 删除应收（应付）制单或处理制单（含核销 9P；现结 XJ 仅测试账套）生成的凭证，并清掉单据 / 批次上的凭证号。"
    "凭证已记账、已审核、已出纳签字或期间已结账时 409。"
    "可选 type（sale_invoice 须 flag=AR，purchase_invoice 须 flag=AP）核对凭证只由该类发票生成并返回 sources；"
    "可选 ids（同制单的 ids，可混合类型）核对凭证恰好由这些单据生成并返回 sources；"
    "可选 with_arap_unverify（须同时给 type，不能和 ids 一起用）在同一事务内连带对全部来源发票执行应收 / 应付弃审（任何拒绝整笔回滚）。"
)

CASH_ITEMS_HELP = (
    "指定现金流量项目：{科目编码: 项目编码}，最多 20 个科目；省略时按「现金流量项目数据来源」推，"
    "推不出则 409。"
)


def _code(text: str, most: int) -> str | None:
    code = text.strip()
    if not code or len(code) > most or any(ch.isspace() or not ch.isprintable() for ch in code):
        return None
    return code


def check_cash_items(value: dict[str, str] | None) -> dict[str, str] | None:
    """cash_items 的形状（同桥 ArapCashItems.Parse）：键是科目编码（≤ 40 位）、值是项目编码（≤ 20 位），不含空白，
    去掉首尾空格；科目不分大小写不能重复。"""
    if value is None:
        return None
    if len(value) > CASH_ITEMS_MAX:
        raise ValueError(f"cash_items 最多 {CASH_ITEMS_MAX} 个科目")
    out: dict[str, str] = {}
    seen: set[str] = set()
    for key, item in value.items():
        account = _code(key, _ACCOUNT_MAX)
        if account is None:
            raise ValueError("cash_items 的键必须是不超过 40 位、不含空白的科目编码")
        code = _code(item, _ITEM_MAX)
        if code is None:
            raise ValueError("cash_items 的值必须是不超过 20 位、不含空白的现金流量项目编码")
        if account.upper() in seen:
            raise ValueError(f"cash_items 有重复的科目 {account}")
        seen.add(account.upper())
        out[account] = code
    return out


INCOME_TYPES = frozenset({"sale_invoice", "purchase_invoice", "ar_bill", "ap_bill"})

INCOME_ACCOUNTS_HELP = (
    "适用于销售发票、采购发票、应收单、应付单：按表体行改写收入 / 采购 / 对方科目 {表体行主键: "
    "科目编码}，最多 200 行；科目须为末级、未封存。一张销售发票加一张应收单合并时只收发票的行，其他混合类型不支持。"
)
VERIFY_FIRST_HELP = "仅发票，且须与 dry_run 一起用：预览尚未应收（应付）审核的发票会生成的凭证，审核随预演一并回滚。"


def check_income_accounts(value: dict[str, str] | None) -> dict[str, str] | None:
    """income_accounts 的形状（同桥 ArapVoucherIncome.Parse）：键是表体 AutoID（正整数，不带前导 0），值是不含空白、
    不超过 40 位的科目编码（去掉首尾空格）。"""
    if value is None:
        return None
    if len(value) > INCOME_ACCOUNTS_MAX:
        raise FieldValueError("income_accounts", f"income_accounts 最多 {INCOME_ACCOUNTS_MAX} 行")
    out: dict[str, str] = {}
    for key, account in value.items():
        if _LINE_ID.fullmatch(key) is None or int(key) > _ID_MAX:
            raise FieldValueError(f"income_accounts.{key}", "income_accounts 的键必须是发票表体行的 AutoID（正整数）")
        code = _code(account, _ACCOUNT_MAX)
        if code is None:
            raise FieldValueError(f"income_accounts.{key}", "income_accounts 的值必须是不超过 40 位、不含空白的科目编码")
        out[key] = code
    return out


IncomeAccounts = Annotated[
    dict[StrictStr, StrictStr] | None,
    AfterValidator(check_income_accounts),
    Field(description=INCOME_ACCOUNTS_HELP, examples=[{"1000101": "600104"}]),
]


OPPOSITE_ACCOUNTS_MAX = 100
OPPOSITE_ACCOUNTS_HELP = (
    "适用于销售发票、采购发票、应收单、应付单：这些科目的对方分录记到借贷另一方、金额取负（贷 100 记成借 -100），"
    "分录位置不变；往来分录不变。省略时按 U8 规则。本次凭证上没有对方分录的科目 400。"
)


def check_opposite_accounts(value: list[str] | None) -> list[str] | None:
    """opposite_accounts 的形状（同桥 ArapVoucherOpposite.Parse）：不重复的科目编码，每个不含空白、不超过 40 位（去掉首尾空格）。"""
    if value is None:
        return None
    if not 1 <= len(value) <= OPPOSITE_ACCOUNTS_MAX:
        raise FieldValueError("opposite_accounts", f"opposite_accounts 必须是 1 到 {OPPOSITE_ACCOUNTS_MAX} 个科目编码")
    out: list[str] = []
    for index, account in enumerate(value):
        code = _code(account, _ACCOUNT_MAX)
        if code is None:
            raise FieldValueError(f"opposite_accounts.{index}", "opposite_accounts 的每一项必须是不超过 40 位、不含空白的科目编码")
        if code.upper() in (one.upper() for one in out):
            raise FieldValueError(f"opposite_accounts.{index}", f"opposite_accounts 有重复的科目 {code}")
        out.append(code)
    return out


OppositeAccounts = Annotated[
    list[StrictStr] | None,
    AfterValidator(check_opposite_accounts),
    Field(description=OPPOSITE_ACCOUNTS_HELP, examples=[["660104"]]),
]


LINE_DIGESTS_HELP = (
    "适用于全部往来制单单据：按表体行给摘要 {表体行主键: 摘要}，最多 200 行，每条 1 到 120 字。"
    "只来自一行的分录用该行的；汇总几行的分录这些行都给了且相同才用，否则用整张摘要；"
    "摘要不同的分录不合并。"
)


def _digest_text(value: str) -> str | None:
    text = value.strip()
    if not text or len(text) > DIGEST_MAX or any(ord(ch) < 32 or 127 <= ord(ch) < 160 for ch in text):
        return None
    return text


def check_line_digests(value: dict[str, str] | None) -> dict[str, str] | None:
    """line_digests 的形状（同桥 ArapVoucherLineDigest.Parse）：键是表体 AutoID（正整数，不带前导 0），值是 1 到 120 字、
    不含控制字符的摘要（去掉首尾空格）。"""
    if value is None:
        return None
    if len(value) > LINE_DIGESTS_MAX:
        raise FieldValueError("line_digests", f"line_digests 最多 {LINE_DIGESTS_MAX} 行")
    out: dict[str, str] = {}
    for key, digest in value.items():
        if _LINE_ID.fullmatch(key) is None or int(key) > _ID_MAX:
            raise FieldValueError(f"line_digests.{key}", "line_digests 的键必须是发票表体行的 AutoID（正整数）")
        text = _digest_text(digest)
        if text is None:
            raise FieldValueError(f"line_digests.{key}", f"line_digests 的值必须是 1 到 {DIGEST_MAX} 字、不含控制字符的摘要")
        out[key] = text
    return out


LineDigests = Annotated[
    dict[StrictStr, StrictStr] | None,
    AfterValidator(check_line_digests),
    Field(description=LINE_DIGESTS_HELP, examples=[{"1000101": "销售示例客户甲存货B"}]),
]


CashItems = Annotated[
    dict[StrictStr, StrictStr] | None,
    AfterValidator(check_cash_items),
    Field(description=CASH_ITEMS_HELP, examples=[{"660399": "07"}]),
]


class ArapVoucherRef(BaseModel):
    model_config = ConfigDict(extra="forbid")
    type: VoucherDocType = Field(..., description="单据类型，须与 flag 同侧（允许同侧不同类型混合合并制单）")
    id: StrictInt = Field(..., ge=1, le=_ID_MAX, description="单据主键")


def top_type(top: object, listed: list) -> object:
    """带 ids 而省略顶层 type 时取第一张单据的类型。"""
    return top or (listed[0] if listed else None)


def with_top_type(body: dict) -> dict:
    """不经单路由模型校验的合并制单、取消制单请求体（组合写入里带 $ref 的步骤）：按 top_type 补顶层 type。"""
    ids = body.get("ids")
    if body.get("type") is not None or not isinstance(ids, list):
        return body
    found = top_type(None, [row.get("type") if isinstance(row, dict) else None for row in ids])
    return body if found is None else {**body, "type": found}


def merged_type(refs: list[ArapVoucherRef], top: str | None, flag: str) -> str:
    """制单、取消制单的 ids：与 flag 同侧、不重复，顶层 type 给了须在其中；返回顶层 type，省略时取第一张的。"""
    if any(ARAP_FLAG[ref.type] != flag for ref in refs):
        raise ValueError("合并制单的各单据类型必须与 flag 同侧")
    if top is not None and all(ref.type != top for ref in refs):
        raise ValueError("顶层 type 须在 ids 中出现")
    if len({(ref.type, ref.id) for ref in refs}) != len(refs):
        raise ValueError("ids 有重复的单据")
    return top_type(top, [ref.type for ref in refs])


class CoArapVoucherIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    type: VoucherDocType | None = Field(None, description="单据类型，须与 flag 同侧；用 ids 时可省略（取 ids 的）")
    id: StrictInt | None = Field(
        None, ge=1, le=_ID_MAX, description="单据主键（发票 SBVID / PBVID、收付款单和退款单 iID、应收应付单 Auto_ID）；与 ids 二选一"
    )
    ids: list[ArapVoucherRef] | None = Field(
        None,
        min_length=2,
        max_length=_MERGE_MAX,
        description="合并制单：同类型的 2 到 20 张单据 [{type, id}]，合成一张凭证；与 id 二选一",
    )
    sign: str | None = Field(None, min_length=1, max_length=2, description="凭证类别；省略按规则选（收 / 付 / 转，账套没有时用唯一的类别，有几个时 409）")
    voucher_date: str | None = Field(
        None, pattern=r"^\d{4}-\d{2}-\d{2}$", description="制单日期；省略取单据日期（请求的 date 是登录日期）"
    )
    digest: str | None = Field(None, max_length=120, description="摘要；省略取往来明细上的摘要")
    no: StrictInt | None = Field(
        None,
        ge=1,
        le=32767,
        description="可选，指定该期间和类别下的空闲凭证号（仅手工编号账套，不大于当前最大号 + 1、未被占用或锁定；"
        "开启制单序时 bMakShtSort 时须夹在前后凭证日期之间且不早于本期同类别已制单最新日期），否则 409；建议同时显式传入 sign 和 voucher_date",
    )
    cash_items: CashItems = None
    income_accounts: IncomeAccounts = None
    opposite_accounts: OppositeAccounts = None
    line_digests: LineDigests = None
    with_arap_verify: StrictBool | None = Field(None, description=VERIFY_FIRST_HELP)
    use_engine: StrictBool | None = Field(
        None,
        description="仅与 dry_run 一起用：强制走 U8 制单引擎（AP_ZD）生成分录以便与常规路径对照"
        "（不写总账凭证和单据回写，但会消耗一个 Ap_CancelNo 外部业务号并在调用期间短暂写入后清理 LockVouch）。",
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _same_side(self) -> CoArapVoucherIn:
        if (self.id is None) == (self.ids is None):
            raise ValueError("id 与 ids 必须给且只给一个（一张单据用 id，合并制单用 ids）")
        if self.ids is not None:
            self.type = merged_type(self.ids, self.type, self.flag)
        if self.type is None:
            raise ValueError("缺少 type")
        if ARAP_FLAG[self.type] != self.flag:
            raise ValueError(
                "type 与 flag 不一致（应收 AR：sale_invoice、ar_receipt、ar_bill、ar_refund；"
                "应付 AP：purchase_invoice、ap_payment、ap_bill、ap_refund）"
            )
        self._invoice_only()
        return self

    def _invoice_only(self) -> None:
        kinds = {ref.type for ref in self.ids} if self.ids is not None else {self.type}
        if len(kinds) > 1:
            self._check_mixed_rows()
        if self.income_accounts is not None and not (kinds & INCOME_TYPES):
            raise FieldValueError(
                "income_accounts", "income_accounts 只用于销售发票、采购发票、应收单或应付单"
            )
        if self.opposite_accounts is not None and not (kinds & INCOME_TYPES):
            raise FieldValueError("opposite_accounts", "opposite_accounts 只用于销售发票、采购发票、应收单或应付单")
        if self.with_arap_verify:
            if not kinds.issubset(INVOICE_TYPES):
                raise FieldValueError("with_arap_verify", "with_arap_verify 只用于销售发票、采购发票")
            if not self.dry_run:
                raise FieldValueError("with_arap_verify", "with_arap_verify 只能和 dry_run 一起用（预览未审核发票的凭证）")
        self._check_use_engine()

    def _check_mixed_rows(self) -> None:
        """混合类型的按行字段（同桥 ArapVoucherIncome / ArapVoucherLineDigest）：两张表的行主键可能相同，income_accounts 只在
        一张销售发票加一张应收单时收（键由桥按发票的行核对），line_digests 不收。"""
        pair = sorted(ref.type for ref in self.ids or []) == ["ar_bill", "sale_invoice"]
        if self.income_accounts is not None and not pair:
            raise FieldValueError("income_accounts", "混合类型合并制单只有一张销售发票加一张应收单时支持 income_accounts")
        if self.line_digests is not None:
            raise FieldValueError("line_digests", "混合类型合并制单不支持 line_digests（不同单据表的行主键可能冲突）")

    def _check_use_engine(self) -> None:
        if not self.use_engine:
            return
        if not self.dry_run:
            raise FieldValueError("use_engine", "use_engine 只能和 dry_run 一起用（对照 U8 制单引擎预演分录）")
        if self.with_arap_verify:
            raise FieldValueError("use_engine", "use_engine 不能和 with_arap_verify 一起用")
        if self.income_accounts is not None or self.opposite_accounts is not None:
            raise FieldValueError("use_engine", "use_engine 不能和 income_accounts、opposite_accounts 一起用")

    def audit_ref(self) -> str:
        refs = self.ids or []
        return "ids:" + ",".join(str(ref.id) for ref in refs)


class ArapVoucherKeyOut(BaseModel):
    model_config = _OUT
    year: int = Field(description="会计年度")
    period: int = Field(description="会计期间")
    sign: str = Field(description="凭证类别")
    no: int = Field(description="凭证号")
    num: str | None = Field(None, description="单据上回写的凭证号，如 转-0172")
    date: str | None = Field(None, description="制单日期")


class ArapVoucherLineOut(BaseModel):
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
    settle: str | None = Field(None, description="结算方式")
    bill_code: str | None = Field(None, description="该行的来源单据号（凭证行 coutid；合并制单时各行是各自单据的单号）")


class ArapVoucherIncomeOut(BaseModel):
    model_config = _OUT
    bill_code: str | None = Field(None, description="发票号")
    line_id: int = Field(description="发票表体 SaleBillVouchs.AutoID")
    inventory: str | None = Field(None, description="存货编码")
    amount: float = Field(description="收入金额（本币无税金额 iNatMoney）")
    default_account: str | None = Field(None, description="按对方科目设置 / 基本科目设置的默认收入科目；改写且取不到时为空")
    account: str = Field(description="实际用的收入科目")
    overridden: bool = Field(description="科目是 income_accounts 给的")
    entry: int = Field(description="该收入所在的分录号（合并后）")


class ArapVoucherBillOut(BaseModel):
    model_config = _OUT
    type: str = Field(description="单据类型")
    id: int = Field(description="单据主键")
    code: str | None = Field(None, description="单据号")
    vouch_type: str | None = Field(None, description="U8 单据类型代码（26 / 27 / 01 / 02 / 48 / 49 / R0 / P0）")


class CoArapVoucherOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已制单")
    acc: str | None = Field(None, description="账套号")
    flag: str = Field(description="AR 或 AP")
    type: str = Field(description="单据类型（合并制单时是第一张的）")
    id: int = Field(description="单据主键（合并制单时是第一张的）")
    code: str | None = Field(None, description="单据号（合并制单时是第一张的）")
    bills: list[ArapVoucherBillOut] | None = Field(
        None, description="本凭证覆盖的单据（按请求顺序；单张制单也有一项）。type / id / code 是第一张"
    )
    pz_id: str = Field(description="外部业务号（往来明细 cPZid = 凭证 coutno_id），取消制单要用")
    making_system: str | None = Field(
        None, description="导入凭证时用的制单系统（AR / AP，被拒时改用的 GL）；凭证上最终都写成 flag"
    )
    voucher: ArapVoucherKeyOut
    lines: list[ArapVoucherLineOut] = Field(description="凭证分录（回读）")
    income_lines: list[ArapVoucherIncomeOut] | None = Field(
        None, description="销售发票：每行表体的收入分录（默认科目、实际科目、分录号）"
    )


UNVERIFY_WITH_DROP_HELP = (
    "仅与 type（sale_invoice / purchase_invoice）一起用：在同一事务内取消制单后对全部来源发票执行应收 / 应付弃审；"
    "任何拒绝整笔回滚，凭证与审核都保持原样。支持正式调用与预演（dry_run）。"
)


class ArapVoucherDropSourceOut(BaseModel):
    model_config = _OUT
    type: str = Field(description="来源单据类型")
    id: int = Field(description="来源单据主键（发票 SBVID / PBVID、收付款单 iID、应收应付单 Auto_ID）")
    code: str = Field(description="来源单据号")
    arap_verified: bool | None = Field(
        None, description="带 with_arap_unverify 时返回，false 表示已在同一事务内应收 / 应付弃审"
    )


class CoArapVoucherDeleteIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    pz_id: str = Field(..., pattern=r"^(AR|AP)[0-9]{1,20}$", description="外部业务号（AR… / AP…），前缀须与 flag 一致")
    type: StrictStr | None = Field(
        None,
        description="可选：限定凭证只由该类发票生成（sale_invoice 须 flag=AR，purchase_invoice 须 flag=AP）；"
        "给出后核对来源并在响应返回 sources；只读账套开放取消制单时必填。给 ids 时是其中一张单据的类型，可省略（取第一张的）",
    )
    ids: list[ArapVoucherRef] | None = Field(
        None,
        min_length=2,
        max_length=_MERGE_MAX,
        description="可选：合并制单的全部单据 [{type, id}]，2 到 20 张，可混合类型；凭证须恰好由它们生成，否则 409。响应返回 sources",
    )
    with_arap_unverify: StrictBool | None = Field(None, description=UNVERIFY_WITH_DROP_HELP)
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _same_flag(self) -> CoArapVoucherDeleteIn:
        if self.pz_id[:2] != self.flag:
            raise ValueError("pz_id 与 flag 不一致（AR 开头是应收、AP 开头是应付）")
        if self.ids is not None:
            self.type = merged_type(self.ids, self.type, self.flag)
            if self.with_arap_unverify:
                raise FieldValueError("with_arap_unverify", "with_arap_unverify 不能和 ids 一起用")
            return self
        if self.type is not None and self.type not in INVOICE_TYPES:
            raise FieldValueError("type", "type 只能是 sale_invoice 或 purchase_invoice")
        if self.type is not None and ARAP_FLAG[self.type] != self.flag:
            raise FieldValueError("type", "type 与 flag 不一致（sale_invoice 须为 AR，purchase_invoice 须为 AP）")
        if self.with_arap_unverify and self.type is None:
            raise FieldValueError(
                "with_arap_unverify", "with_arap_unverify 必须同时指定 type（sale_invoice 或 purchase_invoice）"
            )
        return self

    def audit_ref(self) -> str:
        return self.pz_id


class CoArapVoucherDeleteOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已取消")
    acc: str | None = Field(None, description="账套号")
    flag: str = Field(description="AR 或 AP")
    pz_id: str = Field(description="已取消的外部业务号")
    deleted: bool = Field(description="凭证已删除")
    voucher: ArapVoucherKeyOut | None = Field(None, description="删掉的凭证")
    sources: list[ArapVoucherDropSourceOut] | None = Field(
        None, description="请求带 type 或 ids 时返回本凭证覆盖的全部来源单据；带 with_arap_unverify 时每项另含 arap_verified: false"
    )
