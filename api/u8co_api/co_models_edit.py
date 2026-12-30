"""修改、关闭和参照生单。校验规则与桥的 update/close/generate 一致。"""

from __future__ import annotations

from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field, StrictBool, field_validator, model_validator

from u8co_api.co_edit_code import keep_code_rest
from u8co_api.co_edit_dispatch_add import check_dispatch_adds
from u8co_api.co_edit_qm import check_qm_update
from u8co_api.co_gen_purchase import REF_LINE_KEYS
from u8co_api.co_gen_source import SourceType, lines_optional, source_of
from u8co_api.co_gen_special import check_special
from u8co_api.co_gen_pu_settle import SETTLE_KIND, check_settle_gen
from u8co_api.co_models_gen_row import check_at, check_gen_row, check_signed_gen_row, distinct_keys
from u8co_api.co_gen_limit import SPLIT_BY_HELP, SPLIT_NAMES, check_split_by
from u8co_api.co_gen_qm import QM_GEN_KINDS, check_qm_gen
from u8co_api.co_gen_qm_merge import check_qm_merge
from u8co_api.co_gen_red_sale import check_red_sale_invoice
from u8co_api.co_gen_sale_invoice import check_invoice_lines
from u8co_api.co_gen_sources import CoGenSource, allows_negative, check_gen_sources
from u8co_api import co_gen_sale_out as sale_out
from u8co_api.co_gen_sale_return import check_apply_update
from u8co_api.co_gen_mfg import check_mfg_update
from u8co_api.co_gen_mo import check_mo_gen
from u8co_api.co_gen_transfer import check_transfer_gen
from u8co_api.co_line_cap import SOURCES_MAX, VOUCHER_LINES_MAX
from u8co_api.co_line_ops import LINE_CONTROL_KEYS
from u8co_api.co_models_mo import CoMoCreatedLine
from u8co_api.co_models_bom import CoBomComponent, check_bom_update
from u8co_api.co_models import Cell, CoAuth, CoDocState, LineCell, nested_cells
from u8co_api.co_models_banned import BANNED as _BANNED
from u8co_api.co_models_dry import PARITY_WARNINGS_HELP, DryRunFlag, ParityWarning
from u8co_api import co_models_edit_help as text
from u8co_api.co_models_positions import without_positions
from u8co_api.co_models_serials import check_gen_serials, check_update_serials
from u8co_api.co_models_mo_update import check_mo_update
from u8co_api.co_models_wf import MASKED_FIELDS_HELP, CoLoadState, CoMergeSource
from u8co_api.co_sale_pins import check_dispatch_gen_pins
from u8co_api.co_sale_quote import check_quote_update
from u8co_api.co_vendor_price import OverwriteFlag, check_overwrite, check_vendor_price_update
from u8co_api.co_edit_pins import check_update_pins, has_update_fields
from u8co_api.errors import FieldValueError
from u8co_api.co_sale_out_joint import SALE_OUT_JOINT_HELP, SaleOutJointDispatch, check_sale_out_joint
from u8co_api.co_stmisc import check_stmisc_lines

