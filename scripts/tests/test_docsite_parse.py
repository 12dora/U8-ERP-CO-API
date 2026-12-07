"""文档站点生成器（scripts/docs/docsite）的纯函数：头部、op 块、围栏、标记数据、链接、支持总览。

只用标准库：python3 -m unittest discover -s scripts/tests。需要 markdown 的整站构建在 test_docsite_build.py。
"""

from __future__ import annotations

import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts" / "docs"))
FIXTURE = Path(__file__).resolve().parent / "fixtures" / "docsite"

from docsite.cards import badge_list, build_card, unique_ids  # noqa: E402
from docsite.outputs import card_entry  # noqa: E402
from docsite.fields import FieldRow, FieldTable, archive_table, fields_html, fields_md, voucher_tables  # noqa: E402
from docsite.jsonfmt import pretty  # noqa: E402
from docsite.links import SiteLinks, rewrite_html, rewrite_md  # noqa: E402
from docsite.matrix import build_matrix  # noqa: E402
from docsite.meta import Labels, Meta  # noqa: E402
from docsite.opblock import iter_op_blocks, parse_op  # noqa: E402
from docsite.openapi import Api  # noqa: E402
from docsite.pages import Page, load_nav, parse_front_matter, read_page  # noqa: E402
from docsite.render import PlainRenderer  # noqa: E402
from docsite.source import Context, prepare  # noqa: E402
from docsite.text import Problems, describe, escape_outside_code, find_fences, inline_text  # noqa: E402
from docsite.cli_page import build_cli  # noqa: E402

DATA = FIXTURE / "docs" / "ref" / "_data"


def fixture_ctx() -> Context:
    return Context(Api.load(FIXTURE / "openapi.json"), Meta.load(DATA / "meta.json"),
                   Labels.load(DATA / "labels.json"), PlainRenderer(), Problems())


def page_from(text: str, path: str = "ref/sales/x.md") -> Page:
    page = Page(path, "x", "接口目录", "销售")
    page.meta, page.body, page.offset = parse_front_matter(text)
    return page


class FrontMatterTest(unittest.TestCase):
    def test_parses_keys_and_strips_comments(self):
        meta, body, offset = parse_front_matter("---\ntitle: 销售订单\nsummary: 订货。   # 注释\ntypes: a, b\n---\n正文\n")
        self.assertEqual(meta, {"title": "销售订单", "summary": "订货。", "types": "a, b"})
        self.assertEqual(body, "正文\n")
        self.assertEqual(offset, 5)

    def test_comment_only_value(self):
        meta, _, _ = parse_front_matter("---\ntitle: x\narchives:   # 本页的档案\n---\n")
        self.assertEqual(meta["archives"], "")

    def test_without_front_matter(self):
        self.assertEqual(parse_front_matter("# 标题\n"), ({}, "# 标题\n", 0))

    def test_errors(self):
        with self.assertRaises(ValueError):
            parse_front_matter("---\ntitle: x\n")
        with self.assertRaises(ValueError):
            parse_front_matter("---\n不是键值\n---\n")

    def test_page_lists(self):
        page = page_from("---\ntypes: sale_order, dispatch\narchives:\n---\n")
        self.assertEqual(page.types, ["sale_order", "dispatch"])
        self.assertEqual(page.archives, [])
        self.assertEqual(page.href_to("guide/writes.md"), "../../guide/writes.html")
        self.assertEqual(page.root, "../../")


