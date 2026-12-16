"""单据行数上限、货位修改、盘点单修改与档案扩展字段回归用例汇总，集中导出给 catalog / ops_run / samples。"""

from __future__ import annotations

from co.e2e.casespec.archive_fields_more import ARCHIVE_FIELDS_MORE_OPS, archive_fields_more_cases
from co.e2e.casespec.archive_fields_more_sql import archive_fields_more_samples
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.stock_check_update import STOCK_CHECK_UPDATE_OPS, stock_check_update_cases, stock_check_update_samples
from co.e2e.casespec.stock_lines_cap import STOCK_LINES_CAP_OPS, stock_lines_cap_cases, stock_lines_cap_samples
from co.e2e.casespec.stock_positions_edit import STOCK_POS_EDIT_OPS, stock_pos_edit_cases
from co.e2e.casespec.stock_positions_edit_sql import stock_pos_edit_samples

STOCK_ARC_OPS = {**STOCK_LINES_CAP_OPS, **STOCK_POS_EDIT_OPS, **STOCK_CHECK_UPDATE_OPS, **ARCHIVE_FIELDS_MORE_OPS}


def stock_arc_cases() -> list[CaseSpec]:
    return stock_lines_cap_cases() + stock_pos_edit_cases() + stock_check_update_cases() + archive_fields_more_cases()


def stock_arc_samples() -> list[tuple[str, str]]:
    return stock_lines_cap_samples() + stock_pos_edit_samples() + stock_check_update_samples() + archive_fields_more_samples()