_OUT = ConfigDict(extra="ignore")
_ID_MAX = 2147483647
# 生单来的单据中，仅 _NO_ADD 名单不能新增行；只改未审核的单据，见 docs/guide/vouchers.md#update。
# 销售出库单、材料出库单、产成品入库单不在这里拒绝新增行——来源库存的可增删行，有来源的由桥按来源决定。
# 发货单、退货单、销售发票（co_edit_dispatch_add.check_dispatch_adds）及到货单、采购退货单、采购发票、采购入库单可新增参照同一来源的行，不在这里。
_NO_ADD = ("arrival_reject",)
_SKIP_ADD = frozenset({"op"})
UpdateType = Literal[
    "sale_order", "purchase_order", "other_in", "other_out", "transfer", "purchase_in", "purchase_requisition",
    "dispatch", "sale_return", "sale_invoice", "sale_out", "product_in", "material_out", "arrival",
    # 到货拒收单（arrival_reject）：不能新增行，数量只能减少
    "purchase_return", "purchase_invoice", "ar_receipt", "ap_payment", "ar_bill", "ap_bill", "arrival_reject",
    # 供应商退款、客户退款（同收付款单，ArapEdit）；物料清单
    "ap_refund", "ar_refund", "bom",
    # 生产订单（同 U8 生产订单卡片的保存）
    "production_order",
    # 形态转换单、调拨申请单、盘点单、期初结存单；货位调整单（未审核，行可增删改）；退货申请单（改、加、删行）；
    # 组装单、拆卸单（同形态转换单，改完按整单复核套件 / 散件）
    "shape_change", "transfer_request", "stock_check", "stock_opening", "position_adjust", "sale_return_apply", "assembly", "disassembly",
    # 不合格品记录单、处理单（未审核，行可增删改）
    "scrap_record", "scrap_disposal",
    # 限额领料单（计划；分过单后只收 iplanquantity、iplannum）
    "limit_issue",
    # 领料申请单（未审核、未关闭、没有材料出库）；销售报价单（未审核，行可增删改）
    "material_app", "sale_quote",
    # 供应商存货调价单（未审核，行可增删改）
    "vendor_price_adjust",
    # 检验单、其他报检单（QmEdit，只收 head）
    "qm_incoming_check", "qm_product_check", "qm_other_check", "qm_other_inspect",
    # 不良品处理单（QmRejEdit：表头日期与自定义项，处理行可增删改）
    "qm_incoming_reject", "qm_product_reject",
]
CloseType = Literal[
    "sale_order", "dispatch", "sale_return", "sale_return_apply", "sale_quote",
    "purchase_order", "arrival", "purchase_return", "purchase_requisition",
    "material_app", "transfer_request", "limit_issue", "production_order",
]
GenerateType = Literal[
    "dispatch", "sale_out", "purchase_in", "sale_invoice",
    "material_out", "product_in", "purchase_invoice", "arrival",
    # 采购退货单（红字到货单）、到货拒收单（参照蓝字到货单）
    "purchase_return", "arrival_reject",
    # 退货单（红字发货单）
    "sale_return",
    # 报检单（QM01 ← 到货单，QM02 ← 生产订单）、检验单（QM03 ← QM01，QM04 ← QM02）
    "qm_incoming_inspect", "qm_product_inspect", "qm_incoming_check", "qm_product_check",
    # 不良品处理单（QM05 ← QM03，QM06 ← QM04）；其他检验单（QM15 ← QM11）
    "qm_incoming_reject", "qm_product_reject", "qm_other_check",
    # 调拨单参照调拨申请单；采购结算单参照采购发票（整张发票自动结算）
    "transfer", "purchase_settle",
    # 生产订单参照销售订单（ATO 模型存货）；销售订单参照销售报价单
    "production_order", "sale_order",
    # 领料申请单参照生产订单（子件 AllocateId）；采购订单参照请购单
    "material_app", "purchase_order",
]
# 检验单表头可带 items（检验项目列表），其余值不能嵌套（nested_head 把关）。
GenHead = dict[str, Cell | list[dict[str, Cell]]]
LineId = Annotated[int, Field(strict=True, gt=0, le=_ID_MAX)]


def _reserved(key: str, banned: frozenset[str]) -> bool:
    if not key:
        return True
    return key.lower() in banned


def _blocked(keys: list[str], kind: str) -> None:
    banned = _BANNED[kind]
    for key in keys:
        if _reserved(key, banned):
            raise ValueError("不能填写字段 " + key)


def _fields(row: dict[str, Cell], kind: str, skip: frozenset[str]) -> list[str]:
    found = [key for key in row if key not in skip]
    _blocked(found, kind)
    return found


def _take_line_id(row: dict[str, Cell], seen: set[int]) -> None:
    raw = row.get("line_id")
    if type(raw) is not int:
        raise ValueError("line_id 无效")
    if raw < 1 or raw > _ID_MAX:
        raise ValueError("line_id 无效")
    if raw in seen:
        raise ValueError("line_id 重复")
    seen.add(raw)


def _add_row(row: dict[str, Cell], kind: str) -> None:
    if "line_id" in row:
        raise ValueError("新增行不能带 line_id")
    _fields(row, kind, _SKIP_ADD)


def _delete_row(row: dict[str, Cell], seen: set[int]) -> None:
    _take_line_id(row, seen)
    if set(row) != LINE_CONTROL_KEYS:
        raise ValueError("删除行只能有 op 和 line_id")


