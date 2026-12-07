"""生成器标记的数据：可写字段表（单据、档案）和请求参数表，及其 Markdown / HTML 渲染。"""

from __future__ import annotations

import html
from dataclasses import dataclass, field

from docsite.meta import Labels, Meta
from docsite.openapi import Param
from docsite.text import escape_outside_code, md_cell

SPAN_NAMES = {"cdefine": "自定义项", "chdefine": "扩展自定义项", "cbdefine": "扩展自定义项", "cfree": "自由项"}
SIDE_NAMES = {"head": "表头", "lines": "表体"}
ENUM_LIMIT = 8


@dataclass
class FieldRow:
    name: str
    label: str
    required: bool
    note: str = ""


@dataclass
class FieldTable:
    caption: str
    side: str  # head / lines / archive
    rows: list[FieldRow] = field(default_factory=list)
    notes: list[str] = field(default_factory=list)
    kind: str = ""  # 单据类型（fields 标记的类型实参）；档案、总账表为空
    source: str = ""  # 生单来源类型（fields generate 标记）


def _note(entry: dict) -> str:
    values = entry.get("enum") or []
    if values and len(values) <= ENUM_LIMIT:
        return "取值：" + "、".join(str(value) for value in values)
    return ""


def _span_row(span: dict, side: str, required: set[str]) -> FieldRow:
    prefix, low, high = span.get("prefix", ""), span.get("from", 1), span.get("to", 1)
    name = f"{prefix}{low} – {prefix}{high}" if low != high else f"{prefix}{low}"
    label = SIDE_NAMES.get(side, "") + SPAN_NAMES.get(prefix, "自定义项")
    hit = any(item.lower().startswith(prefix) and item[len(prefix):].isdigit()
              and low <= int(item[len(prefix):]) <= high for item in required)
    return FieldRow(name, label, hit)


def _side_table(spec: dict, side: str, lookup) -> FieldTable | None:
    data = spec.get(side)
    if not isinstance(data, dict):
        return None
    required = {str(name).lower() for name in ((spec.get("required") or {}).get(side) or [])}
    table = FieldTable(SIDE_NAMES[side], side)
    for name in data.get("exact") or []:
        entry = lookup(side, name)
        table.rows.append(FieldRow(name, entry.get("label") or "", name.lower() in required, _note(entry)))
    for span in data.get("spans") or []:
        table.rows.append(_span_row(span, side, required))
    return table


def _side_notes(spec: dict) -> list[str]:
    notes = []
    if spec.get("head") is None:
        notes.append("不收表头（head）。")
    if spec.get("lines") is None:
        notes.append("不收表体（lines）。")
    else:
        low, high = spec.get("lines_min"), spec.get("lines_max")
        if isinstance(high, int) and high > 0:
            notes.append(f"表体 {low or 0} – {high} 行。")
    control = spec.get("line_control") or []
    if control:
        notes.append("表体另收行控制字段：" + "、".join(f"`{name}`" for name in control) + "。")
    return notes


def voucher_tables(meta: Meta, labels: Labels, kind: str, op: str, source: str | None) -> list[FieldTable]:
    """单据可写字段：表头表、表体表；meta 里没有时抛 LookupError。"""
    spec = meta.writable(kind, op, source)
    if spec is None:
        where = f"{kind} 的 {op}" + (f"（来源 {source}）" if source else "")
        raise LookupError(f"meta.json 没有 {where} 的可写字段")
    op_key = f"generate:{source}" if op == "generate" else op
    tables = [t for t in (_side_table(spec, side, lambda s, n: labels.voucher(kind, op_key, s, n))
                          for side in ("head", "lines")) if t is not None]
    notes = _side_notes(spec)
    if tables:
        tables[-1].notes = notes
    else:
        tables = [FieldTable("", "head", [], notes)]
    for table in tables:
        table.kind, table.source = kind, source or ""
    return tables


def archive_table(meta: Meta, labels: Labels, kind: str) -> FieldTable:
    item = meta.archives.get(kind)
    if item is None or item.writable is None:
        raise LookupError(f"meta.json 没有档案 {kind} 的可写字段")
    table = FieldTable("可写字段", "archive")
    for name in item.writable:
        entry = labels.archive(kind, name)
        table.rows.append(FieldRow(name, entry.get("label") or "", False, _note(entry)))
    if not item.writable:
        table.notes.append("只读档案，没有可写字段。")
    return table


def gl_tables(meta: Meta) -> list[FieldTable]:
    """总账凭证可写字段（meta.json 的 gl）：表头、分录、现金流量；说明列写参照的档案。"""
    gl = meta.gl
    if not gl.get("head") and not gl.get("line"):
        raise LookupError("meta.json 没有 gl 的可写字段")
    refs = meta.gl_refs

    def lookup(side: str, name: str) -> dict:
        ref = refs.get(name)
        return {"note": f"参照档案 {ref}"} if ref else {}

    spec = {"head": {"exact": gl.get("head") or []}, "lines": {"exact": gl.get("line") or []},
            "required": {"head": gl.get("required_head") or [], "lines": gl.get("required_line") or []}}
    tables = [t for t in (_side_table(spec, side, lookup) for side in ("head", "lines")) if t is not None]
    for table in tables:
        for row in table.rows:
            row.note = lookup("", row.name).get("note", "")
    tables[-1].caption = "分录"
    low, high = gl.get("lines_min"), gl.get("lines_max")
    if isinstance(high, int):
        tables[-1].notes.append(f"分录 {low or 0} – {high} 行。")
    if gl.get("cash_flow"):
        flow = FieldTable("现金流量", "cash_flow", [FieldRow(n, "", False, lookup("", n).get("note", ""))
                                                for n in gl["cash_flow"]])
        if isinstance(gl.get("cash_flow_max"), int):
            flow.notes.append(f"现金流量最多 {gl['cash_flow_max']} 项。")
        tables.append(flow)
    return tables


