"""单据行数上限、货位修改、盘点单修改、行上货位与档案扩展字段回归用例汇总，集中导出给 catalog / ops_run / samples。"""

from __future__ import annotations

from co.e2e.casespec.archive_fields_more import ARCHIVE_FIELDS_MORE_OPS, archive_fields_more_cases
from co.e2e.casespec.archive_fields_more_sql import archive_fields_more_samples
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.shelf_out import SHELF_OPS, shelf_cases
from co.e2e.casespec.shelf_out_sql import shelf_out_samples
from co.e2e.casespec.stock_bins import STOCK_BINS_OPS, stock_bins_cases
from co.e2e.casespec.stock_bins_sql import stock_bins_samples
from co.e2e.casespec.stock_check_update import STOCK_CHECK_UPDATE_OPS, stock_check_update_cases, stock_check_update_samples
from co.e2e.casespec.stock_check_verify import STOCK_CHECK_VERIFY_OPS, stock_check_verify_cases, stock_check_verify_samples
from co.e2e.casespec.stock_lines_cap import STOCK_LINES_CAP_OPS, stock_lines_cap_cases, stock_lines_cap_samples
from co.e2e.casespec.stock_multibin import STOCK_MULTIBIN_OPS, stock_multibin_cases
from co.e2e.casespec.stock_multibin_kinds import STOCK_MULTIBIN_KINDS_OPS, stock_multibin_kinds_cases
from co.e2e.casespec.stock_multibin_sources import STOCK_MULTIBIN_SOURCES_OPS, stock_multibin_sources_cases
from co.e2e.casespec.stock_multibin_sql import stock_multibin_samples
from co.e2e.casespec.stock_positions_edit import STOCK_POS_EDIT_OPS, stock_pos_edit_cases
from co.e2e.casespec.stock_positions_edit_sql import stock_pos_edit_samples
from co.e2e.casespec.stock_scrap import STOCK_SCRAP_OPS, stock_scrap_cases
from co.e2e.casespec.stock_scrap_sql import stock_scrap_samples

STOCK_ARC_OPS = {**STOCK_LINES_CAP_OPS, **STOCK_POS_EDIT_OPS, **STOCK_CHECK_UPDATE_OPS, **STOCK_CHECK_VERIFY_OPS, **ARCHIVE_FIELDS_MORE_OPS, **STOCK_BINS_OPS,
                 **STOCK_MULTIBIN_OPS, **STOCK_MULTIBIN_KINDS_OPS, **STOCK_MULTIBIN_SOURCES_OPS, **STOCK_SCRAP_OPS, **SHELF_OPS}


def stock_arc_cases() -> list[CaseSpec]:
    rows = stock_lines_cap_cases() + stock_pos_edit_cases() + stock_check_update_cases() + stock_check_verify_cases()
    rows += archive_fields_more_cases() + stock_bins_cases() + stock_multibin_cases() + stock_multibin_kinds_cases()
    return rows + stock_multibin_sources_cases() + stock_scrap_cases() + shelf_cases()


def stock_arc_samples() -> list[tuple[str, str]]:
    rows = stock_lines_cap_samples() + stock_pos_edit_samples() + stock_check_update_samples() + stock_check_verify_samples()
    rows += archive_fields_more_samples() + stock_bins_samples() + stock_multibin_samples()
    return rows + stock_scrap_samples() + shelf_out_samples()
