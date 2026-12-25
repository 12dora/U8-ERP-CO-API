"""「U8 允许、接口不拦」各项用例的汇总登记：总账红字、存货长编码、项目额外栏目、检验单按模板必输。"""

from __future__ import annotations

from co.e2e.casespec.arc_open import ARC_OPEN_OPS, arc_open_cases
from co.e2e.casespec.arc_project_more import ARC_PROJECT_OPS, arc_project_cases
from co.e2e.casespec.gl_red import GL_RED_OPS, gl_red_cases
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.qm_tpl_optional import QM_OPT_CLEANUP, QM_OPT_OPS, qm_opt_cases

U8_ALLOWS_OPS = {**GL_RED_OPS, **ARC_OPEN_OPS, **ARC_PROJECT_OPS, **QM_OPT_OPS}
U8_ALLOWS_CLEANUP = QM_OPT_CLEANUP


def u8_allows_cases() -> list[CaseSpec]:
    return gl_red_cases() + arc_open_cases() + arc_project_cases() + qm_opt_cases()
