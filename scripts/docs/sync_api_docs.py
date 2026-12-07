#!/usr/bin/env python3
"""从文档生成 OpenAPI 用的两份数据（提交进仓库，内容确定、键排序）：

  api/u8co_api/openapi_docs.json    每条路由：所属模块（OpenAPI 的 tag）、文档链接、接口卡片（用途句、请求示例）
  api/u8co_api/openapi_fields.json  每种单据各操作、每种档案的可写字段（名称、类型、长度、取值）

运行：python3 scripts/docs/sync_api_docs.py          重新生成
      python3 scripts/docs/sync_api_docs.py --check  只比对，过期时列出文件并返回 1（站点构建也会比对）

只用标准库：读 docs/nav.json、页面里的 op 块和其后第一个「```json 请求」示例、docs/ref/_data/meta.json 与 labels.json。
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from docsite.cards import unique_ids  # noqa: E402
from docsite.fields import SIDE_NAMES, SPAN_NAMES  # noqa: E402
from docsite.meta import Labels, Meta  # noqa: E402
from docsite.opblock import parse_op  # noqa: E402
from docsite.pages import Nav, Page, load_nav, read_page  # noqa: E402
from docsite.text import Fence, find_fences, inline_text  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = ROOT / "api" / "u8co_api"
DOCS_FILE = "openapi_docs.json"
FIELDS_FILE = "openapi_fields.json"
GUIDE_MODULE = "入门"
SHARED_MODULE = "单据通用"
SHARED_PAGE = "guide/vouchers.md"  # 单据通用规则：卡片在这页的路由归「单据通用」
MODULE_NOTES = {
    GUIDE_MODULE: "登录检查、健康检查等不分单据的接口；请求约定、认证、错误码见文档入门。",
    SHARED_MODULE: "按 type 区分单据的通用接口：读取、列表、查询、新增、修改、删除、审核、关闭、生单；"
    "各单据的字段见请求体的分支和单据页。",
}
PARA_SKIP_RE = re.compile(r"^(#|>|\||[-*+] |\d+\. |<|!\[)")
MARKER_RE = re.compile(r"^\s*<!--.*-->\s*$")
SENTENCE_RE = re.compile(r"(.+?[。！？])")
ENTRY_KEYS = ("label", "type", "max_length", "enum")


# ---------- 接口卡片 ----------


@dataclass
class CardData:
    route: str
    values: list[str]
    page: Page
    anchors: list[str]
    purpose: str
    example: dict | None = None


@dataclass
class _Scan:
    """逐行扫描一页，口径同 docsite/source.py：用途句是卡片前（同一 ## 小节内）最后一段正文。"""

    page: Page
    cards: list[CardData] = field(default_factory=list)
    para: list[str] = field(default_factory=list)
    last_para: str = ""
    used: set[str] = field(default_factory=set)

    def flush(self) -> None:
        if self.para and not PARA_SKIP_RE.match(self.para[0]):
            self.last_para = inline_text(" ".join(self.para))
        self.para = []

    def line(self, text: str) -> None:
        stripped = text.strip()
        if MARKER_RE.match(text) or not stripped:
            self.flush()
            return
        if text.startswith("## "):
            self.flush()
            self.last_para = ""
            return
        self.para.append(stripped)

    def op(self, fence: Fence, example: Fence | None) -> None:
        self.flush()
        spec = parse_op(fence.body)
        match = SENTENCE_RE.match(self.last_para)
        purpose = match.group(1) if match else self.last_para
        ids = unique_ids(spec.anchors(), self.used)
        self.cards.append(CardData(spec.route, spec.values, self.page, ids, purpose, _example(example)))


def _example(fence: Fence | None) -> dict | None:
    if fence is None:
        return None
    try:
        value = json.loads("\n".join(fence.body))
    except ValueError:
        return None
    return value if isinstance(value, dict) else None


def _is_request(fence: Fence) -> bool:
    parts = fence.info.split(None, 1)
    return bool(parts) and parts[0] == "json" and len(parts) > 1 and parts[1].startswith("请求")


def _request_after(fences: list[Fence], index: int, lines: list[str]) -> Fence | None:
    """op 块之后、下一个 op 块或 ## 标题之前的第一个「json 请求」围栏。"""
    for fence in fences[index + 1:]:
        if fence.info == "op" or any(line.startswith("## ") for line in lines[fences[index].end:fence.start]):
            break
        if _is_request(fence):
            return fence
    return None


