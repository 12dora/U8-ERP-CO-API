"""客户资质字段、固定资产卡片扩展字段、费用项目读写与使用中拒绝、应付票据拒绝回归用例。"""

from __future__ import annotations

from co.e2e.casespec.archive_fields_more_sql import (
    cus_qual_pick_sql,
    cus_qual_read_sql,
    exp_class_pick_sql,
    exp_in_use_pick_sql,
    fa_card_pick_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.fa_eq import CARD, _fa_state, _key
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run

_CUS_FIELDS = "/v1/archives/customer_fields"
_ARC_CREATE = "/v1/archives/create"
_ARC_UPDATE = "/v1/archives/update"
_ARC_DELETE = "/v1/archives/delete"
_ARC_GET = "/v1/archives/get"
_NOTES_PROC = "/v1/notes/process"
_AP_REFUSED = "U8 应付票据没有贴现、背书功能，只支持结算（settle）、退回（return）"


def _cus_qual(run: _Run) -> tuple[str, str]:
    parts = run.pick(cus_qual_pick_sql(), 2)
    if parts is None:
        raise _NotApplicable("挑不到在用客户或供应商")
    cus, ven = parts
    fields = {
        "cprimaryven": ven, "licence_date": "1", "licence_sdate": "2026-01-01", "licence_edate": "2026-12-31",
        "licence_adays": "30", "licence_no": "LIC-E2E-01", "licence_range": "测试范围",
        "business_date": "1", "business_sdate": "2026-01-01", "business_edate": "2026-12-31",
        "business_adays": "15", "business_no": "BUS-E2E-01", "business_range": "经营范围",
        "cus_licence_no": "CLIC01", "gsp_auth_no": "GSP-E2E-01", "gsp_auth_range": "GSP范围",
        "gsp_sdate": "2026-01-01", "gsp_edate": "2026-12-31", "gsp_adays": "10",
    }
    res = run.ok(_CUS_FIELDS, {"code": cus, "fields": fields}, "写客户资质字段")
    prev = res.get("before")
    if not isinstance(prev, dict):
        raise _Fail("响应缺 before")
    try:
        snap = run.cell(cus_qual_read_sql(cus))
        if snap != f"{ven}|1|2026-01-01|2026-12-31|GSP-E2E-01":
            raise _Fail(f"资质字段回读不符：{snap}")
    finally:
        run.ok(_CUS_FIELDS, {"code": cus, "fields": prev}, "还原客户资质字段")
    return "PASS", f"客户 {cus} 19 项资质与主要供应商写入、回读并还原通过"


def _cus_qual_400(run: _Run) -> tuple[str, str]:
    parts = run.pick(cus_qual_pick_sql(), 2)
    if parts is None:
        raise _NotApplicable("挑不到在用客户")
    cus = parts[0]
    for sk, ek in (("licence_sdate", "licence_edate"), ("business_sdate", "business_edate"), ("gsp_sdate", "gsp_edate")):
        st, pl = run.send(_CUS_FIELDS, {"code": cus, "fields": {sk: "2026-12-31", ek: "2026-01-01"}})
        if st != 400:
            raise _Fail(f"倒置日期 {sk}/{ek} 应 400，实际 {st} {pl.get('message')}")
    st, pl = run.send(_CUS_FIELDS, {"code": cus, "fields": {"cprimaryven": "NO_SUCH_VEN_999"}})
    if st != 409 or pl.get("code") != "cprimaryven_invalid":
        raise _Fail(f"不存在主要供应商应 409 cprimaryven_invalid，实际 {st} {pl.get('code')}")
    return "PASS", f"客户 {cus} 倒置日期 400 与未知主要供应商 409 通过"


def _cus_qual_dry(run: _Run) -> tuple[str, str]:
    parts = run.pick(cus_qual_pick_sql(), 2)
    if parts is None:
        raise _NotApplicable("挑不到在用客户")
    cus, ven = parts
    before = run.cell(cus_qual_read_sql(cus))
    res = run.ok(_CUS_FIELDS, {"code": cus, "fields": {"cprimaryven": ven, "gsp_auth_no": "DRY-GSP"}, "dry_run": True}, "预演客户资质")
    if res.get("mode") != "validate" or run.cell(cus_qual_read_sql(cus)) != before:
        raise _Fail(f"客户资质预演 mode={res.get('mode')} 或数据有变化")
    return "PASS", f"客户 {cus} 资质预演 validate，数据未变"


def _fa_more(run: _Run) -> tuple[str, str]:
    fa = _fa_state(run)
    parts = run.pick(fa_card_pick_sql(), 2)
    if parts is None:
        raise _NotApplicable("挑不到在役未锁定固定资产卡片")
    code, ven = parts
    key = _key(code, fa.day)
    fields = {
        "series_num": "SN-E2E-001", "commodity_code": "CM-E2E-001", "pur_date": "2026-01-15",
        "build_area": "1234.5678", "build_num": "12", "machin_num": "34", "machin_w": "1000000",
    }
    if ven:
        fields["vendor_code"] = ven
    res = run.ok(_ARC_UPDATE, dict(key, fields=fields), "写卡片扩展字段")
    prev = res.get("previous")
    if not isinstance(prev, dict):
        raise _Fail("卡片响应缺 previous")
    try:
        got = run.ok(_ARC_GET, key, "回读卡片").get("fields") or {}
        if str(got.get("series_num")) != "SN-E2E-001" or str(got.get("build_num")) != "12":
            raise _Fail(f"卡片扩展字段回读不符：{got}")
    finally:
        run.ok(_ARC_UPDATE, dict(key, fields=prev), "还原卡片扩展字段")
    return "PASS", f"固定资产卡片 {code} 扩展字段（含 build_area=1234.5678、machin_w=1000000）写入、回读并还原通过"


def _fa_more_400(run: _Run) -> tuple[str, str]:
    fa = _fa_state(run)
    parts = run.pick(fa_card_pick_sql(), 2)
    if parts is None:
        raise _NotApplicable("挑不到在役未锁定固定资产卡片")
    key = _key(parts[0], fa.day)
    for label, flds in (("坏日期", {"pur_date": "2026/01/01"}), ("超界年份", {"pur_date": "1700-01-01"}), ("负整数", {"build_num": "-1"}), ("未知供应商", {"vendor_code": "NO_VEN_999"})):
        st, pl = run.send(_ARC_UPDATE, dict(key, fields=flds, dry_run=True))
        if st != 400:
            raise _Fail(f"{label} 应 400，实际 {st} {pl.get('message')}")
    return "PASS", f"固定资产卡片 {parts[0]} 坏日期 / 超界年份 / 负整数 / 未知供应商均 400"


def _exp_cycle(run: _Run) -> tuple[str, str]:
    cls = run.cell(exp_class_pick_sql())
    if not cls:
        raise _NotApplicable("账套没有费用项目分类 ExpItemClass")
    code = "EXP991"
    st_bad, pl_bad = run.send(_ARC_CREATE, {"archive": "expense_item", "code": code, "fields": {"name": "缺分类"}})
    if st_bad != 409 or "费用项目分类" not in str(pl_bad.get("message") or ""):
        raise _Fail(f"缺分类应 409 U8 原文，实际 {st_bad} {pl_bad.get('message')}")
    dry = run.ok(_ARC_CREATE, {"archive": "expense_item", "code": code, "fields": {"name": "E2E预演费用", "cexpccode": cls}, "dry_run": True}, "预演费用项目")
    if dry.get("mode") != "validate":
        raise _Fail(f"费用项目预演应 validate，实际 {dry.get('mode')}")
    run.ok(_ARC_CREATE, {"archive": "expense_item", "code": code, "fields": {"name": "E2E费用项", "cexpccode": cls}}, "新增费用项目")
    try:
        run.ok(_ARC_UPDATE, {"archive": "expense_item", "code": code, "fields": {"name": "E2E费用项改名"}}, "修改费用项目")
    finally:
        run.ok(_ARC_DELETE, {"archive": "expense_item", "code": code}, "删除费用项目")
    return "PASS", f"费用项目 {code} 缺分类 409、预演、新增、修改、删除通过"


def _exp_in_use_409(run: _Run) -> tuple[str, str]:
    code = run.cell(exp_in_use_pick_sql())
    if not code:
        raise _NotApplicable("账套没有已被单据引用的费用项目")
    st, pl = run.send(_ARC_DELETE, {"archive": "expense_item", "code": code})
    if st != 409 or pl.get("code") != "u8_rejected" or "使用" not in str(pl.get("message") or ""):
        raise _Fail(f"已使用费用项目删除应 409 u8_rejected，实际 {st} {pl.get('code')} {pl.get('message')}")
    return "PASS", f"已使用费用项目 {code} 删除被 U8 拒绝 409：{pl.get('message')}"


def _note_ap_refused(run: _Run) -> tuple[str, str]:
    for op in ("discount", "endorse"):
        body: dict = {"flag": "AP", "op": op, "note": "N001"}
        if op == "discount":
            body["bank_code"] = "100201"
        else:
            body.update({"vendor": "V001", "ap_lines": [{"type": "01", "id": 1, "amount": 10}]})
        st, pl = run.send(_NOTES_PROC, body)
        if st != 400 or _AP_REFUSED not in str(pl.get("message") or ""):
            raise _Fail(f"AP {op} 应 400「{_AP_REFUSED}」，实际 {st} {pl.get('message')}")
    return "PASS", f"AP discount / endorse 均 400 透传统一文案：{_AP_REFUSED}"


def _op(fn):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, fn)

    return run_op


