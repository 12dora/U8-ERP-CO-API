"""期初余额报表与附件列表的只读用例。不改库。

步骤 kind 为 "custom"，sql_name 是操作名（OPEN_RPT_OPS 并入 ops_run）。
- 期初余额：库存（按仓库、存货、批号）、应收 / 应付（按往来单位、科目）、总账（按科目带试算平衡，另按客户辅助项）。
  核对公共字段（start_date、posted、opening_year）、行数不超过 limit、余额方向与借贷差一致、翻页不重叠；
  总账取启用年度时末级科目期初试算必须平衡。
- 凭证附件：从凭证列表挑一张，列附件（GL_AccAttachs 为空时空列表也算通过），附单据数回显为整数。
- 单据附件：挑一张销售订单列附件；不存在的 id 必须 404 not_found。
- 按显示模板读取：挑一张产品检验单读 vouchers/view，只核对形状和类型（标签、值来自账套，不写死）；不存在的 id 必须 404。
- 显示模板结构：读产品检验单的 meta/view，只核对形状（缺省模板在第一张、模板号不重复、字段结构同 vouchers/view，enum 为布尔）。
挑不到数据记 N/A。
"""

from __future__ import annotations

import re
from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.readonly import _ask
from co.e2e.casespec.steps import auth_fields, invoke

LIMIT = 5
_OPEN = "/v1/reports/opening_balance"
_GL_ATT = "/v1/gl/vouchers/attachments/list"
_ATT = "/v1/vouchers/attachments/list"
_VIEW = "/v1/vouchers/view"
_VIEW_KIND = "qm_product_check"
_META_VIEW = "/v1/meta/view"
_CENT = Decimal("0.01")
_YMD = re.compile(r"^\d{4}-\d{2}-\d{2}$")


def _dec(value: object) -> Decimal:
    return Decimal(str(value if value is not None else 0))


def _items(payload: dict) -> list[dict]:
    rows = payload.get("items")
    if not isinstance(rows, list) or not all(isinstance(row, dict) for row in rows):
        raise ValueError("items 不是对象列表")
    return rows


def _common_problem(payload: dict, module: str) -> str:
    start = payload.get("start_date")
    if payload.get("module") != module or type(payload.get("posted")) is not bool:
        return "module 回显或 posted 不对"
    if start is not None and not _YMD.match(str(start)):
        return f"start_date 格式不对：{start}"
    if type(payload.get("opening_year")) is not int:
        return "opening_year 不是整数"
    return "" if len(_items(payload)) <= LIMIT else "行数超过 limit"


def _balance_problem(row: dict, debit: str, credit: str) -> str:
    net = _dec(row.get(debit)) - _dec(row.get(credit))
    shown = _dec(row.get("balance_debit")) - _dec(row.get("balance_credit"))
    want = "借" if net > 0 else ("贷" if net < 0 else "平")
    if abs(net - shown) > _CENT or row.get("balance_dir") != want:
        return f"{row.get('partner_code')} 余额方向或金额与借贷差不一致"
    return ""


def _second_page(env: Env, body: dict, payload: dict) -> str:
    rows = _items(payload)
    if not payload.get("next") or not rows:
        return ""
    more = _items(_ask(env, _OPEN, dict(body, after=payload["next"])))
    if more and more[0] == rows[-1]:
        return "第二页与第一页重叠"
    return ""


