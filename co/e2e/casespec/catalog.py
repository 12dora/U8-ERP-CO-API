"""用例名单。空 bag 也能列出全部名字，供命令行在连服务器之前拒绝未知用例。"""

from __future__ import annotations

from co.e2e.casespec.mo_gen_bad import mo_gen_cases
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.po_app_fx import po_app_fx_cases
from co.e2e.casespec.po_app_price import po_app_price_cases
from co.e2e.casespec.po_from_app import po_from_app_cases
from co.e2e.casespec.vendor_price_adjust import vendor_price_adjust_cases
from co.e2e.casespec.smoke import smoke_cases
from co.e2e.casespec.doc_basic import doc_cases
from co.e2e.casespec.qm_workflow import wf_cases
from co.e2e.casespec.edit_close_gen import edit_close_gen_cases
from co.e2e.casespec.arap_gen import arap_gen_cases
from co.e2e.casespec.arc_write import cases as arc_cases
from co.e2e.casespec.gl_voucher import cases as fin_cases
from co.e2e.casespec.returns_misc import returns_misc_cases
from co.e2e.casespec.wiring import wiring_cases
from co.e2e.casespec.arc_write_more import arc_more_cases
from co.e2e.casespec.arc_project_delete import proj_cases
from co.e2e.casespec.u8_allows import u8_allows_cases
from co.e2e.casespec.bom_write import bomw_cases
from co.e2e.casespec.mo_create import moc_cases
from co.e2e.casespec.mo_create_nonstd import mon_cases
from co.e2e.casespec.report_detail import detail_cases
from co.e2e.casespec.report_stock import stock_rpt_cases
from co.e2e.casespec.stock_reads import stock_read_cases
from co.e2e.casespec.report_trace import trace_cases
from co.e2e.casespec.list_filters import list_filter_cases
from co.e2e.casespec.arc_gl import glarc_cases
from co.e2e.casespec.qm_write import qmi_cases
from co.e2e.casespec.sale_red_invoice import rs_cases
from co.e2e.casespec.sale_red_out import ro_cases
from co.e2e.casespec.sale_red_refuse import sale_red_refuse_cases
from co.e2e.casespec.so_lock import lock_cases
from co.e2e.casespec.pu_red_chain import redpur_cases
from co.e2e.casespec.stock_other_docs import sm_cases
from co.e2e.casespec.assem_reject import ar_cases
from co.e2e.casespec.transfer_gen import tg_cases
from co.e2e.casespec.material_app import ma_cases
from co.e2e.casespec.srcless import srcless_cases
from co.e2e.casespec.sale_return_so import sale_return_so_cases
from co.e2e.casespec.report_openings import open_rpt_cases
from co.e2e.casespec.arc_partner import partner_cases
from co.e2e.casespec.stock_plus import stockplus_cases
from co.e2e.casespec.mo_update import mou_cases
from co.e2e.casespec.arap_verify import arv_cases
from co.e2e.casespec.sale_invoice_withdraw import siw_cases
from co.e2e.casespec.writeoff import hx_cases
from co.e2e.casespec.writeoff_auto import hxa_cases
from co.e2e.casespec.gl_post import glpost_cases
from co.e2e.casespec.arap_voucher import av_cases
from co.e2e.casespec.openings_pu import openings_cases
from co.e2e.casespec.periods_close import periods_cases
from co.e2e.casespec.writeoff_prepay_fx import arap_more_cases
from co.e2e.casespec.writeoff_line import writeoff_line_cases
from co.e2e.casespec.writeoff_multi import writeoff_multi_cases
from co.e2e.casespec.red_offset_multi import red_multi_cases
from co.e2e.casespec.arap_voucher_bill import voucher_bill_cases
from co.e2e.casespec.ar_bill_voucher import ar_bill_voucher_cases
from co.e2e.casespec.arap_voucher_merge import voucher_merge_cases
from co.e2e.casespec.arap_voucher_income import voucher_income_cases
from co.e2e.casespec.arap_voucher_digest import voucher_digest_cases
from co.e2e.casespec.arap_voucher_redo import voucher_redo_cases
from co.e2e.casespec.arap_voucher_redo_receipt import voucher_redo_receipt_cases
from co.e2e.casespec.arap_voucher_redo_split import voucher_redo_split_cases
from co.e2e.casespec.arap_voucher_inplace import voucher_inplace_cases
from co.e2e.casespec.arap_voucher_unaudit import voucher_unaudit_cases
from co.e2e.casespec.arc_exch import exch_cases
from co.e2e.casespec.arc_reason import reason_cases
from co.e2e.casespec.arc_contrast import contrast_cases
from co.e2e.casespec.binned_sale_out import binned_sale_out_cases
from co.e2e.casespec.ia_post import ia_cases
from co.e2e.casespec.ia_u8_engine import ia_u8_engine_cases
from co.e2e.casespec.ia_opening import ia_opening_cases
from co.e2e.casespec.live_close import live_close_cases
from co.e2e.casespec.ia_voucher import ia_voucher_cases
from co.e2e.casespec.ia_estimate import ia_estimate_cases
from co.e2e.casespec.openings_arap import openings_arap_cases
from co.e2e.casespec.openings_live import openings_live_cases
from co.e2e.casespec.qm_reject import qm_reject_cases
from co.e2e.casespec.qm_reject_update import qm_reject_update_cases
from co.e2e.casespec.purchase_in_qm_reject import purchase_in_qm_reject_cases
from co.e2e.casespec.mo_comps import mo_comps_cases
from co.e2e.casespec.mo_fields import mo_fields_cases
from co.e2e.casespec.mo_progress import mo_progress_cases
from co.e2e.casespec.mo_subs_replace import mo_subs_replace_cases
from co.e2e.casespec.stock_opening import stock_opening_cases
from co.e2e.casespec.arap_extra import arap_extra_cases
from co.e2e.casespec.arap_ap_rule import arap_ap_rule_cases
from co.e2e.casespec.arap_edit_more import arap_edit_more_cases
from co.e2e.casespec.arap_proc import arap_proc_cases
from co.e2e.casespec.flip import flip_cases
from co.e2e.casespec.mo_probe import mo_probe_cases
from co.e2e.casespec.notes import notes_cases
from co.e2e.casespec.stock_binned import stock_binned_cases
from co.e2e.casespec.stock_pos_clear import stock_pos_clear_cases
from co.e2e.casespec.bad_debt import bad_debt_cases
from co.e2e.casespec.bom_alt import bom_alt_cases
from co.e2e.casespec.bom_qty import bom_more_cases
from co.e2e.casespec.notes_return import notes_more_cases
from co.e2e.casespec.notes_split import split_reg_cases
from co.e2e.casespec.stock_limit import stock_limit_cases
from co.e2e.casespec.stock_more import stock_more_cases
from co.e2e.casespec.gl_controlled import gl_controlled_cases
from co.e2e.casespec.ia_sa_fa import ia_sa_fa_cases
from co.e2e.casespec.made_inv import made_cases
from co.e2e.casespec.stock_serials import serials_cases
from co.e2e.casespec.stock_serial_list import serial_list_cases
from co.e2e.casespec.stock_serials_bins import serials_bins_cases
from co.e2e.casespec.stock_serials_gen import serials_gen_cases
from co.e2e.casespec.stock_serials_update import serials_update_cases
from co.e2e.casespec.mo_alloc import mo_alloc_cases
from co.e2e.casespec.position_adjust import position_adjust_cases
from co.e2e.casespec.pu_settle_read import pu_settle_cases
from co.e2e.casespec.pu_settle_write import pu_settle_write_cases
from co.e2e.casespec.pu_arrival_in import pu_arr_in_cases
from co.e2e.casespec.pu_aux import pu_aux_cases
from co.e2e.casespec.pu_multi_source import pu_multi_cases
from co.e2e.casespec.pu_receipt_edit import pu_receipt_edit_cases
from co.e2e.casespec.purchase_sourced_edit import purchase_sourced_edit_cases
from co.e2e.casespec.purchase_edit_extra import purchase_edit_extra_cases
from co.e2e.casespec.stock_free_edit import stock_free_edit_cases
from co.e2e.casespec.stock_project import stock_project_cases
from co.e2e.casespec.stock_project_more import stock_project_more_cases
from co.e2e.casespec.arrival_close import arrival_close_cases
from co.e2e.casespec.close_more import close_more_cases
from co.e2e.casespec.pu_invoice_fee import pu_invoice_fee_cases
from co.e2e.casespec.pu_invoice_more import pu_invoice_more_cases
from co.e2e.casespec.pu_settle_foreign import pu_settle_foreign_cases
from co.e2e.casespec.pu_settle_manual import pu_settle_man_cases
from co.e2e.casespec.qm_binned_in import qm_bin_cases
from co.e2e.casespec.qm_merged_in import qm_merged_cases
from co.e2e.casespec.qm_merge import qm_merge_cases
from co.e2e.casespec.qm_chain import qm_chain_cases
from co.e2e.casespec.unit_source import unit_source_cases
from co.e2e.casespec.qm_merge_reject import qm_merge_reject_cases
from co.e2e.casespec.qm_over_inspect import qm_over_cases
from co.e2e.casespec.qm_other_read import qm_other_cases
from co.e2e.casespec.qm_other_write import qm_other_write_cases
from co.e2e.casespec.read_columns import read_columns_cases
from co.e2e.casespec.sale_out_lines import sale_out_lines_cases
from co.e2e.casespec.sale_out_trim import sale_out_trim_cases
from co.e2e.casespec.arap_refund import arap_refund_cases
from co.e2e.casespec.exgain_replay import exgain_replay_cases
from co.e2e.casespec.refund_voucher import refund_voucher_cases
from co.e2e.casespec.fa_card_edit import fa_card_edit_cases
from co.e2e.casespec.fa_change import fa_change_cases
from co.e2e.casespec.fa_change_types import fa_change_types_cases
from co.e2e.casespec.fa_change_work import fa_change_work_cases
from co.e2e.casespec.fa_eq import fa_eq_cases
from co.e2e.casespec.settle_replay import settle_replay_cases
from co.e2e.casespec.return_apply import return_apply_cases
from co.e2e.casespec.sale_quote_cycle import sale_quote_cases
from co.e2e.casespec.sale_out_nosrc import sale_out_nosrc_cases
from co.e2e.casespec.sale_out_nosrc_update import sale_out_nosrc_update_cases
from co.e2e.casespec.sale_blue_red import blue_red_cases
from co.e2e.casespec.sale_red_invoice_edit import red_invoice_edit_cases
from co.e2e.casespec.tax_fix import tax_fix_cases  # 销售发票行税额拆分修正
from co.e2e.casespec.dispatch_add import dispatch_add_cases
from co.e2e.casespec.dispatch_hdefine_update import dispatch_hdefine_cases
from co.e2e.casespec.sale_out_hdefine_update import sale_out_hdefine_cases
from co.e2e.casespec.sale_out_joint_update import sale_out_joint_cases
from co.e2e.casespec.keep_code import keep_code_cases
from co.e2e.casespec.sale_edit_more import sale_edit_more_cases  # 销售链生单、修改与变更扩展
from co.e2e.casespec.voucher_change import voucher_change_cases  # 已审核单据变更
from co.e2e.casespec.recode import recode_cases  # 月底改码链路、已发货订单变更
from co.e2e.casespec.invoice_multi import invoice_multi_cases
from co.e2e.casespec.invoice_red_out_link import invoice_red_out_link_cases
from co.e2e.casespec.invoice_rate import invoice_rate_cases
from co.e2e.casespec.invoice_sum import invoice_sum_cases
from co.e2e.casespec.invoice_credit import invoice_credit_cases
from co.e2e.casespec.dispatch_credit import dispatch_credit_cases
from co.e2e.casespec.return_credit import return_credit_cases
from co.e2e.casespec.dispatch_line_bdefine import dispatch_bdefine_cases
from co.e2e.casespec.dispatch_unit import dispatch_unit_cases
from co.e2e.casespec.dispatch_multi_order import dispatch_multi_cases
from co.e2e.casespec.stock_arc_bundle import stock_arc_cases
from co.e2e.casespec.gl_unpost import gl_unpost_cases
from co.e2e.casespec.write_policy import write_policy_cases
from co.e2e.casespec.readonly_exception import readonly_exception_cases
from co.e2e.casespec.gl_reverse import gl_reverse_cases
from co.e2e.casespec.gl_copy import gl_copy_cases
from co.e2e.casespec.gl_cash_flow import gl_cash_flow_cases
from co.e2e.casespec.gl_net import gl_net_cases
from co.e2e.casespec.gl_fx import gl_fx_cases
from co.e2e.casespec.gl_transfer import gl_transfer_cases
from co.e2e.casespec.gl_transfer_pnl_aux import gl_transfer_pnl_aux_cases
from co.e2e.casespec.arap_gl_edit import arap_gl_edit_cases
from co.e2e.casespec.arap_zd_engine import arap_zd_engine_cases
from co.e2e.casespec.limit_issue_gen import limit_issue_gen_cases
from co.e2e.casespec.limit_issue_rows import limit_issue_rows_cases
from co.e2e.casespec.mfg_sources import mfg_source_cases
from co.e2e.casespec.mfg_stock_more import mfg_stock_more_cases
from co.e2e.casespec.mgmt_gl import mgmt_gl_cases
from co.e2e.casespec.mgmt_sa import mgmt_sa_cases
from co.e2e.casespec.col_auth import col_auth_cases
from co.e2e.casespec.col_auth_list import list_key_cases
from co.e2e.casespec.compat_drift import compat_drift_cases
from co.e2e.casespec.perm_write import perm_write_cases
from co.e2e.casespec.perm_write_gate import perm_write_gate_cases
from co.e2e.casespec.perm_write_gen import perm_write_gen_cases
from co.e2e.casespec.perm_write_granted import perm_write_granted_cases
from co.e2e.casespec.compose_chains import compose_chain_cases
from co.e2e.casespec.compose_sale_out import compose_sale_out_cases
from co.e2e.casespec.compose_sale_out_code import compose_sale_out_code_cases
from co.e2e.casespec.chain_purchase import chain_purchase_cases
from co.e2e.casespec.chain_sale import chain_sale_cases
from co.e2e.casespec.qm_wf_cycles import qm_wf_cycle_cases
from co.e2e.casespec.perm_check import perm_cases
from co.e2e.casespec.perm_module_dep import perm_module_dep_cases
from co.e2e.casespec.qm_other_update import qm_other_update_cases
from co.e2e.casespec.qm_update import qmu_cases
from co.e2e.casespec.taxno_search import taxno_cases
from co.e2e.casespec.dry_suite import dry_suite_cases
from co.e2e.casespec.rpt_acct import rpt_acct_cases
from co.e2e.casespec.rpt_cash_flow import rpt_cash_flow_cases
from co.e2e.casespec.rpt_dispatch_mo import rpt_dispatch_mo_cases
from co.e2e.casespec.rpt_uap import rpt_uap_cases
from co.e2e.casespec.rpt_cashier import rpt_cashier_cases
from co.e2e.casespec.rpt_fin import rpt_fin_cases
from co.e2e.casespec.rpt_ia import rpt_ia_cases
from co.e2e.casespec.rpt_mfg import rpt_mfg_cases
from co.e2e.casespec.rpt_pu import rpt_pu_cases
from co.e2e.casespec.rpt_qm import rpt_qm_cases
from co.e2e.casespec.rpt_forecast_margin import rpt_forecast_margin_cases
from co.e2e.casespec.rpt_sa import rpt_sa_cases
from co.e2e.casespec.rpt_sa_otif import rpt_sa_otif_cases
from co.e2e.casespec.rpt_stock_age import rpt_stock_age_cases
from co.e2e.casespec.rpt_work import rpt_work_cases