ARCHIVE_FIELDS_MORE_OPS = {
    "arc_cus_qual": _op(_cus_qual),
    "arc_cus_qual_400": _op(_cus_qual_400),
    "arc_cus_qual_dry": _op(_cus_qual_dry),
    "arc_fa_more": _op(_fa_more),
    "arc_fa_more_400": _op(_fa_more_400),
    "arc_exp_cycle": _op(_exp_cycle),
    "arc_exp_in_use_409": _op(_exp_in_use_409),
    "note_ap_refused": _op(_note_ap_refused),
}


def archive_fields_more_cases() -> list[CaseSpec]:
    cus_tags = frozenset(("arc:customer", "arc:write"))
    fa_tags = frozenset(("arc:" + CARD, "arc:write"))
    exp_tags = frozenset(("arc:expense_item", "arc:write"))
    return [
        CaseSpec("arc-cus-fields-qualification", "客户资质与主要供应商 19 项写入、回读并还原", (),
                 (Step("custom", sql_name="arc_cus_qual", id_from="none"),), True, tags=cus_tags, routes=(_CUS_FIELDS,)),
        CaseSpec("arc-cus-fields-qualification-400", "客户资质倒置日期 400 与未知主要供应商 409", (),
                 (Step("custom", sql_name="arc_cus_qual_400", id_from="none"),), True, tags=cus_tags, routes=(_CUS_FIELDS,)),
        CaseSpec("arc-cus-fields-qualification-dry", "客户资质字段预演 validate，原值不变", (),
                 (Step("custom", sql_name="arc_cus_qual_dry", id_from="none"),), True, tags=cus_tags, routes=(_CUS_FIELDS,)),
        CaseSpec("fa-card-edit-more", "固定资产卡片 8 项扩展字段含小数与 >=1e6 写入、回读并还原", (),
                 (Step("custom", sql_name="arc_fa_more", id_from="none"),), True, optional=True, tags=fa_tags, routes=(_ARC_UPDATE, _ARC_GET)),
        CaseSpec("fa-card-edit-more-400", "固定资产卡片扩展字段坏日期 / 负整数 / 未知供应商 400", (),
                 (Step("custom", sql_name="arc_fa_more_400", id_from="none"),), True, optional=True, tags=fa_tags, routes=(_ARC_UPDATE,)),
        CaseSpec("arc-expense-item-cycle", "费用项目缺分类 409、预演、新增、修改、删除", (),
                 (Step("custom", sql_name="arc_exp_cycle", id_from="none"),), True, tags=exp_tags, routes=(_ARC_CREATE, _ARC_UPDATE, _ARC_DELETE)),
        CaseSpec("arc-expense-item-in-use-409", "已使用费用项目删除被 U8 拒绝 409", (),
                 (Step("custom", sql_name="arc_exp_in_use_409", id_from="none"),), True, tags=exp_tags, routes=(_ARC_DELETE,)),
        CaseSpec("note-ap-discount-refused", "应付票据贴现 / 背书登录前 400 统一文案", (),
                 (Step("custom", sql_name="note_ap_refused", id_from="none"),), True, tags=frozenset(("probe",)), routes=(_NOTES_PROC,)),
    ]