def opening_stock(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    body = {"module": "stock", "limit": LIMIT}
    payload = _ask(env, _OPEN, body)
    problem = _common_problem(payload, "stock") or _second_page(env, body, payload)
    rows = _items(payload)
    if not problem and any(row.get("lines", 0) < 1 or not row.get("wh_code") for row in rows):
        problem = "有行缺仓库或 lines 小于 1"
    if problem:
        return "FAIL", problem
    if not rows:
        return "N/A", "本账套没有库存期初"
    return "PASS", f"{len(rows)} 行，posted={payload.get('posted')}"


def opening_arap(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    counts = []
    for side in ("ar", "ap"):
        body = {"module": "arap", "side": side, "limit": LIMIT}
        payload = _ask(env, _OPEN, body)
        problem = _common_problem(payload, "arap") or _second_page(env, body, payload)
        if not problem and payload.get("side") != side:
            problem = "side 回显不对"
        for row in _items(payload):
            problem = problem or _balance_problem(row, "debit", "credit")
        if problem:
            return "FAIL", f"{side}：{problem}"
        counts.append(len(_items(payload)))
    if not any(counts):
        return "N/A", "本账套没有应收应付期初"
    return "PASS", "应收、应付 " + "/".join(str(n) for n in counts) + " 行"


def _trial_problem(payload: dict) -> str:
    trial = payload.get("trial")
    if not isinstance(trial, dict):
        return "第一页没有 trial"
    if trial.get("balanced") is not True or abs(_dec(trial.get("debit")) - _dec(trial.get("credit"))) > _CENT:
        return f"期初试算不平：借 {trial.get('debit')} 贷 {trial.get('credit')}"
    return ""


def opening_gl(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    first = _ask(env, _OPEN, {"module": "gl", "limit": LIMIT})
    problem = _common_problem(first, "gl")
    start = first.get("start_date")
    if problem or start is None:
        return ("FAIL", problem) if problem else ("N/A", "总账没有启用日期")
    year = int(str(start)[:4])
    payload = _ask(env, _OPEN, {"module": "gl", "fiscal_year": year, "leaf_only": True, "limit": LIMIT})
    problem = _common_problem(payload, "gl") or _trial_problem(payload)
    if not problem and payload.get("period") != int(str(start)[5:7]):
        problem = f"启用年度的期初期间应为启用月份，实际 {payload.get('period')}"
    aux = _ask(env, _OPEN, {"module": "gl", "fiscal_year": year, "dim": "customer", "limit": LIMIT})
    problem = problem or _common_problem(aux, "gl")
    if not problem and (aux.get("dim") != "customer" or aux.get("trial") is not None):
        problem = "辅助项期初的 dim 回显或 trial 不对"
    if problem:
        return "FAIL", problem
    return "PASS", f"{year} 年第 {payload.get('period')} 期，试算借 {payload['trial'].get('debit')}"


def gl_attachments(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    period = int(env.today[5:7])
    listed = _items(_ask(env, "/v1/gl/vouchers/list", {"period_from": 1, "period_to": period, "limit": 1}))
    if not listed:
        return "N/A", "测试账套本年没有凭证"
    key = {name: listed[0].get(name) for name in ("period", "sign", "no")}
    payload = _ask(env, _GL_ATT, key)
    voucher = payload.get("voucher")
    if not isinstance(voucher, dict) or type(voucher.get("attachments")) is not int:
        return "FAIL", "voucher.attachments 不是整数"
    if any(voucher.get(name) != value for name, value in key.items()):
        return "FAIL", "凭证键回显不对"
    rows = _items(payload)
    if any(type(row.get("id")) is not int for row in rows) or type(payload.get("truncated")) is not bool:
        return "FAIL", "附件行缺 id 或 truncated 不是布尔"
    return "PASS", f"{key['period']}-{key['sign']}-{key['no']} 附件 {len(rows)} 个，附单据数 {voucher['attachments']}"


def voucher_attachments(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    listed = _items(_ask(env, "/v1/vouchers/list", {"type": "sale_order", "keys_only": True, "limit": 1}))
    if not listed:
        return "N/A", "本账套没有销售订单"
    doc = int(listed[0]["id"])
    payload = _ask(env, _ATT, {"type": "sale_order", "id": doc})
    rows = _items(payload)
    if payload.get("id") != doc or any(row.get("stored") not in ("database", "file_server") for row in rows):
        return "FAIL", "id 回显或 stored 不对"
    fields = auth_fields(env)
    fields.update({"type": "sale_order", "id": 2147483647})
    status, missing = invoke(env.client, _ATT, fields)
    if status != 404 or missing.get("code") != "not_found":
        return "FAIL", f"不存在的单据应 404 not_found，实际 {status} {missing.get('code')}"
    return "PASS", f"销售订单 {doc} 附件 {len(rows)} 个"


def _is_int(value: object) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def _fields_problem(rows: object, where: str) -> str:
    """head / columns 的每项：name 是小写非空字符串且不重复，label 是字符串或 null。"""
    if not isinstance(rows, list) or not all(isinstance(row, dict) for row in rows):
        return f"{where} 不是对象列表"
    names = [row.get("name") for row in rows]
    if not all(isinstance(name, str) and name and name == name.lower() for name in names):
        return f"{where} 的 name 不是小写字符串"
    if len(set(names)) != len(names):
        return f"{where} 有重复的 name"
    if not all(row.get("label") is None or isinstance(row.get("label"), str) for row in rows):
        return f"{where} 的 label 不是字符串或 null"
    return ""


_SCALARS = (str, int, float, bool, type(None))


def _head_item_ok(row: dict) -> bool:
    """表头一项：value 是标量；display 只在枚举项上出现，为字符串或 null。"""
    display = row.get("display")
    return isinstance(row.get("value"), _SCALARS) and (display is None or isinstance(display, str))


def view_problem(payload: dict, doc: int) -> str:
    """vouchers/view 响应的形状：回显、模板号、head / columns / lines 的结构与类型。不核对任何具体文字。"""
    if (payload.get("type"), payload.get("id")) != (_VIEW_KIND, doc):
        return "type / id 回显不对"
    if not _is_int(payload.get("vt_id")) or payload["vt_id"] <= 0:
        return f"vt_id={payload.get('vt_id')!r} 不是正整数"
    if not all(payload.get(k) is None or isinstance(payload.get(k), str) for k in ("vt_name", "code")):
        return "vt_name / code 不是字符串或 null"
    problem = _fields_problem(payload.get("head"), "head") or _fields_problem(payload.get("columns"), "columns")
    if problem:
        return problem
    if not all(_head_item_ok(row) for row in payload["head"]):
        return "head 的 value 不是标量，或 display 不是字符串或 null"
    if not _is_int(payload.get("skipped")) or payload["skipped"] < 0 or type(payload.get("truncated")) is not bool:
        return "skipped 不是非负整数或 truncated 不是布尔"
    keys = {row["name"] for row in payload["columns"]}
    lines = payload.get("lines")
    if not isinstance(lines, list) or not all(isinstance(line, dict) and set(line) == keys for line in lines):
        return "lines 不是对象列表，或行的键与 columns 不一致"
    if not all(isinstance(value, _SCALARS) for line in lines for value in line.values()):
        return "lines 的值不是标量"
    return ""


def voucher_view(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    listed = _items(_ask(env, "/v1/vouchers/list", {"type": _VIEW_KIND, "keys_only": True, "limit": 1}))
    if not listed:
        return "N/A", "本账套没有产品检验单"
    doc = int(listed[0]["id"])
    payload = _ask(env, _VIEW, {"type": _VIEW_KIND, "id": doc})
    problem = view_problem(payload, doc)
    if not problem and not payload["head"]:
        problem = "head 为空（模板项与显示视图对不上）"
    if problem:
        return "FAIL", problem
    fields = auth_fields(env)
    fields.update({"type": _VIEW_KIND, "id": 2147483647})
    status, missing = invoke(env.client, _VIEW, fields)
    if status != 404 or missing.get("code") != "not_found":
        return "FAIL", f"不存在的单据应 404 not_found，实际 {status} {missing.get('code')}"
    return "PASS", f"产品检验单 {doc}：表头 {len(payload['head'])} 项，表体 {len(payload['columns'])} 列 {len(payload['lines'])} 行"


def _template_problem(tpl: object) -> str:
    """meta/view 的一张模板：vt_id 正整数，vt_name 字符串或 null，head / columns 同 vouchers/view 且 enum 为布尔，skipped 非负。"""
    if not isinstance(tpl, dict) or not _is_int(tpl.get("vt_id")) or tpl["vt_id"] <= 0:
        return "模板不是对象或 vt_id 不是正整数"
    if tpl.get("vt_name") is not None and not isinstance(tpl.get("vt_name"), str):
        return "vt_name 不是字符串或 null"
    problem = _fields_problem(tpl.get("head"), "head") or _fields_problem(tpl.get("columns"), "columns")
    if problem:
        return f"模板 {tpl['vt_id']}：{problem}"
    if not all(type(row.get("enum")) is bool for row in tpl["head"] + tpl["columns"]):
        return f"模板 {tpl['vt_id']}：enum 不是布尔"
    if not _is_int(tpl.get("skipped")) or tpl["skipped"] < 0:
        return f"模板 {tpl['vt_id']}：skipped 不是非负整数"
    return ""


def meta_view_problem(payload: dict) -> str:
    """meta/view 响应的形状：回显、卡片号、缺省模板在第一张、模板号不重复、每张模板的结构。不核对任何具体文字。"""
    if payload.get("type") != _VIEW_KIND or not isinstance(payload.get("card"), str) or not payload["card"]:
        return "type 回显或 card 不对"
    templates = payload.get("templates")
    if not isinstance(templates, list) or not templates:
        return "templates 不是非空列表"
    problem = next((text for text in (_template_problem(tpl) for tpl in templates) if text), "")
    if problem:
        return problem
    ids = [tpl["vt_id"] for tpl in templates]
    if len(set(ids)) != len(ids):
        return "templates 有重复的 vt_id"
    default = payload.get("default_vt")
    if default is not None and (not _is_int(default) or ids[0] != default):
        return f"default_vt={default!r} 不是第一张模板"
    masked = payload.get("masked_fields")
    if masked is not None and not (isinstance(masked, list) and all(isinstance(name, str) for name in masked)):
        return "masked_fields 不是字符串列表"
    return ""


def meta_view(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    payload = _ask(env, _META_VIEW, {"type": _VIEW_KIND})
    problem = meta_view_problem(payload)
    if not problem and not any(tpl["head"] for tpl in payload["templates"]):
        problem = "所有模板的 head 都为空（模板项与显示视图对不上）"
    if problem:
        return "FAIL", problem[:240]
    first = payload["templates"][0]
    return "PASS", f"卡片 {payload['card']}：{len(payload['templates'])} 张显示模板，第一张表头 {len(first['head'])} 项、表体 {len(first['columns'])} 列"


OPEN_RPT_OPS = {
    "opening_stock": opening_stock,
    "opening_arap": opening_arap,
    "opening_gl": opening_gl,
    "gl_attachments": gl_attachments,
    "voucher_attachments": voucher_attachments,
    "voucher_view": voucher_view,
    "meta_view": meta_view,
}

# （用例名, 操作, 标题, 路由, 标签）。报表类带 wave:2 与对应的 rpt:<域>；附件列表只读。
_CASES = (
    ("report-opening-stock", "opening_stock", "报表：库存期初（公共字段、翻页）", (_OPEN,),
     frozenset({"wave:2", "rpt:stock"})),
    ("report-opening-arap", "opening_arap", "报表：应收应付期初（余额方向与借贷差一致）", (_OPEN,),
     frozenset({"wave:2", "rpt:arap"})),
    ("report-opening-gl", "opening_gl", "报表：总账期初余额（启用年度试算平衡、辅助项）", (_OPEN,),
     frozenset({"wave:2", "rpt:gl"})),
    ("gl-attachments", "gl_attachments", "总账凭证附件列表", ("/v1/gl/vouchers/list", _GL_ATT),
     frozenset({"wave:2", "rpt:gl"})),
    ("list-attachments-sale-order", "voucher_attachments", "单据附件列表（销售订单；不存在的 id 404）",
     ("/v1/vouchers/list", _ATT), frozenset({"list:sale_order"})),
    ("voucher-view-qm", "voucher_view", "按显示模板读取产品检验单（只核对形状；不存在的 id 404）",
     ("/v1/vouchers/list", _VIEW), frozenset({"list:qm_product_check"})),
    ("meta-view-qm", "meta_view", "产品检验单的显示模板结构（只核对形状）", (_META_VIEW,), frozenset({"meta"})),
)


def open_rpt_cases() -> list[CaseSpec]:
    rows = []
    for name, op, title, routes, tags in _CASES:
        step = Step("custom", sql_name=op, id_from="none")
        rows.append(CaseSpec(name, title, (), (step,), True, tags=tags, routes=routes))
    return rows
