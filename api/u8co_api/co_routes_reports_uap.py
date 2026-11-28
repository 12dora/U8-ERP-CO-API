"""通用报表路由 /v1/co/reports/uap/catalog、describe、run（只读）。汇入 co_routes_reports.REPORT_ROUTES。

三条路由都转给桥。run 的调用统计（报表标识、行数、缓存命中、桥耗时）由 co_call.call_route 统一记到
request.state（co_stats_capture.note_request、note_reply）。
"""

from __future__ import annotations

from u8co_api.co_models_reports_uap import (
    CATALOG_HELP,
    CATALOG_SUMMARY,
    DESCRIBE_HELP,
    DESCRIBE_SUMMARY,
    RUN_HELP,
    RUN_SUMMARY,
    ReportUapCatalogIn,
    ReportUapCatalogOut,
    ReportUapDescribeIn,
    ReportUapDescribeOut,
    ReportUapRunIn,
    ReportUapRunOut,
)
from u8co_api.co_report_route import TAG_REPORT
from u8co_api.co_service import run_call
from u8co_api.co_table import CoRoute
from u8co_api.errors import ApiError, unavailable

_NO_ANSWER_HINT = "稍后重试；运行报表时可缩小过滤范围或调小 limit"


def run_uap(request, caller, action: str, bridge_path: str, body) -> dict:
    """报表只读，没收到桥的结果不是「写入结果未知」：按暂时不可用返回，可以重试。"""
    try:
        return run_call(request, caller, action, bridge_path, body)
    except ApiError as exc:
        if exc.code != "outcome_unknown":
            raise
        error = unavailable("没有收到报表结果")
        error.hint = _NO_ANSWER_HINT
        raise error from exc


def _route(name: str, pair: tuple[type, type], texts: tuple[str, str]) -> CoRoute:
    # keep_null：function_id、default、options、next 等在桥给 null 时原样保留。
    return CoRoute(
        f"/v1/co/reports/uap/{name}",
        f"/v1/reports/uap/{name}",
        pair[0],
        pair[1],
        texts[0],
        texts[1],
        f"coReportUap{name.title()}",
        f"co:reports/uap/{name}",
        TAG_REPORT,
        runner=run_uap,
        keep_null=True,
    )


UAP_REPORT_ROUTES = (
    _route("catalog", (ReportUapCatalogIn, ReportUapCatalogOut), (CATALOG_SUMMARY, CATALOG_HELP)),
    _route("describe", (ReportUapDescribeIn, ReportUapDescribeOut), (DESCRIBE_SUMMARY, DESCRIBE_HELP)),
    _route("run", (ReportUapRunIn, ReportUapRunOut), (RUN_SUMMARY, RUN_HELP)),
)
