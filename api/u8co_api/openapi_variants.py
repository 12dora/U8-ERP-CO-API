"""OpenAPI 文档里按单据类型、档案拆开的请求体（只改文档，不改运行时校验）。

vouchers/create、update、generate 按 type，archives/create、update 按 archive：请求体改成
oneOf + discriminator，每个分支是 allOf[原请求体, 本类型的 head / lines（或 fields）]，字段来自
openapi_fields.json（桥的可写名单 + 标准字段名称，scripts/docs/sync_api_docs.py 生成）。
没有可写字段数据的类型合成一个「其余类型」分支，结构同原请求体。

字段名在运行时不区分大小写（桥按小写比对），JSON Schema 的属性名却区分大小写，所以对象不写
additionalProperties: false 和 required：名单按小写列在 properties 里，「只收名单内字段」记在
x-u8co-closed，必填字段记在 x-u8co-required 并写进字段说明；名单外的字段由服务返回 400。
"""

from __future__ import annotations

from collections.abc import Callable

from u8co_api.co_fa_write import FA_CARD_EDITABLE
from u8co_api.co_gen_qm_merge import MERGE_LINE_KEYS, MERGE_MAX, MERGE_MIN
from u8co_api.co_models_positions import POSITION_ITEM, POSITIONS_MAX

REF = "#/components/schemas/"
# 路径 → (区分字段, 操作, 组件名前缀)
ROUTES = {
    "/v1/co/vouchers/create": ("type", "create", "Create"),
    "/v1/co/vouchers/update": ("type", "update", "Update"),
    "/v1/co/vouchers/generate": ("type", "generate", "Generate"),
    "/v1/co/archives/create": ("archive", "create", "ArchiveCreate"),
    "/v1/co/archives/update": ("archive", "update", "ArchiveUpdate"),
}
FALLBACK = "other"
CASE_NOTE = "head、lines 的字段名不区分大小写（这里按小写列出）；只收列出的字段，名单外的字段服务返回 400「不能设置字段」。"
ARCHIVE_NOTE = "fields 的标签名不区分大小写（这里按小写列出）；只收列出的标签，名单外的标签服务返回 400。"
CLOSED = "x-u8co-closed"  # 只收 properties / patternProperties 列出的键（不区分大小写）
REQUIRED = "x-u8co-required"  # 必填键（不区分大小写）
LINE_CONTROL = {
    "op": {"type": "string", "enum": ["add", "update", "delete"],
           "description": "行操作：add 新增、update 修改、delete 删除"},
    "line_id": {"type": "integer", "description": "行主键：要修改或删除的行"},
    "sort_seq": {"type": "integer", "description": "子件行号：按它定位要修改或删除的行"},
    "source_line_id": {"type": "integer", "description": "来源单据的行主键"},
    "quantity": {"type": "number", "exclusiveMinimum": 0, "description": "本行生单数量，大于 0"},
}
# 字段类型 → JSON 类型（第一个是推荐写法）。单元格经桥转成文本写入，数字和数字字符串互通。
JSON_TYPES = {"string": ["string", "number"], "decimal": ["number", "string"], "int": ["integer", "string"],
              "date": ["string"], "enum": ["string", "integer"]}
# 桥在可写名单之外另收、不写进单据的生单表头键（MetaFieldsKeep.GenApiKeys）。
GENERATE_HEAD_EXTRAS = {
    "sale_return": {"invoiced": {"type": "boolean", "description": "已开票退货（true 时 bneedbill=1）"}},
}

# 检验单合并检验（co_gen_qm_merge）：source_ids 2 到 20 个，lines 可省，给出时与 source_ids 一一对应，
# 每行只收这些键且都可省。
_MERGE = (MERGE_MIN, MERGE_MAX, MERGE_LINE_KEYS)
MERGE_GENERATE = {"qm_incoming_check": _MERGE, "qm_product_check": _MERGE}
# 档案修改只收部分字段的（单属主 co_fa_write.FA_CARD_EDITABLE：文字，不收 null，name 不能为空）。
ARCHIVE_UPDATE_FIELDS = {"fa_card": FA_CARD_EDITABLE}

# API 在桥的可写名单之外另收的修改行控制键（meta 的 line_control 只列 op、line_id）：
# 发货单 op=add 的行参照来源销售订单行（co_edit_dispatch_add.check_dispatch_adds）。
UPDATE_LINE_EXTRAS = {
    "dispatch": {"source_line_id": {"type": "integer", "exclusiveMinimum": 0,
                                    "description": "op=add 时必填：本单来源销售订单的行 iSOsID"}},
}

Link = Callable[[str, str], dict | None]  # (路径, 区分值) → externalDocs