# ---------- Markdown ----------

def _yes(value: bool) -> str:
    return "是" if value else ""


def fields_md(tables: list[FieldTable], archive: bool = False) -> str:
    out = []
    for table in tables:
        if table.rows:
            if table.caption:
                out.append(f"**{table.caption}**\n")
            if archive:
                out.append("| 字段 | 名称 | 说明 |\n|---|---|---|")
                out += [f"| `{md_cell(r.name)}` | {md_cell(r.label)} | {md_cell(r.note)} |" for r in table.rows]
            else:
                out.append("| 字段 | 名称 | 必填 | 说明 |\n|---|---|---|---|")
                out += [f"| `{md_cell(r.name)}` | {md_cell(r.label)} | {_yes(r.required)} | {md_cell(r.note)} |"
                        for r in table.rows]
            out.append("")
        out += [f"- {note}" for note in table.notes]
        if table.notes:
            out.append("")
    return "\n".join(out).rstrip() + "\n"


def params_md(params: list[Param], common_href: str) -> str:
    if not params:
        return f"没有专用参数，只收[公共参数]({common_href})。\n"
    rows = ["| 参数 | 类型 | 必填 | 说明 |", "|---|---|---|---|"]
    rows += [f"| `{md_cell(p.name)}` | {md_cell(p.type)} | {_yes(p.required)} | {md_cell(p.summary)} |" for p in params]
    return "\n".join(rows) + "\n"


# ---------- HTML ----------

def _e(text: str) -> str:
    return html.escape(text, quote=True)


FOLD_OVER = 15  # 超过这么多行时折叠
FOLD_SHOW = 10  # 折叠时先显示的行数


def _table(head: list[str], rows: list[list[str]], css: str) -> str:
    """表格；超过 FOLD_OVER 行时只显示前 FOLD_SHOW 行，其余放进同一容器里的 <details>（只影响 HTML）。"""
    th = "<thead><tr>" + "".join(f"<th>{cell}</th>" for cell in head) + "</tr></thead>"

    def body(part: list[list[str]]) -> str:
        return "<tbody>" + "".join("<tr>" + "".join(f"<td>{c}</td>" for c in row) + "</tr>" for row in part) + "</tbody>"

    if len(rows) <= FOLD_OVER:
        return f'<div class="table-wrap"><table class="{css}">{th}{body(rows)}</table></div>'
    rest = rows[FOLD_SHOW:]
    noun = "参数" if css == "params" else "字段"
    return (
        f'<div class="table-wrap"><table class="{css}">{th}{body(rows[:FOLD_SHOW])}</table>'
        f'<details class="more-rows"><summary>其余 {len(rest)} 个{noun}</summary>'
        f'<table class="{css}">{th}{body(rest)}</table></details></div>'
    )


def _notes_html(notes: list[str], inline) -> str:
    if not notes:
        return ""
    return '<ul class="field-notes">' + "".join(f"<li>{inline(escape_outside_code(note))}</li>" for note in notes) + "</ul>"


def fields_html(tables: list[FieldTable], inline, archive: bool = False) -> str:
    """inline: 把一行 Markdown 渲染成行内 HTML 的函数（说明里的反引号）。"""
    out = []
    for table in tables:
        if table.rows:
            if table.caption:
                out.append(f'<p class="table-caption">{_e(table.caption)}</p>')
            if archive:
                rows = [[f"<code>{_e(r.name)}</code>", _e(r.label), _e(r.note)] for r in table.rows]
                out.append(_table(["字段", "名称", "说明"], rows, "fields"))
            else:
                rows = [[f"<code>{_e(r.name)}</code>", _e(r.label), _yes(r.required), _e(r.note)] for r in table.rows]
                out.append(_table(["字段", "名称", "必填", "说明"], rows, "fields"))
        out.append(_notes_html(table.notes, inline))
    return "".join(out)


def params_html(params: list[Param], inline, block, common_href: str) -> str:
    """block: 把说明全文渲染成块级 HTML 的函数。"""
    if not params:
        return f'<p>没有专用参数，只收<a href="{_e(common_href)}">公共参数</a>。</p>'
    rows = []
    for p in params:
        desc = inline(escape_outside_code(p.summary))
        if "\n" in p.full.strip():  # 说明不止一行时，全文放进折叠
            desc += f'<details class="param-more"><summary>详细</summary>{block(escape_outside_code(p.full))}</details>'
        rows.append([f"<code>{_e(p.name)}</code>", f"<code>{_e(p.type)}</code>", _yes(p.required), desc])
    return _table(["参数", "类型", "必填", "说明"], rows, "params")