class OpBlockTest(unittest.TestCase):
    def test_parse(self):
        spec = parse_op(["POST /v1/co/vouchers/create", "type: sale_order, dispatch", "action: verify"], 7)
        self.assertEqual((spec.method, spec.route, spec.line), ("POST", "vouchers/create", 7))
        self.assertEqual(spec.discs, {"type": ["sale_order", "dispatch"]})
        self.assertEqual(spec.actions, ["verify"])
        self.assertEqual(spec.anchors(), ["op-vouchers-create-sale_order", "op-vouchers-create-dispatch"])
        self.assertEqual(spec.path, "/v1/co/vouchers/create")

    def test_source_type_is_display_only(self):
        spec = parse_op(["POST vouchers/generate", "type: material_out", "source_type: material_app, production_order"])
        self.assertEqual(spec.source_types, ["material_app", "production_order"])
        self.assertEqual(spec.items(), [("vouchers/generate", "type", "material_out")])  # 不算覆盖项
        self.assertEqual(spec.anchors(), ["op-vouchers-generate-material_out"])

    def test_no_discriminator(self):
        spec = parse_op(["GET health"])
        self.assertEqual(spec.anchors(), ["op-health"])
        self.assertEqual(spec.items(), [("health", None, None)])

    def test_errors(self):
        for body in ([], ["PUT x"], ["POST"], ["POST a b"], ["POST x", "color: red"], ["POST x", "type: a", "type: b"],
                     ["POST x", "type:"], ["POST Bad Route"], ["POST x", "off: some"]):
            with self.subTest(body=body), self.assertRaises(ValueError):
                parse_op(body)

    def test_iter_blocks_skips_other_fences(self):
        text = "a\n\n```json\n{}\n```\n\n  ```op\n  POST health\n  ```\n"
        self.assertEqual(iter_op_blocks(text), [(7, ["POST health"])])

    def test_fences(self):
        fences = find_fences(["~~~ text", "```", "~~~", "", "````md 标题 (x)", "```", "````", "```", "open"])
        self.assertEqual([(f.start, f.end, f.info) for f in fences], [(0, 2, "text"), (4, 6, "md 标题 (x)"), (7, 8, "")])
        self.assertEqual(fences[1].body, ["```"])

    def test_unique_ids(self):
        used: set[str] = set()
        self.assertEqual(unique_ids(["a", "b"], used), ["a", "b"])
        self.assertEqual(unique_ids(["a"], used), ["a-2"])
        self.assertEqual(unique_ids(["a"], used), ["a-3"])


class CatalogEntryTest(unittest.TestCase):
    def entry(self, tables, sources=()):
        ctx = fixture_ctx()
        card = build_card(parse_op(["POST vouchers/create", "type: sale_order"]), ctx.api, ctx.meta, ("p.md", 0, "用途"))
        card.fields, card.sources = list(tables), list(sources)
        return card_entry(card, "p.html")

    @staticmethod
    def tables(kind, name, source=""):
        return [FieldTable("表头", "head", [FieldRow(name, "", True)], kind=kind, source=source)]

    def test_single_kind_keeps_flat_fields(self):
        entry = self.entry(self.tables("sale_order", "ccuscode"))
        self.assertEqual(entry["fields"]["head"], [{"name": "ccuscode", "label": "", "required": True}])
        self.assertNotIn("fields_variants", entry)
        self.assertNotIn("source_type", entry)

    def test_each_type_and_source_has_its_own_fields(self):
        entry = self.entry(self.tables("shape_change", "igroupno") + self.tables("assembly", "caccpcode"))
        self.assertNotIn("fields", entry)
        self.assertEqual([(v["type"], v["fields"]["head"][0]["name"]) for v in entry["fields_variants"]],
                         [("shape_change", "igroupno"), ("assembly", "caccpcode")])
        entry = self.entry(self.tables("material_out", "a", "production_order") + self.tables("material_out", "b", "material_app"))
        self.assertEqual([v["source_type"] for v in entry["fields_variants"]], ["production_order", "material_app"])

    def test_generate_cards_carry_source_type(self):
        self.assertEqual(self.entry([], ["material_app"])["source_type"], ["material_app"])

    def test_params_and_fields_together(self):
        ctx = fixture_ctx()
        prep = prepare(page_from((FIXTURE / "docs/ref/sales/sale-order.md").read_text(encoding="utf-8"),
                                 "ref/sales/sale-order.md"), ctx)
        entry = card_entry(prep.cards[1], "p.html")
        self.assertIn("params", entry)
        self.assertIn("fields", entry)


class CardTest(unittest.TestCase):
    def setUp(self):
        self.ctx = fixture_ctx()

    def card(self, body):
        return build_card(parse_op(body), self.ctx.api, self.ctx.meta, ("p.md", 0, "用途"))

    def test_badges_and_tier2(self):
        card = self.card(["POST vouchers/create", "type: sale_order, stock_opening"])
        self.assertEqual((card.access, card.dry_run, card.idempotent), ("write", True, True))
        self.assertEqual(card.tier2, ["stock_opening"])
        self.assertEqual(self.card(["POST vouchers/load", "type: sale_order"]).tier2, [])

    def test_unknown_route_and_value(self):
        for body in (["POST vouchers/nope"], ["GET vouchers/create"], ["POST vouchers/create", "type: bom"],
                     ["POST vouchers/create", "flag: AR"]):
            with self.subTest(body=body), self.assertRaises(ValueError):
                self.card(body)

    def test_off_override(self):
        partial = self.card(["POST vouchers/create", "type: stock_opening", "off: partial"])
        self.assertTrue(partial.partial)
        self.assertEqual(partial.off_texts, ["测试账套专用"])
        self.assertIn(("tier2", "部分默认关闭"), badge_list(partial))
        none = self.card(["POST vouchers/create", "type: stock_opening", "off: none"])
        self.assertEqual((none.tier2, none.off_texts), ([], []))

    def test_generic_card_not_default_off(self):
        card = self.card(["POST vouchers/create"])
        self.assertEqual((card.tier2, card.off_texts), ([], []))

    def test_route_only_site_matches_all(self):
        self.ctx.meta.test_only.append(type(self.ctx.meta.test_only[0])("reports/stock_ledger", "st", ""))
        self.assertIs(self.card(["POST reports/stock_ledger"]).tier2, True)