def field_schema(entry: dict, nullable: bool = False) -> dict:
    out: dict = {}
    if entry.get("label"):
        out["description"] = entry["label"]
    kinds = JSON_TYPES.get(entry.get("type") or "")
    if kinds:
        kinds = kinds + (["null"] if nullable else [])
        out["type"] = kinds[0] if len(kinds) == 1 else kinds
    if entry.get("type") == "date":
        out["format"] = "date"
    if entry.get("type") == "array":  # 序列号 serials：字符串数组，每个 1 到 60 个字符
        out["type"] = "array"
        out["minItems"] = 1
        out["items"] = {"type": "string", "minLength": 1, "maxLength": 60}
    if entry.get("type") == "positions":  # 一行多个货位（co_models_positions）
        out |= {"type": "array", "minItems": 1, "maxItems": POSITIONS_MAX, "items": POSITION_ITEM}
    if entry.get("max_length"):
        out["maxLength"] = entry["max_length"]
    if entry.get("enum"):
        values = list(entry["enum"])
        # 数字编码（如 '1'–'5'）也可写成整数。
        values += [int(v) for v in values if isinstance(v, str) and v.isdigit()]
        out["enum"] = values + ([None] if nullable else [])
    return out


def _cls(low: int, high: int) -> str:
    return str(low) if low == high else f"[{low}-{high}]"


def range_pattern(low: int, high: int) -> str:
    """low 到 high 的十进制整数（不带前导零）的正则片段。"""
    parts = []
    if low <= 9:
        parts.append(_cls(low, min(high, 9)))
    full = [t for t in range(1, 10) if low <= 10 * t and 10 * t + 9 <= high]
    if full:
        parts.append(_cls(full[0], full[-1]) + "[0-9]")
    for tens in range(1, 10):
        first, last = max(low, 10 * tens), min(high, 10 * tens + 9)
        if tens not in full and first <= last:
            parts.append(f"{tens}{_cls(first % 10, last % 10)}")
    parts += [str(n) for n in range(max(low, 100), high + 1)]
    return "(" + "|".join(parts) + ")"


def _nullable(schema: dict, nullable: bool) -> dict:
    """运行时收 null（等于没给）的 head / lines：类型加 null。"""
    if nullable:
        schema["type"] = [schema["type"], "null"]
    return schema


def _object(fields: dict, spans: list, required: list, extra: dict, caption: str) -> dict:
    props = {name.lower(): field_schema(entry) for name, entry in fields.items()}
    props.update({name.lower(): value for name, value in extra.items()})
    need = [name.lower() for name in required]
    for name in need:
        item = props.setdefault(name, {})
        item["description"] = (item.get("description", "") + "（必填）").lstrip()
    out: dict = {"type": "object", "description": caption, "properties": props}
    if spans:
        out["patternProperties"] = {
            f"^{s['prefix']}{range_pattern(s['from'], s['to'])}$": {
                "description": f"{s['label']}（{s['prefix']}{s['from']}–{s['prefix']}{s['to']}）"
            }
            for s in spans
        }
    if need:
        out[REQUIRED] = need
    out[CLOSED] = True
    return out


def spec_parts(spec: dict, line_extras: dict | None = None, optional: bool = False) -> dict:
    """一份可写字段规格 → {head, lines} 的属性；line_extras 是另收的行键。
    optional：修改、生单的 head、lines 运行时可为 null（等于没给）；有必填表头时 head 不收 null。"""
    if spec.get("head") is None:
        head = {"type": "object", "maxProperties": 0, "description": "不收表头"}
    else:
        head = _object(spec["head"], spec.get("head_spans") or [], spec.get("required_head") or [], {}, "表头")
    head = _nullable(head, optional and not spec.get("required_head"))
    if spec.get("lines") is None:
        none = {"type": "array", "maxItems": 0, "description": "不收表体"}
        return {"head": head, "lines": _nullable(none, optional)}
    control = {name: dict(LINE_CONTROL.get(name, {})) for name in spec.get("line_control") or []}
    control.update(line_extras or {})
    row = _object(spec["lines"], spec.get("line_spans") or [], spec.get("required_lines") or [], control, "表体行")
    lines: dict = {"type": "array", "items": row}
    if spec.get("lines_min"):
        lines["minItems"] = spec["lines_min"]
    if spec.get("lines_max"):
        lines["maxItems"] = spec["lines_max"]
    return {"head": head, "lines": _nullable(lines, optional)}


def _source_branch(source: str, spec: dict | None, default: bool, extras: dict) -> dict:
    """生单的一个来源：缺省来源的 source_type 可省略（不收 null），其余必须写明。"""
    props: dict = {"source_type": {"const": source}}
    props.update(spec_parts(spec, optional=True) if spec else {})
    head = props.get("head") or {}
    if extras and isinstance(head.get("properties"), dict):
        head["properties"].update(extras)
    branch: dict = {"title": f"来源 {source}", "properties": props}
    if not default:
        branch["required"] = ["source_type"]
    return branch


def _generate_parts(name: str, kind: dict) -> dict | None:
    specs = kind.get("generate") or {}
    if not specs:
        return None
    sources = [s for s in kind.get("sources") or [] if s] or sorted(specs)
    extras = GENERATE_HEAD_EXTRAS.get(name) or {}
    branches = [_source_branch(s, specs.get(s), i == 0, extras) for i, s in enumerate(sources)]
    if name in MERGE_GENERATE:
        branches = _merge_branches(branches[0], MERGE_GENERATE[name]) + branches[1:]
    if len(branches) == 1:
        return {"properties": branches[0]["properties"]}
    return {"properties": {}, "oneOf": branches}