def _update_row(row: dict[str, Cell], seen: set[int], kind: str) -> None:
    _take_line_id(row, seen)
    if not has_update_fields(kind, row, _fields(row, kind, LINE_CONTROL_KEYS)):
        raise ValueError("修改行至少再改一个字段")


def _check_update_row(row: dict[str, Cell], seen: set[int], kind: str) -> None:
    op = row.get("op")
    if op == "add" and kind in _NO_ADD:
        raise ValueError("该单据类型修改不能新增行")
    if op == "add":
        _add_row(row, kind)
        return
    if op == "delete":
        _delete_row(row, seen)
        return
    if op == "update":
        _update_row(row, seen, kind)
        return
    raise ValueError("op 无效")


def _check_rows(lines: list[dict[str, Cell]], kind: str) -> None:
    seen: set[int] = set()
    for row in lines:
        _check_update_row(row, seen, kind)


def _distinct_rows(lines: list[dict[str, LineCell]] | None) -> None:
    for at, row in enumerate(lines or []):
        check_at(f"lines.{at}", distinct_keys, row)


def _gen_row(row: dict[str, Cell], kind: str, seen: set[int], signed: bool = False) -> None:
    (check_signed_gen_row if signed else check_gen_row)(row, seen)
    _fields(row, kind, REF_LINE_KEYS)


def _need_lines(lines: list[dict[str, Cell]] | None, kind: str, signed: bool = False) -> None:
    if not lines:
        raise ValueError("必须指定明细")
    seen: set[int] = set()
    for at, one in enumerate(lines):
        check_at(f"lines.{at}", lambda row: _gen_row(row, kind, seen, signed=signed), one)