def page_cards(page: Page) -> list[CardData]:
    lines = page.body.splitlines()
    fences = find_fences(lines)
    by_start = {fence.start: i for i, fence in enumerate(fences)}
    scan = _Scan(page)
    index = 0
    while index < len(lines):
        number = by_start.get(index)
        if number is None:
            scan.line(lines[index])
            index += 1
            continue
        fence = fences[number]
        if fence.info == "op":
            scan.op(fence, _request_after(fences, number, lines))
        else:
            scan.flush()
        index = fence.end + 1
    return scan.cards


@dataclass
class Example:
    page: str  # docs/ 下的路径
    line: int  # 开围栏在源文件里的行号
    method: str
    route: str
    label: str  # 围栏信息里 json 之后的部分，如「请求」「响应（库存）」
    text: str


def _examples_of(page: Page, docs: Path) -> list[Example]:
    lines = page.body.splitlines()
    fences = find_fences(lines)
    found: list[Example] = []
    for index, fence in enumerate(fences):
        if fence.info != "op":
            continue
        spec = parse_op(fence.body)
        for other in fences[index + 1:]:
            if other.info == "op" or any(line.startswith("## ") for line in lines[fence.end:other.start]):
                break
            parts = other.info.split(None, 1)
            if parts and parts[0] == "json" and len(parts) > 1:
                found.append(Example(page.path, page.offset + other.start + 1, spec.method, spec.route,
                                     parts[1], "\n".join(other.body)))
    return found


def iter_examples(docs: Path = ROOT / "docs") -> list[Example]:
    """全部接口卡片之后的 JSON 示例（请求、响应），供测试按 API 模型校验。"""
    nav = load_nav(docs / "nav.json")
    found: list[Example] = []
    for page in nav.pages:
        if page.generated or not (docs / page.path).exists():
            continue
        read_page(page, docs)
        found += _examples_of(page, docs)
    return found


# ---------- 模块 ----------


def _group_order(nav: Nav) -> list[str]:
    return [group["title"] for section in nav.sections for group in section.get("groups", [])]


def module_of(cards: list[CardData], order: list[str]) -> str:
    """卡片在「单据通用规则」页 → 单据通用；否则取区分值最多的接口目录分组（并列取导航靠前的）；都不在分组里 → 入门。"""
    if any(card.page.path == SHARED_PAGE for card in cards):
        return SHARED_MODULE
    weight: dict[str, int] = {}
    for card in cards:
        if card.page.group:
            weight[card.page.group] = weight.get(card.page.group, 0) + max(len(card.values), 1)
    if not weight:
        return GUIDE_MODULE
    return min(weight, key=lambda name: (-weight[name], order.index(name)))


def _in_module(card: CardData, module: str) -> bool:
    if module == SHARED_MODULE:
        return card.page.path == SHARED_PAGE
    if module == GUIDE_MODULE:
        return card.page.group is None
    return card.page.group == module


def _card_json(card: CardData) -> dict:
    out = {"page": card.page.html_path, "anchor": card.anchors[0], "purpose": card.purpose, "values": card.values}
    if len(card.anchors) > 1:
        out["anchors"] = card.anchors
    if card.example is not None:
        out["example"] = card.example
    return out


def _route_json(cards: list[CardData], order: list[str]) -> dict:
    module = module_of(cards, order)
    primary = next((card for card in cards if _in_module(card, module)), cards[0])
    return {"module": module, "page": primary.page.html_path, "anchor": primary.anchors[0],
            "cards": [_card_json(card) for card in cards]}


def _modules(nav: Nav) -> list[dict]:
    found = [{"name": GUIDE_MODULE, "description": MODULE_NOTES[GUIDE_MODULE]},
             {"name": SHARED_MODULE, "description": MODULE_NOTES[SHARED_MODULE]}]
    for section in nav.sections:
        for group in section.get("groups", []):
            titles = [item["title"] for item in group.get("pages", [])]
            found.append({"name": group["title"], "description": "、".join(titles) + "。"})
    return found


def docs_data(docs: Path) -> dict:
    nav = load_nav(docs / "nav.json")
    by_route: dict[str, list[CardData]] = {}
    for page in nav.pages:
        if page.generated or not (docs / page.path).exists():
            continue
        read_page(page, docs)
        for card in page_cards(page):
            by_route.setdefault(card.route, []).append(card)
    order = _group_order(nav)
    routes = {route: _route_json(cards, order) for route, cards in by_route.items()}
    return {"version": 1, "modules": _modules(nav), "routes": routes}


# ---------- 可写字段 ----------