def _merge_branches(single: dict, limits: tuple) -> list[dict]:
    """按一行来源生单（id）与合并生单（source_ids）两个分支。"""
    low, high, keys = limits
    merged = {k: v for k, v in single["properties"].items() if k != "lines"}
    row = {"type": "object", "description": "表体行，与 source_ids 一一对应，各键都可省",
           "properties": {key: {} for key in keys}, CLOSED: True}
    merged["lines"] = {"type": ["array", "null"], "minItems": low, "maxItems": high, "items": row}
    one = {**single, "title": single["title"] + "（单行）", "not": {"required": ["source_ids"]}}
    many = {"title": single["title"] + "（合并检验，source_ids）", "properties": merged,
            "required": ["source_ids"] + single.get("required", [])}
    return [one, many]


def _voucher_parts(name: str, kind: dict | None, op: str) -> tuple[dict, str] | None:
    if not kind:
        return None
    title = kind.get("title") or ""
    if op == "generate":
        parts = _generate_parts(name, kind)
        return (parts, title) if parts else None
    spec = kind.get(op)
    extras = UPDATE_LINE_EXTRAS.get(name) if op == "update" else None
    return ({"properties": spec_parts(spec, extras, optional=op == "update")}, title) if spec else None


def _archive_parts(name: str, item: dict | None, op: str) -> tuple[dict, str] | None:
    if not item or not item.get("fields"):
        return None
    # 标签名不区分大小写（桥按小写比对），统一按小写列出。
    props = {name.lower(): field_schema(entry, nullable=True) for name, entry in item["fields"].items()}
    limits = ARCHIVE_UPDATE_FIELDS.get(name) if op == "update" else None
    if limits:
        props = {key: {**props.get(key, {}), "type": "string", "maxLength": size} for key, size in limits.items()}
    fields = {"type": "object", "description": "可写字段", "properties": props, CLOSED: True}
    if op == "update":
        fields["minProperties"] = 1
    return {"properties": {"fields": fields}}, "档案"


def _variant(name: str, disc: str, value: str, base_ref: str, found: tuple[dict, str]) -> dict:
    parts, title = found
    note = ARCHIVE_NOTE if disc == "archive" else CASE_NOTE
    out: dict = {
        "title": name,
        "description": f"{title}（{value}）。{note}",
        "allOf": [{"$ref": base_ref}],
        "type": "object",
        "properties": {disc: {"const": value}, **parts["properties"]},
        "required": [disc],
    }
    if "oneOf" in parts:
        out["oneOf"] = parts["oneOf"]
    return out


def enum_values(schema: dict) -> list[str]:
    if "enum" in schema:
        return [str(v) for v in schema["enum"]]
    for option in schema.get("anyOf") or schema.get("oneOf") or []:
        if isinstance(option, dict) and option.get("enum"):
            return [str(v) for v in option["enum"]]
    return []


def _parts_for(disc: str, value: str, op: str, data: dict) -> tuple[dict, str] | None:
    if disc == "archive":
        return _archive_parts(value, (data.get("archives") or {}).get(value), op)
    return _voucher_parts(value, (data.get("vouchers") or {}).get(value), op)


def _route_variants(path: str, operation: dict, schemas: dict, data: dict, link: Link) -> None:
    disc, op, prefix = ROUTES[path]
    content = ((operation.get("requestBody") or {}).get("content") or {}).get("application/json") or {}
    base_ref = (content.get("schema") or {}).get("$ref", "")
    base = schemas.get(base_ref.removeprefix(REF)) or {}
    values = enum_values((base.get("properties") or {}).get(disc) or {})
    if not base_ref or not values:
        return
    mapping, rest = {}, []
    for value in values:
        found = _parts_for(disc, value, op, data)
        if found is None:
            rest.append(value)
            continue
        name = f"{prefix}_{value}"
        schemas[name] = _variant(name, disc, value, base_ref, found)
        docs = link(path, value)
        if docs:
            schemas[name]["externalDocs"] = docs
        mapping[value] = REF + name
    if rest:
        name = f"{prefix}_{FALLBACK}"
        schemas[name] = {"title": name, "description": "其余类型：可写字段见各单据页或 meta/fields。",
                         "allOf": [{"$ref": base_ref}], "type": "object",
                         "properties": {disc: {"enum": rest}}, "required": [disc]}
        mapping.update({value: REF + name for value in rest})
    refs = list(dict.fromkeys(mapping.values()))
    content["schema"] = {"oneOf": [{"$ref": ref} for ref in refs],
                         "discriminator": {"propertyName": disc, "mapping": mapping}}


def apply(document: dict, data: dict, link: Link) -> None:
    """data 是 openapi_fields.json 的内容；没有时不改。"""
    if not data:
        return
    schemas = document.setdefault("components", {}).setdefault("schemas", {})
    for path in ROUTES:
        operation = ((document.get("paths") or {}).get(path) or {}).get("post")
        if isinstance(operation, dict):
            _route_variants(path, operation, schemas, data, link)