class FieldsTest(unittest.TestCase):
    def setUp(self):
        self.meta = Meta.load(DATA / "meta.json")
        self.labels = Labels.load(DATA / "labels.json")

    def test_voucher_create(self):
        head, lines = voucher_tables(self.meta, self.labels, "sale_order", "create", None)
        rows = {r.name: r for r in head.rows}
        self.assertTrue(rows["ccuscode"].required)
        self.assertEqual(rows["cdepcode"].label, "部门编码")
        self.assertEqual(rows["cbustype"].note, "取值：普通销售、委托代销")
        self.assertEqual(rows["cdefine1 – cdefine16"].label, "表头自定义项")
        self.assertEqual(lines.notes, ["表体 1 – 200 行。"])
        text = fields_md([head, lines])
        self.assertIn("| `ccuscode` | 客户编码 | 是 |  |", text)

    def test_generate_falls_back_to_create_labels(self):
        head, lines = voucher_tables(self.meta, self.labels, "dispatch", "generate", "sale_order")
        self.assertEqual(head.rows[0].label, "备注")
        self.assertEqual(lines.rows[0].label, "")
        self.assertIn("表体另收行控制字段：`source_line_id`、`quantity`。", lines.notes)

    def test_missing_data(self):
        for args in (("bom", "create", None), ("sale_order", "update", None), ("dispatch", "generate", "x")):
            with self.subTest(args=args), self.assertRaises(LookupError):
                voucher_tables(self.meta, self.labels, *args)
        with self.assertRaises(LookupError):
            archive_table(self.meta, self.labels, "vendor")

    def test_archive_labels_case_insensitive(self):
        table = archive_table(self.meta, self.labels, "customer")
        self.assertEqual([(r.name, r.label) for r in table.rows], [("name", "客户名称"), ("abbrname", "")])

    def test_tolerant_meta(self):
        meta = Meta({"kinds": {"a": {"title": "甲"}}, "test_only_sites": [["/u8co/v1/x/y", "a", "t"], 3]})
        self.assertEqual(meta.kinds["a"].title, "甲")
        self.assertEqual([(s.route, s.kind) for s in meta.test_only], [("x/y", "a")])
        self.assertEqual(Meta().kinds, {})


class FormatTest(unittest.TestCase):
    def test_json_pretty(self):
        short = '{"ok": true}'
        self.assertEqual(pretty(short), short)
        self.assertEqual(pretty('{"a": …}'), '{"a": …}')
        long = '{"acc": "801", "operator": "op001", "type": "sale_order", "head": {"ccuscode": "C900001"}, "x": "' + "y" * 20 + '"}'
        self.assertEqual(pretty(long).splitlines()[:2], ["{", '  "acc": "801",'])
        self.assertIn('  "head": {"ccuscode": "C900001"},', pretty(long))

    def test_long_tables_fold(self):
        table = FieldTable("表头", "head", [FieldRow(f"f{i}", "", False) for i in range(16)])
        html = fields_html([table], str)
        self.assertIn("<summary>其余 6 个字段</summary>", html)
        self.assertNotIn("<details", fields_html([FieldTable("", "head", table.rows[:15])], str))
        self.assertEqual(fields_md([table]).count("| `f"), 16)


class TextTest(unittest.TestCase):
    def test_inline_text_keeps_placeholders(self):
        self.assertEqual(inline_text("按 <第一段>:<第二段> 匹配，`db:<库名>` <b>粗</b><br/>"), "按 <第一段>:<第二段> 匹配，db:<库名> 粗")

    def test_escape_outside_code(self):
        self.assertEqual(escape_outside_code("a <b> `<c>` & d"), "a &lt;b&gt; `<c>` &amp; d")

    def test_describe_nested_fences(self):
        text = "````md\n```\n代码里的句子。\n\n```\n````\n\n真正正文。\n"
        self.assertEqual(describe(text), "真正正文。")