def _entry(found: dict) -> dict:
    entry = {key: found[key] for key in ENTRY_KEYS if found.get(key) not in (None, "", [])}
    # 模板里枚举字段的 MaxLength 是存储宽度（如 1），可能短于枚举值本身（组装单的「套件」「散件」）；模式里取不小于最长枚举值。
    values = entry.get("enum")
    if isinstance(values, list) and isinstance(entry.get("max_length"), int):
        entry["max_length"] = max([entry["max_length"], *(len(str(v)) for v in values)])
    return entry


def _spans(data: dict, side: str) -> list[dict]:
    out = []
    for span in data.get("spans") or []:
        prefix = span.get("prefix", "")
        label = SIDE_NAMES.get(side, "") + SPAN_NAMES.get(prefix, "自定义项")
        out.append({"prefix": prefix, "from": span.get("from", 1), "to": span.get("to", 1), "label": label})
    return out


def _side(spec: dict, side: str, lookup) -> tuple[dict | None, list[dict]]:
    data = spec.get(side)
    if not isinstance(data, dict):
        return None, []
    fields = {name: _entry(lookup(side, name)) for name in data.get("exact") or []}
    return fields, _spans(data, side)


def _spec(spec: dict, lookup) -> dict:
    head, head_spans = _side(spec, "head", lookup)
    lines, line_spans = _side(spec, "lines", lookup)
    required = spec.get("required") or {}
    return {
        "head": head, "head_spans": head_spans, "lines": lines, "line_spans": line_spans,
        "line_control": list(spec.get("line_control") or []),
        "required_head": list(required.get("head") or []), "required_lines": list(required.get("lines") or []),
        "lines_min": spec.get("lines_min"), "lines_max": spec.get("lines_max"),
    }


def _kind(meta: Meta, labels: Labels, name: str) -> dict:
    kind = meta.kinds[name]
    out: dict = {"title": kind.title, "sources": list(kind.sources)}
    for op in ("create", "update"):
        spec = meta.writable(name, op)
        if spec is not None:
            out[op] = _spec(spec, lambda side, field, key=op: labels.voucher(name, key, side, field))
    generate = {}
    for source in kind.sources:
        spec = meta.writable(name, "generate", source)
        if spec is not None:
            key = "generate:" + source
            generate[source] = _spec(spec, lambda side, field, key=key: labels.voucher(name, key, side, field))
    if generate:
        out["generate"] = generate
    return out


def fields_data(docs: Path) -> dict:
    data = docs / "ref" / "_data"
    meta, labels = Meta.load(data / "meta.json"), Labels.load(data / "labels.json")
    vouchers = {name: _kind(meta, labels, name) for name in sorted(meta.kinds)}
    archives = {}
    for name in sorted(meta.archives):
        item = meta.archives[name]
        if item.writable is None:
            continue
        archives[name] = {"fields": {f: _entry(labels.archive(name, f)) for f in item.writable},
                          "read_only": item.read_only, "updatable": item.updatable, "deletable": item.deletable}
    return {"version": 1, "vouchers": vouchers, "archives": archives}


# ---------- 写出与比对 ----------


def dumps(data: dict) -> str:
    return json.dumps(data, ensure_ascii=False, sort_keys=True, indent=1) + "\n"


def render(docs: Path = ROOT / "docs") -> dict[str, str]:
    """文件名 → 内容。"""
    return {DOCS_FILE: dumps(docs_data(docs)), FIELDS_FILE: dumps(fields_data(docs))}


def stale(docs: Path = ROOT / "docs", out_dir: Path = OUT_DIR) -> list[str]:
    """内容与重新生成的不同（或缺失）的文件。"""
    found = []
    for name, text in render(docs).items():
        target = out_dir / name
        if not target.exists() or target.read_text(encoding="utf-8") != text:
            found.append(str(target.relative_to(ROOT)) if target.is_relative_to(ROOT) else str(target))
    return found


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="从文档生成 OpenAPI 用的模块、链接、示例和可写字段数据")
    parser.add_argument("--check", action="store_true", help="只比对，过期时返回 1")
    args = parser.parse_args(argv)
    if args.check:
        old = stale()
        for name in old:
            print(f"已过期：{name}（运行 python3 scripts/docs/sync_api_docs.py 重新生成）", file=sys.stderr)
        return 1 if old else 0
    for name, text in render().items():
        (OUT_DIR / name).write_text(text, encoding="utf-8", newline="\n")
        print(f"写出 {OUT_DIR / name}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