class CoEditBaseIn(CoAuth):
    """修改与变更（co_models_change）共用的请求体；销售出库单复合修改的 dispatch、reverify 只在修改（CoUpdateIn）里。"""

    type: UpdateType = Field(..., description=text.UPDATE_TYPE_HELP)
    id: int = Field(..., gt=0, le=_ID_MAX, description="单据主键，1 到 2147483647")
    head: GenHead | None = Field(
        None,
        description=text.UPDATE_HEAD_HELP,
    )
    lines: list[dict[str, LineCell]] | None = Field(
        None,
        max_length=VOUCHER_LINES_MAX,
        description=text.UPDATE_LINES_HELP,
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _checked(self) -> CoEditBaseIn:
        if not self.head and not self.lines:
            raise ValueError("没有要修改的内容")
        _distinct_rows(self.lines)
        without_positions(self.type, self.lines)
        check_update_serials(self.type, self.lines)
        nested_cells(self.type, self.head, self.lines)  # 检验单 head.items、物料清单行的替代料 / 定位符可以是列表
        if check_qm_update(self.type, self.head, self.lines):  # 质量单据（不良品处理单另收处理行）
            return self
        if self.type == "bom":
            check_bom_update(self.head, self.lines)
            return self
        # 生产订单走自己的名单；退货申请单走自己的名单（co_return_apply）
        if check_mo_update(self.type, self.head, self.lines) or check_apply_update(self.type, self.head, self.lines):
            return self
        if self.head:
            _blocked(keep_code_rest(self.type, self.head), self.type)  # 改单号：ccode / cdlcode / csbvcode（co_edit_code）
        check_update_pins(self.type, self.head, self.lines)  # 落库核对字段的形状：销售订单，发货单、销售出库单表头 chdefineN（co_edit_pins）
        check_quote_update(self.type, self.head, self.lines)  # 销售报价单的字段名单、日期、数量（co_sale_quote）
        check_vendor_price_update(self.type, self.head, self.lines)  # 供应商存货调价单（co_vendor_price）
        if self.lines:
            _check_rows(self.lines, self.type)
            check_dispatch_adds(self.type, self.lines)  # 发货单新增行
            check_stmisc_lines(self.type, self.lines)
            check_mfg_update(self.type, self.lines)
        return self


class CoUpdateIn(CoEditBaseIn):
    dispatch: SaleOutJointDispatch | None = Field(None, description=SALE_OUT_JOINT_HELP)
    reverify: StrictBool | None = Field(None, description="只用于销售出库单：已审核的出库单同一事务里先弃审、改完再审核")
    unverify: StrictBool | None = Field(
        None, description="只用于销售出库单：已审核的出库单同一事务里先弃审、改完不再审核（留给仓库），与 reverify 互斥"
    )

    overwrite: OverwriteFlag = None

    @model_validator(mode="after")
    def _joint(self) -> CoUpdateIn:
        check_overwrite(self.type, self.overwrite)
        check_sale_out_joint(self.type, self.dispatch, self.reverify, self.unverify)  # 销售出库单的复合修改（co_sale_out_joint）
        return self


class CoCloseIn(CoAuth):
    type: CloseType = Field(..., description=text.CLOSE_TYPE_HELP)
    id: int = Field(..., gt=0, le=_ID_MAX, description="单据主键，1 到 2147483647")
    action: Literal["close", "open"] = Field(..., description="close 关闭，open 打开")
    line_ids: list[LineId] | None = Field(
        None,
        min_length=1,
        max_length=VOUCHER_LINES_MAX,
        description=f"明细主键，1 到 {VOUCHER_LINES_MAX} 个不重复的整数。省略则处理整张单据。不能传 null",
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="before")
    @classmethod
    def _line_ids_not_null(cls, data: object) -> object:
        if isinstance(data, dict) and "line_ids" in data and data["line_ids"] is None:
            raise ValueError("line_ids 不能为 null")
        return data

    @field_validator("line_ids")
    @classmethod
    def _unique(cls, value: list[int] | None) -> list[int] | None:
        if value is None:
            return None
        if len(value) != len(set(value)):
            raise ValueError("line_ids 重复")
        return value

    @model_validator(mode="after")
    def _whole_only(self) -> CoCloseIn:
        # 销售报价单、限额领料单表体无关闭列，调拨申请单 USERPCO 不支持按行关闭。
        if self.type in ("sale_quote", "transfer_request", "limit_issue") and self.line_ids is not None:
            raise ValueError("该单据类型只支持整单关闭或打开")
        return self



# 只收 head、lines 的生单目标（调拨单、生产订单），按类型分发，避免 _checked 再加分支。
_HEAD_LINE_GEN = {
    "transfer": check_transfer_gen,  # 调拨单参照调拨申请单（co_gen_transfer）
    "production_order": check_mo_gen,  # 生产订单参照销售订单（co_gen_mo）
}


class CoGenerateIn(CoAuth):
    type: GenerateType = Field(..., description=text.GENERATE_TYPE_HELP)
    # 多来源生单用 sources 代替 id + lines（co_gen_sources），
    # 检验单合并检验用 source_ids 代替 id（co_gen_qm_merge）；其余一律必填。
    id: int | None = Field(None, gt=0, le=_ID_MAX, description=text.GENERATE_ID_HELP)
    source_type: SourceType | None = Field(
        None,
        description=text.GENERATE_SOURCE_HELP,
    )
    head: GenHead | None = Field(
        None,
        description=text.GENERATE_HEAD_HELP,
    )
    lines: list[dict[str, LineCell]] | None = Field(
        None,
        max_length=VOUCHER_LINES_MAX,
        description=text.GENERATE_LINES_HELP,
    )
    sources: list[CoGenSource] | None = Field(
        None, min_length=1, max_length=SOURCES_MAX, description=text.GENERATE_SOURCES_HELP
    )
    source_ids: list[LineId] | None = Field(None, min_length=2, max_length=20, description=text.GENERATE_SOURCE_IDS_HELP)
    merge_rules: list[str | int] | None = Field(
        None, min_length=1, max_length=1, description=text.GENERATE_MERGE_RULES_HELP
    )
    code_to_head: list[str] | None = Field(
        None, min_length=1, max_length=sale_out.CODE_TO_HEAD_MAX, description=text.GENERATE_CODE_TO_HEAD_HELP
    )
    allow_over_dispatch: StrictBool | None = Field(None, description=text.GENERATE_ALLOW_OVER_HELP)
    split_by: list[str] | None = Field(None, min_length=1, max_length=len(SPLIT_NAMES), description=SPLIT_BY_HELP)
    dry_run: DryRunFlag = False

    @model_validator(mode="before")
    @classmethod
    def _null_wh_omitted(cls, value: object) -> object:
        return sale_out.drop_null_wh(value)

    @field_validator("allow_over_dispatch", mode="before")
    @classmethod
    def _no_null_over(cls, value: object) -> object:
        # 转发时 null 会被去掉，和省略分不清；桥也不收 null。
        if value is None:
            raise FieldValueError(sale_out.ALLOW_OVER, sale_out.ALLOW_OVER + " 必须是 true 或 false")
        return value

    @field_validator("sources", mode="before")
    @classmethod
    def _no_null_sources(cls, value: object) -> object:
        if value is None:
            raise ValueError("sources 不能是 null")
        return value

    @field_validator("split_by", mode="before")
    @classmethod
    def _no_null_split(cls, value: object) -> object:
        # 转发时 null 会被去掉，和省略分不清；桥也不收 null。
        if value is None:
            raise FieldValueError("split_by", "split_by 不能是 null，省略即只按仓库分单")
        return value

    @field_validator("source_type", mode="before")
    @classmethod
    def _no_null_source(cls, value: object) -> object:
        # 显式写 null 与省略不同：省略取缺省来源，null 400（与桥 RequestsGuard.SourceFor 一致）。转发时 exclude_none
        # 会抹掉 null，只读例外的来源判定就分不清两者，所以在模型里先拒绝。
        if value is None:
            raise ValueError("source_type 不能是 null，省略即用缺省来源")
        return value

    @model_validator(mode="after")
    def _checked(self) -> CoGenerateIn:
        source = source_of(self.type, self.source_type)
        nested_cells(self.type, self.head, self.lines)
        without_positions(self.type, self.lines)
        check_gen_serials(self.type, self.lines)
        check_split_by(self.type, source, self.split_by)
        sale_out.check_code_to_head(self.type, self.code_to_head, self.head)  # 只限销售出库单（co_gen_sale_out）
        sale_out.check_allow_over(self.type, source == "dispatch" and self.lines is not None, self.allow_over_dispatch)
        # 多来源 sources、缺 id、红字销售发票（参照退货单 / 红冲）先判（_shape_done）。
        if self._shape_done(source):
            return self
        if self.type in QM_GEN_KINDS:
            check_qm_gen(self.type, self.head, self.lines)
            return self
        checker = _HEAD_LINE_GEN.get(self.type)
        if checker:
            checker(self.head, self.lines)
            return self
        if self.type == SETTLE_KIND:
            check_settle_gen(self.head, self.lines, self.year, self.date)  # 采购结算参照采购发票（co_gen_pu_settle）
            return self
        if self.type == "sale_out":
            sale_out.check_sale_out_gen(source, self.head, self.lines)  # 表头另收 ccode；行另收 cbatch、cposition（co_gen_sale_out）
            return self
        self._check_head()
        if self.type == "dispatch":
            check_dispatch_gen_pins(self.head, self.lines)  # 落库核对字段的形状，含表体 cbdefineN（co_sale_pins）
        if self.lines is not None or not lines_optional(self.type, source):  # 参照到货单的采购入库 lines 可省
            _need_lines(self.lines, self.type, signed=allows_negative(self.type, source))
        check_invoice_lines(self.type, source, self.lines, self.head)  # 扩展自定义项、isum、混开净额（co_gen_sale_invoice）
        check_special(self.type, source, self.head, self.lines or [])  # 按目标、来源的专用名单（co_gen_special）
        return self

    def _source_row(self, row: dict[str, Cell], seen: set[int]) -> None:
        signed = allows_negative(self.type, source_of(self.type, self.source_type), multi=True)
        _gen_row(row, self.type, seen, signed=signed)

    def _check_head(self) -> None:
        # 霰弹豁免：这两类的表头不按禁写名单核对，与 co_ic_match 按 SQL 读取的类型是两条规则
        if self.head and self.type not in ("purchase_invoice", "arrival"):
            _blocked(list(self.head), self.type)

    def _shape_done(self, source: str) -> bool:
        """多来源生单（sources，co_gen_sources）或红字销售发票时校验完返回 True；其余要有 id。"""
        if self.source_ids is not None or self.merge_rules is not None:  # 检验单合并检验（co_gen_qm_merge）
            body = (self.head, self.lines, self.merge_rules)
            return check_qm_merge(self.type, source, (self.id, self.sources), self.source_ids, body)
        if self.sources is not None:
            check_gen_sources(self.type, source, (self.id, self.lines, self.head), self.sources, self._source_row)
            self._check_head()
            return True
        if self.id is None:
            raise ValueError("缺少 id")
        # 红字销售发票参照退货单或红冲蓝字发票（另收 isum），lines 可省略（co_gen_red_sale）。
        if self.type == "sale_invoice" and source in ("sale_return", "sale_invoice"):
            check_red_sale_invoice(self.head, self.lines, flush=source == "sale_invoice")
            return True
        return False


class CoEditOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已保存")
    type: str = Field(description="单据类型")
    id: int = Field(description="单据主键")
    code: str = Field(description="单据编号")
    state: CoDocState = Field(description="审核状态")
    lines: int = Field(description="保存后的明细行数")
    version: int | None = Field(None, description="物料清单：版本号。替代 BOM 和其它类型省略")
    bom_type: int | None = Field(None, description="替代 BOM：2。标准 BOM 和其它类型省略")
    ident_code: str | None = Field(None, description="替代 BOM：替代标识。其它省略")
    components: list[CoBomComponent] | None = Field(
        None, description="物料清单：保存后的每行子件（主键、行号、存货、用量分子分母）。其它类型省略"
    )
    parity_warnings: list[ParityWarning] | None = Field(None, description=PARITY_WARNINGS_HELP)


class CoGenWf(BaseModel):
    model_config = ConfigDict(extra="allow")
    controlled: bool | None = Field(None, description="是否受审批流控制（IsWfControlled）")
    verify_state_new: int | None = Field(None, description="表头 iVerifyStateNew。0 未提交")


class CoGenerateOut(CoEditOut):
    source_type: str = Field(description="来源单据类型")
    source_id: int = Field(description="来源单据主键；多来源时是第一张，合并检验时是主报检单（表头）的主键")
    ids: list[int] | None = Field(None, description="销售出库按仓库拆成多张时，全部新单据主键")
    source_ids: list[int] | None = Field(None, description="多来源生单：全部来源单据主键，按请求顺序，source_id 是第一个。合并检验：请求的报检单表体行主键，与 source_id 不是同一种主键")
    wf: CoGenWf | None = Field(None, description="检验单、不良品处理单：新单据的审批流状态（未提交）。其它类型省略")
    merge_sources: list[CoMergeSource] | None = Field(
        None,
        description="不良品处理单参照合并检验的检验单：每条合并明细一项，键同检验单读取。操作员不能读取该检验单时只有所选的一条。其它省略",
    )
    masked_fields: list[str] | None = Field(None, description="merge_sources 里" + MASKED_FIELDS_HELP)
    items: int | None = Field(None, description="检验单：保存后的检验项目行数。其它类型省略")
    settle_date: str | None = Field(None, description="采购结算单：结算日期（即本次的 U8 登录日期）。其它类型省略")
    allocates: int | None = Field(None, description="生产订单：U8 按 BOM 展开的子件总行数。其它类型省略")
    details: list[CoMoCreatedLine] | None = Field(
        None,
        description="生产订单：每行的主键、行号、存货、数量、状态、子件行数、来源行和选配。其它类型省略",
    )
    warnings: list[str] | None = Field(
        None, description="生产订单：有行没有展开子件时的提示。没有则省略"
    )
    skipped_extras: list[dict[str, object]] | None = Field(
        None,
        description="销售出库生单复制来源发货行扩展自定义项时，因目标列类型或长度不兼容而跳过的项（[{source_line_id, line_id, column, reason}]）。没有则省略",
    )


class CoCloseLine(BaseModel):
    model_config = _OUT
    line_id: int = Field(description="明细主键")
    closed: bool = Field(description="该行是否已关闭")


class CoCloseOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已关闭或打开")
    type: str = Field(description="单据类型")
    id: int = Field(description="单据主键")
    action: Literal["close", "open"] = Field(description="close 关闭，open 打开")
    closed: bool = Field(description="表头关闭人是否非空")
    closed_by: str = Field(description="关闭人。打开后为空")
    closed_at: str = Field(description="关闭时间。打开后为空")
    lines: list[CoCloseLine] = Field(description="全部明细行的关闭状态")
    code: str | None = Field(None, description="生产订单编号。其它类型不返回")
    changed: int | None = Field(None, description="生产订单本次关闭或打开的行数。其它类型不返回")
    state: CoLoadState | None = Field(None, description="生产订单处理后的整单状态。其它类型不返回")