class CliTest(unittest.TestCase):
    def test_login_elision_and_nested(self):
        import argparse

        parser = argparse.ArgumentParser(prog="u8co_client")
        sub = parser.add_subparsers(dest="command")
        full = sub.add_parser("load", help="读取单据")
        for flag in ("--base-url", "--acc", "--year", "--operator", "--date"):
            full.add_argument(flag)
        full.add_argument("--dry-run", action="store_true", help="预演")
        sub.add_parser("health").add_argument("--base-url", help="桥地址")
        compat = sub.add_parser("compat")
        inner = compat.add_subparsers(dest="action")
        inner.add_parser("status", help="状态").add_argument("--detail", action="store_true", help="明细")
        text = build_cli(parser)
        load = text[text.index("### load"):text.index("### health")]
        self.assertIn("`--dry-run`", load)
        self.assertNotIn("`--acc`", load)
        self.assertIn("另收[登录参数](#common-args)", load)
        health = text[text.index("### health"):]
        self.assertIn("`--base-url`", health.split("###")[1])
        self.assertNotIn("另收", health.split("###")[1])
        self.assertIn("#### compat status {#cmd-compat-status}", text)
        self.assertIn("`--detail`", text)


class PrepareTest(unittest.TestCase):
    def setUp(self):
        self.ctx = fixture_ctx()

    def test_fixture_page(self):
        page = page_from((FIXTURE / "docs/ref/sales/sale-order.md").read_text(encoding="utf-8"), "ref/sales/sale-order.md")
        prep = prepare(page, self.ctx)
        self.assertEqual(self.ctx.problems.items, [])
        self.assertEqual([c.anchor for c in prep.cards],
                         ["op-vouchers-load-sale_order", "op-vouchers-create-sale_order", "op-vouchers-create-stock_opening"])
        create = prep.cards[1]
        self.assertEqual(create.purpose, "新增一张未审核的销售订单。")
        self.assertEqual([p.name for p in create.params], ["head", "lines", "remark"])
        self.assertEqual(len(create.fields), 2)
        self.assertIn("`POST /v1/co/vouchers/create` type=sale_order · 写 · 支持预演 · 幂等键", prep.md_src)
        self.assertIn("默认关闭（[开启方法](../../guide/writes.md#enable-writes)）", prep.md_src)
        self.assertIn("| `id` | integer | 是 | 单据主键 |", prep.md_src)
        self.assertIn("```json 请求（示例）", prep.md_src)
        self.assertNotIn("<!--", prep.md_src)
        self.assertIn("cinvcode", prep.section_keys[1])

    def test_errors_carry_page_and_line(self):
        text = "---\ntitle: x\ntypes: a, b\n---\n\n<!-- params -->\n\n<!-- fields create -->\n\n<!-- frobnicate -->\n"
        prepare(page_from(text), self.ctx)
        problems = sorted(self.ctx.problems.items)
        self.assertEqual(len(problems), 3)
        self.assertTrue(problems[0].startswith("docs/ref/sales/x.md:10: 未知的标记"))
        self.assertIn("x.md:6: params 标记必须紧跟在 op 块之后", problems[1])
        self.assertIn("x.md:8: 页面头部 types 不是恰好一个值", problems[2])

    def test_purpose_is_first_paragraph_under_heading(self):
        text = ("## a\n\n第一段。\n\n第二段。\n\n```op\nPOST vouchers/load\ntype: sale_order\n```\n\n"
                "### b\n\n- 列表不算\n\n```op\nPOST vouchers/create\ntype: sale_order\n```\n")
        prep = prepare(page_from(text), self.ctx)
        self.assertEqual([c.purpose for c in prep.cards], ["第一段。", ""])
        self.assertEqual(self.ctx.problems.items, [])
        self.assertEqual(len(self.ctx.problems.warnings), 1)
        self.assertIn("x.md:16: 卡片没有用途句", self.ctx.problems.warnings[0])

    def test_duplicate_cards_get_suffix(self):
        text = "## a\n\n```op\nPOST vouchers/load\ntype: sale_order\n```\n\n```op\nPOST vouchers/load\ntype: sale_order\n```\n"
        prep = prepare(page_from(text), self.ctx)
        self.assertEqual([c.anchor for c in prep.cards], ["op-vouchers-load-sale_order", "op-vouchers-load-sale_order-2"])

    def test_legacy_pages_ignore_unknown_comments(self):
        page = page_from("# 标题\n\n<!-- toc -->\n", "mcp.md")
        prepare(page, self.ctx)
        self.assertEqual(self.ctx.problems.items, [])