def role_report_cases() -> list[CaseSpec]:
    """按角色分族的 17 张只读报表，每张一个读用例（质量、生产、库龄、采购、销售、收付款与现金流、账务核对）。"""
    return (
        rpt_qm_cases()
        + rpt_mfg_cases()
        + rpt_stock_age_cases()
        + rpt_pu_cases()
        + rpt_sa_cases()
        + rpt_sa_otif_cases()
        + rpt_forecast_margin_cases()
        + rpt_dispatch_mo_cases()
        + rpt_uap_cases()
        + rpt_fin_cases()
        + rpt_cash_flow_cases()
        + rpt_cashier_cases()
        + rpt_acct_cases()
        + rpt_work_cases()
        + rpt_ia_cases()
    )


def opening_period_cases() -> list[CaseSpec]:
    """期初记账与期初单据、月末结账、存货核算的用例。"""
    return (
        openings_cases()  # 采购期初记账（预演、已记账时 409、坏 module）
        + periods_cases()  # 月末结账（预演逐月结账、顺序拒绝、坏 module；非测试账套 N/A）
        + ia_cases()  # 存货核算（预演记账、预演期末处理、坏 action；非测试账套 N/A）
        + openings_arap_cases()  # 应收应付期初单据（测试账套名单、启用月已结账、新增到删除的一整轮）
        + stock_opening_cases()  # 库存期初结存单（测试账套名单、库存已月结时 U8 拒绝、修改与增删行）
        + openings_live_cases()  # 已结账月份临时打开后期初单据、期初结存单的一整轮（独占，结账标志原样恢复）
        + ia_opening_cases()  # 存货核算期初记账（独占；取消必成功的账套才真记账，其余只预演）
    )