class LinksTest(unittest.TestCase):
    def links(self, repo_url=None) -> SiteLinks:
        links = SiteLinks(FIXTURE, {"guide/writes.md", "ref/sales/sale-order.md"}, repo_url)
        links.ids = {"guide/writes.md": {"enable-writes"}, "ref/sales/sale-order.md": {"load"}}
        return links

    def test_rewrite_html(self):
        problems = Problems()
        html = ('<a href="../../guide/writes.md#enable-writes">a</a><a href="#load">b</a>'
                '<a href="../../../README.md">c</a><a href="https://example.com/x">d</a>')
        out = rewrite_html(html, "ref/sales/sale-order.md", self.links("https://example.com/org/repo"), problems)
        self.assertEqual(problems.items, [])
        self.assertIn('href="../../guide/writes.html#enable-writes"', out)
        self.assertIn('href="#load"', out)
        self.assertIn('href="https://example.com/org/repo/blob/HEAD/README.md"', out)
        self.assertIn('href="https://example.com/x"', out)

    def test_repo_link_without_repo_url_keeps_text(self):
        out = rewrite_html('<a href="../../../README.md">仓库说明</a>', "ref/sales/sale-order.md", self.links(), Problems())
        self.assertEqual(out, "仓库说明")

    def test_broken_links(self):
        problems = Problems()
        src = "第一行\n见 [x](../../guide/writes.md#nope)\n"
        rewrite_html('<a href="../../guide/writes.md#nope">x</a><a href="missing.md">y</a><a href="#zz">z</a>',
                     "ref/sales/sale-order.md", self.links(), problems, src)
        self.assertEqual(len(problems.items), 3)
        self.assertIn("docs/ref/sales/sale-order.md:2: 锚点不存在：../../guide/writes.md#nope", problems.items)

    def test_href_in_any_attribute_position(self):
        problems = Problems()
        out = rewrite_html('<a class="badge" href="../../guide/writes.html#nope" title="t">x</a>',
                           "ref/sales/sale-order.md", self.links(), problems)
        self.assertEqual(len(problems.items), 1)
        self.assertIn('<a class="badge" href="../../guide/writes.html#nope" title="t">x</a>', out)

    def test_root_relative_is_missing(self):
        self.assertEqual(self.links().resolve("/guide/writes.md", "ref/sales/x.md")[0], "missing")

    def test_rewrite_md_skips_code(self):
        text = "```md\n[说明](../../../README.md)\n```\n`[a](../../../README.md)` [b](../../../README.md \"t\")"
        out = rewrite_md(text, "ref/sales/sale-order.md", self.links("https://example.com/r"))
        self.assertEqual(out, "```md\n[说明](../../../README.md)\n```\n`[a](../../../README.md)` "
                              "[b](https://example.com/r/blob/HEAD/README.md \"t\")")

    def test_rewrite_md(self):
        text = "[a](../../guide/writes.md#enable-writes) [b](../../../README.md)"
        out = rewrite_md(text, "ref/sales/sale-order.md", self.links("https://example.com/org/repo"))
        self.assertEqual(out, "[a](../../guide/writes.md#enable-writes) [b](https://example.com/org/repo/blob/HEAD/README.md)")


class MatrixTest(unittest.TestCase):
    def test_matrix(self):
        ctx = fixture_ctx()
        nav = load_nav(FIXTURE / "docs" / "nav.json")
        for page in nav.pages:
            read_page(page, FIXTURE / "docs")
        prep = prepare(nav.page("ref/sales/sale-order.md"), ctx)
        text = build_matrix(ctx.meta, nav, prep.cards)
        so = next(line for line in text.splitlines() if "`sale_order`" in line)
        self.assertEqual(
            so,
            "| [销售订单](../ref/sales/sale-order.md) `sale_order` | [✓](../ref/sales/sale-order.md#op-vouchers-load-sale_order)"
            " | ✓ | [✓](../ref/sales/sale-order.md#op-vouchers-create-sale_order) | ✓ | ✓ | ✓ | ✓ | — |",
        )
        opening = next(line for line in text.splitlines() if "`stock_opening`" in line)
        self.assertIn("#op-vouchers-create-stock_opening) 默认关闭", opening)
        self.assertIn("### 其他", text)
        self.assertIn("| [`customer`](../ref/sales/sale-order.md) | ✓ | ✓ | ✓ | ✓ | — |", text)


if __name__ == "__main__":
    unittest.main()