def build_cases(bag: dict) -> list[CaseSpec]:
    first = smoke_cases(bag) + wf_cases() + doc_cases(bag) + edit_close_gen_cases()
    later = returns_misc_cases() + wiring_cases() + moc_cases() + bomw_cases() + arc_more_cases() + proj_cases() + detail_cases()
    # 按角色分族的报表（role_report_cases，只读）与它们合一条语句（PLR0915）。
    later += trace_cases() + stock_rpt_cases() + stock_read_cases() + glarc_cases() + role_report_cases()
    later += list_filter_cases()
    # 质量单据新增 / 删除；检验单、其他报检单、其他检验单修改（自建自删，失败时 QMU_CLEANUP / 尽力补偿）。
    later += qmi_cases() + qmu_cases() + qm_other_update_cases() + u8_allows_cases()
    # 不良品处理单参照检验单生单、审核弃审、删除；不良品处理单修改；生产订单修改替换替代料
    # （都自建自删，失败时尽力补偿）
    later += qm_reject_cases() + qm_reject_update_cases() + purchase_in_qm_reject_cases() + mo_subs_replace_cases()
    later += mon_cases() + mo_progress_cases() + mo_comps_cases() + rs_cases() + ro_cases() + sale_red_refuse_cases()  # 生产订单子件增删改；红字销售发票、红字销售出库参照退货单
    # 红字采购链路；检验单、不良品处理单走一轮审批（自建自删，失败时尽力撤销提交并删除）。合一条语句（PLR0915）。
    later += redpur_cases() + qm_wf_cycle_cases()
    later += lock_cases()  # 销售订单 / 采购订单锁定、解锁
    later += sm_cases() + ar_cases()  # 形态转换单、调拨申请单、盘点单；组装单、拆卸单、到货拒收单
    later += tg_cases() + ma_cases()  # 调拨单参照调拨申请单；领料申请单（含参照生产订单、材料出库参照申请单）
    later += srcless_cases() + sale_return_so_cases()  # 无来源新增、产成品入库参照生产订单；退货单参照销售订单
    later += open_rpt_cases()  # 期初余额报表、凭证与单据附件列表
    later += partner_cases()  # 客户、供应商的银行账户和联系人
    later += exch_cases()  # 汇率新增（EAI）、修改删除（受控 SQL）
    later += reason_cases()  # 原因码新增、修改、删除（EAI）
    later += contrast_cases()  # 发运方式、付款条件、对照表档案；账套清单、自定义项设置
    later += stockplus_cases()  # 销售出库批号货位拆行、外币采购入库、红字退库
    later += mou_cases()  # 生产订单修改（子件全部重送）
    # 采购发票应付审核、销售发票应收审核及弃审；撤回销售发票（弃复后删除；应收已审核时删除 409）。
    later += arv_cases() + siw_cases()
    later += hx_cases()  # 应收 / 应付核销（取消核销自己清理，失败时 HX_CLEANUP 补偿）
    # 总账记账（不清理，快照还原）；记账、取消记账、删除（测试账套）；红字冲销（红字凭证自己删除，原凭证快照还原）。
    # 期间损益结转、自定义转账在带历史数据的账套上的核对（预演比对；重新生成的留给快照还原）。
    # 现金流量录入（自建银行凭证，作废并删除；已结账月份只发预演）、凭证整理与总账选项修改（测试账套，自建凭证删除、选项翻回）
    # 与它们合一条语句（PLR0915）。
    later += (glpost_cases() + gl_unpost_cases() + gl_reverse_cases() + gl_copy_cases() + gl_transfer_cases()
              + gl_transfer_pnl_aux_cases() + gl_cash_flow_cases() + gl_net_cases() + gl_fx_cases())
    later += hxa_cases()  # 应收自动核销（取消核销自己清理，失败时 HXA_CLEANUP 补偿）
    later += av_cases()  # 应收制单、取消制单（取消制单自己清理，失败时 AV_CLEANUP 补偿）
    # 应收合并制单（自建两张收款单；外币发票 + 应收单）；应收单单独制单；销售发票制单改写收入科目（自建订单、两张发货单、发票）；应收凭证重做（同样自建发票、制单）：
    # 都自己取消制单、弃审、删除清理。
    later += voucher_merge_cases() + voucher_bill_cases() + ar_bill_voucher_cases() + voucher_income_cases() + voucher_redo_cases() + voucher_redo_split_cases() + voucher_redo_receipt_cases() + voucher_inplace_cases() + voucher_digest_cases() + voucher_unaudit_cases()
    later += opening_period_cases()  # 期初、月末结账与存货核算
    later += binned_sale_out_cases()  # 有货位记录的销售出库删除
    # 预收 / 预付行核销、外币核销；多行发票按整张核销、多行蓝字发票红票对冲（取消核销 / 取消处理自己清理，失败时按号补偿）。
    # 合一条语句（PLR0915）。
    later += arap_more_cases() + writeoff_multi_cases() + writeoff_line_cases() + red_multi_cases()
    later += arap_extra_cases()  # 自动核销 include_prepay（取消核销自己清理，失败时按核销号补偿）
    later += arap_proc_cases() + arap_edit_more_cases() + arap_ap_rule_cases()  # 应收冲应付、并账、红票对冲、汇兑损益的一整轮与往来写入扩展用例
    later += notes_cases()  # 应收票据登记、结算、贴现、背书、分包结算的一整轮（取消、删票据复原，失败时倒序补偿）
    later += split_reg_cases()  # 分包票据登记、子票结算与取消、删除（可用区间逐步核对，失败时倒序补偿）
    later += notes_more_cases()  # 应收票据退回（整张、分包子票）、应付票据登记到退回（仅测试账套）的一整轮（失败时倒序补偿）
    later += bad_debt_cases()  # 坏账发生、收回、计提的一整轮（取消到处理之前、参数行复原，失败时倒序补偿）
    later += stock_more_cases()  # 库存待实测补用例：改批号日期列、保质期入库、货位盘点、单号卡片、调拨申请关闭（自建自删）
    # 有货位记录的采购入库、其他出库删除（货位台账写入时点）；取消货位：整单、按行（自建自删）与拒绝路径。合一条语句（PLR0915）。
    later += stock_binned_cases() + stock_pos_clear_cases() + stock_arc_cases()
    # 参照来料检验单生成带货位的采购入库后删除；货位调整单新建、审核、弃审、删除（货位结存回到原值，所有账套）。
    later += qm_bin_cases() + position_adjust_cases()
    # 参照合并检验的产品检验单按来源生成产成品入库后删除；材料出库、产成品入库的多来源、红字、超量、替代料（mfg_sources）；检验单合并检验生成、删除（qm_merge，按合并明细生成不良品处理单见 qm_merge_reject）；产品报检单超订单数量（qm_over_inspect）；其他报检单、其他检验单只读核对（没有数据 N/A）；
    # 采购结算单只读（读取对照、列表、增量、查找，没有数据 N/A）；出入库调整单、存货调价单、固定资产变动单与折旧报表只读核对。
    # 其他报检单新增、其他检验单生单 / 审核 / 删除的一整轮（qm_other_write_cases，自己删除，失败时尽力补偿）。
    # 退货申请单只读核对与写路由拒绝（return_apply_cases，没有数据 N/A）；经营管理报表（总账口径）只读核对（mgmt_gl_cases）；
    # 经营管理销售分析、往来账期只读核对（mgmt_sa_cases）；销售报价单新增到删除、参照生成销售订单的一整轮（sale_quote_cases）。
    # 并在同一句里，build_cases 语句数有上限。
    later += read_columns_cases() + qm_merged_cases() + mfg_source_cases() + limit_issue_gen_cases() + limit_issue_rows_cases() + stock_limit_cases() + mfg_stock_more_cases() + qm_merge_cases() + qm_merge_reject_cases() + qm_chain_cases() + unit_source_cases() + qm_over_cases() + qm_other_cases() + qm_other_write_cases() + pu_settle_cases() + pu_settle_write_cases() + ia_sa_fa_cases() + return_apply_cases() + mgmt_gl_cases() + mgmt_sa_cases() + sale_quote_cases()
    # 自建保质期存货的无来源采购入库（自建存货，本步删单删存货）；序列号入出库（账套没准备时 N/A，自建自删）。
    later += made_cases() + serials_cases() + serial_list_cases() + serials_gen_cases() + serials_update_cases() + serials_bins_cases()
    # 生产订单子件固定用量、损耗率、辅计量（自建母件、物料清单和单位，本步删除）；ATO 生产订单参照销售订单生成
    # （带 ato 固定数据的账套，生成后删除；拒绝路径），并在同一句里，build_cases 语句数有上限。
    # 替代 BOM、带自由项的清单、辅计量和分段损耗行的修改（自建母件，本步删除）。
    later += mo_alloc_cases() + mo_gen_cases() + mo_fields_cases() + bom_alt_cases()
    # 销售出库按行部分生单（跨仓库改回、第 2 步失败补偿）；总账受控科目选项关开两态（凭证删除、选项恢复）。都需要种子数据。
    # 来源库存的销售出库单修改（改数量、加行删行、换仓库 409，本步删除）。并在同一句里，build_cases 语句数有上限。
    # 无来源销售出库单新增（销售管理已启用时 409）与预演（sale_out_nosrc_cases，自建自删）。
    later += sale_out_trim_cases() + sale_out_lines_cases() + gl_controlled_cases() + sale_out_nosrc_update_cases() + sale_out_nosrc_cases()
    # 固定资产卡片新增 / 撤销本期新增（自建自删）、设备台账读取与新增（新设备留给快照还原）、拒绝路径（fa_eq）。
    # 与生产订单新增探查合一条语句（PLR0915）。
    later += fa_eq_cases() + fa_card_edit_cases() + fa_change_cases() + fa_change_types_cases() + fa_change_work_cases() + ia_estimate_cases() + mo_probe_cases()  # 生产订单新增探查：非自制件、没有物料清单的自制件（新建的订单本步删除）
    # 物料清单用量精度、只送行时表头保持、改生效日期（自建版本，本步删除）；供应商退款、客户退款：新建到删除的
    # 一整轮（自建自删）、列表与读取（没有数据 N/A）；采购手工结算（配对部分数量、红蓝入库对冲、红蓝发票对冲，
    # 自建自删，只限测试账套）；采购入库参照到货单（自建订单、到货单，本步删除）。并在同一句里，build_cases 语句数有上限。
    # 到货单整单关闭、打开（自建订单、到货单，本步删除）；退款单制单（自建、制单、取消制单、自删）。
    # 汇兑损益、采购手工结算在带历史数据的账套上按历史单据重做比对（不补偿，留给快照还原）。
    later += bom_more_cases() + arap_refund_cases() + refund_voucher_cases() + pu_settle_man_cases() + pu_settle_foreign_cases() + pu_invoice_more_cases() + pu_invoice_fee_cases() + pu_arr_in_cases() \
        + pu_multi_cases() + pu_aux_cases() + pu_receipt_edit_cases() \
        + purchase_sourced_edit_cases() + purchase_edit_extra_cases() + stock_free_edit_cases() + stock_project_cases() + stock_project_more_cases() \
        + arrival_close_cases() + close_more_cases() + po_from_app_cases() + po_app_fx_cases() + po_app_price_cases() + vendor_price_adjust_cases() + exgain_replay_cases() + settle_replay_cases() \
        + dispatch_hdefine_cases() + sale_out_hdefine_cases() + sale_out_joint_cases() \
        + keep_code_cases()  # 发货单、销售出库单修改表头扩展自定义项再审核、改单号（自建订单到出库单，本步弃审删除；并入此句，PLR0915）
    later += flip_cases()  # 临时改选项或造数据、跑完原样恢复（采购取消记账、浮动汇率、信用余额表选项、价格表、别人锁定）
    # 发货单修改新增参照来源订单的行（自建订单、发货单，本步删除）、红冲蓝字销售发票与销售发票税额拆分修正（自建订单到
    # 蓝字发票，发票删不掉时留给快照还原），与写预演等合一条语句（PLR0915）。
    # 已审核发货单、销售订单、采购订单变更（voucher_change，自建自删）与月底改码链路（recode）并入同一句。
    later += dispatch_add_cases() + dispatch_multi_cases() + voucher_change_cases() + sale_edit_more_cases() + recode_cases() + blue_red_cases() + red_invoice_edit_cases() + tax_fix_cases() + invoice_multi_cases() + invoice_red_out_link_cases() + invoice_sum_cases() + invoice_rate_cases() + invoice_credit_cases() + dispatch_credit_cases() + return_credit_cases() + dispatch_bdefine_cases() + dispatch_unit_cases() + dry_suite_cases() + taxno_cases() + compose_chain_cases() + compose_sale_out_cases() + compose_sale_out_code_cases() + arap_gl_edit_cases() + arap_zd_engine_cases()  # 写预演、名称解析、幂等结果查询、结构化错误、应付自动核销与制单（失败时 DRY_SUITE_CLEANUP 补偿）；数电号搜索、核销筛选与销售发票字段权限遮蔽；组合写入业务链路；AR/AP 制单重做坏账与总账修改冲销结转；U8 制单引擎（9P/外币9G/iJtStyle=4/合并bUnite*/现结XJ）
    # 整条业务链（订单到核销、购销一体、退货）：同一批自建单据逐步向前、逐步退回；与下面的权限核对等合一条语句（PLR0915）。
    # 存货核算记账与月末结账的真实写入：改整个账套的期间状态，独占、排在最后，各自还原（失败时尽力还原）。
    # 写入策略（write_policy_cases）：临时换本通道桥的策略文件（独占，退出时写回原文件），排在真写结账之前。
    # 只读例外（readonly_exception_cases）：在另一个配成只读、带例外的测试账套上只发预演，没配该账套记 N/A。
    # 权限核对（perm_cases）：evaluate / snapshot 与账套库独立算出的数据权限一致（只读，没配评估操作员记 N/A），
    # 排在写入策略之前，与它合一条语句（PLR0915）。
    # 字段权限遮蔽（col_auth_cases）：临时给测试操作员加字段权限行，核对置空与 masked_fields，结束删行（独占）。
    # 存货核算制单（ia_voucher_cases）：记账、制单、取消制单、恢复记账一整轮，同样独占、排在最后。
    later += chain_sale_cases() + chain_purchase_cases() + perm_cases() + perm_module_dep_cases() + col_auth_cases() + list_key_cases() + perm_write_cases() + perm_write_gate_cases() + perm_write_gen_cases() + perm_write_granted_cases() + readonly_exception_cases() + write_policy_cases() + compat_drift_cases() + ia_u8_engine_cases() + live_close_cases() + ia_voucher_cases()
    return first + arap_gen_cases() + fin_cases() + arc_cases() + later


def known_names() -> tuple[str, ...]:
    return tuple(spec.name for spec in build_cases({}))
