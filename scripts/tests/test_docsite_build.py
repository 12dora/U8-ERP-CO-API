"""文档站点整站构建：夹具站点（scripts/tests/fixtures/docsite）→ 临时目录。

catalog.json 与搜索索引的确定性只用标准库（PlainRenderer）；HTML 渲染、锚点检查要 markdown，没有时跳过。
"""

from __future__ import annotations

import importlib.util
import json
import re
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts" / "docs"))
FIXTURE = Path(__file__).resolve().parent / "fixtures" / "docsite"

from docsite.build import Options, build  # noqa: E402
from docsite.render import PlainRenderer  # noqa: E402
from docsite.text import BuildError  # noqa: E402

HAS_MARKDOWN = importlib.util.find_spec("markdown") is not None


class SiteCase(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp)
        self.docs = self.tmp / "repo" / "docs"
        shutil.copytree(FIXTURE / "docs", self.docs)
        shutil.copytree(ROOT / "docs" / "site", self.docs / "site")
        shutil.copyfile(FIXTURE / "README.md", self.tmp / "repo" / "README.md")

    def build(self, out_name: str, renderer=None, **extra) -> Path:
        out = self.tmp / out_name
        opts = Options(out, FIXTURE / "openapi.json", docs=self.docs, renderer=renderer,
                       repo_root=self.tmp / "repo", **extra)
        build(opts)
        return out


class DeterminismTest(SiteCase):
    def test_catalog_and_index_are_deterministic(self):
        first = self.build("a", PlainRenderer())
        second = self.build("b", PlainRenderer())
        for name in ("catalog.json", "search-index.json", "llms.txt", "ref/sales/sale-order.md"):
            with self.subTest(name=name):
                self.assertEqual((first / name).read_bytes(), (second / name).read_bytes())
        catalog = json.loads((first / "catalog.json").read_text(encoding="utf-8"))
        routes = [(op["route"], op["url"]) for op in catalog["operations"]]
        self.assertEqual(routes, sorted(routes))
        create = next(op for op in catalog["operations"] if op["url"].endswith("op-vouchers-create-sale_order"))
        self.assertEqual(create["fields"]["head"][0], {"name": "ccuscode", "label": "客户编码", "required": True})
        self.assertEqual(create["params"][2]["description"], "备注。")
        self.assertEqual(create["access"], "write")
        opening = next(op for op in catalog["operations"] if op["url"].endswith("stock_opening"))
        self.assertEqual(opening["default_off"], ["stock_opening"])

    def test_op_anchors_exist_in_markdown_copy(self):
        # 矩阵和 catalog.json 的 #op-… 链接在 .md 副本里也要有对应锚点。
        out = self.build("m", PlainRenderer())
        catalog = json.loads((out / "catalog.json").read_text(encoding="utf-8"))
        wanted = set()
        for op in catalog["operations"]:
            path, _, anchor = op["url"].partition("#")
            wanted.add((path[: -len(".html")] + ".md", anchor))
        matrix = (out / "guide/matrix.md").read_text(encoding="utf-8")
        for target, anchor in re.findall(r"\]\(\.\./([^)#]+\.md)#(op-[^)]+)\)", matrix):
            wanted.add((target, anchor))
        self.assertTrue(wanted)
        for path, anchor in sorted(wanted):
            with self.subTest(path=path, anchor=anchor):
                text = (out / path).read_text(encoding="utf-8")
                self.assertIn(f'<a id="{anchor}"></a>', text)

    def test_outputs_without_site_url(self):
        out = self.build("c", PlainRenderer())
        for name in ("index.html", "404.html", "robots.txt", "llms.txt", "assets/site.css", "assets/site.js",
                     "guide/matrix.html", "guide/matrix.md", "ref/sales/sale-order.html"):
            self.assertTrue((out / name).exists(), name)
        self.assertFalse((out / "sitemap.xml").exists())
        self.assertNotIn("canonical", (out / "index.html").read_text(encoding="utf-8"))
        llms = (out / "llms.txt").read_text(encoding="utf-8")
        self.assertIn("- [销售订单](ref/sales/sale-order.md): 客户订货。", llms)

    def test_site_url(self):
        out = self.build("d", PlainRenderer(), site_url="https://docs.example.com/u8co")
        self.assertIn("<loc>https://docs.example.com/u8co/ref/sales/sale-order.html</loc>",
                      (out / "sitemap.xml").read_text(encoding="utf-8"))
        self.assertIn('rel="canonical" href="https://docs.example.com/u8co/guide/writes.html"',
                      (out / "guide/writes.html").read_text(encoding="utf-8"))
        self.assertIn("Sitemap: https://docs.example.com/u8co/sitemap.xml", (out / "robots.txt").read_text(encoding="utf-8"))

    def test_titles_carry_the_product_name(self):
        out = self.build("t", PlainRenderer())
        expected = {
            "index.html": "用友 U8+ REST API 接口文档（非官方）",
            "ref/sales/sale-order.html": "销售订单接口 · 用友 U8+ API",
            "guide/matrix.html": "支持总览 · 用友 U8+ API",
        }
        for path, title in expected.items():
            with self.subTest(path=path):
                text = (out / path).read_text(encoding="utf-8")
                self.assertIn(f"<title>{title}</title>", text)
                self.assertIn(f'<meta property="og:title" content="{title}">', text)

    def test_unknown_route_fails(self):
        page = self.docs / "ref/sales/sale-order.md"
        page.write_text(page.read_text(encoding="utf-8") + "\n```op\nPOST vouchers/nope\n```\n", encoding="utf-8")
        with self.assertRaises(BuildError) as caught:
            self.build("e", PlainRenderer())
        self.assertTrue(any("vouchers/nope" in item and "sale-order.md:" in item for item in caught.exception.problems))

    def test_missing_nav_page_fails(self):
        (self.docs / "guide/writes.md").unlink()
        with self.assertRaises(BuildError):
            self.build("f", PlainRenderer())


@unittest.skipUnless(HAS_MARKDOWN, "需要 markdown（uv run --with markdown==3.7）")
class RenderTest(SiteCase):
    def test_html(self):
        out = self.build("g", repo_url="https://example.com/org/repo")
        page = (out / "ref/sales/sale-order.html").read_text(encoding="utf-8")
        self.assertIn('<div class="op-card" id="op-vouchers-create-sale_order"', page)
        self.assertIn('<a class="badge badge-tier2" href="../../guide/writes.html#enable-writes" title="测试账套专用">默认关闭</a>', page)
        self.assertIn('<h2 id="create">新增</h2>', page)
        self.assertIn('<a href="#create">新增</a>', page)  # 本页目录
        self.assertIn('href="../../guide/conventions.html#common-params"', page)
        self.assertIn("请求（示例） · json", page)
        self.assertIn('aria-current="page"', page)
        guide = (out / "guide/conventions.html").read_text(encoding="utf-8")
        self.assertIn('href="https://example.com/org/repo/blob/HEAD/README.md"', guide)
        matrix = (out / "guide/matrix.html").read_text(encoding="utf-8")
        self.assertIn('href="../ref/sales/sale-order.html#op-vouchers-load-sale_order"', matrix)
        index = json.loads((out / "search-index.json").read_text(encoding="utf-8"))
        sale = next(p for p in index["pages"] if p["url"] == "ref/sales/sale-order.html")
        self.assertEqual([s["id"] for s in sale["sections"]], ["load", "create", "opening", "customer"])
        self.assertIn("ccuscode", sale["sections"][1]["keys"])

    def test_broken_anchor_fails(self):
        page = self.docs / "guide/writes.md"
        page.write_text(page.read_text(encoding="utf-8") + "\n见 [约定](conventions.md#nope)。\n", encoding="utf-8")
        with self.assertRaises(BuildError) as caught:
            self.build("h")
        self.assertIn("docs/guide/writes.md:10: 锚点不存在：conventions.md#nope", caught.exception.problems)

    def add_image(self, src: str) -> None:
        (self.docs / "images").mkdir(exist_ok=True)
        (self.docs / "images/page.png").write_bytes(b"png")
        page = self.docs / "guide/writes.md"
        page.write_text(page.read_text(encoding="utf-8") + f"\n![示例图]({src})\n", encoding="utf-8")

    def test_images_are_copied(self):
        self.add_image("../images/page.png")
        out = self.build("i")
        self.assertEqual((out / "images/page.png").read_bytes(), b"png")
        self.assertIn('src="../images/page.png"', (out / "guide/writes.html").read_text(encoding="utf-8"))
        self.assertIn("](../images/page.png)", (out / "guide/writes.md").read_text(encoding="utf-8"))

    def test_missing_image_fails(self):
        for src in ("../images/nope.png", "images/page.png", "../site/site.css"):
            with self.subTest(src=src):
                self.docs.joinpath("guide/writes.md").write_text("# 写入\n", encoding="utf-8")
                self.add_image(src)
                with self.assertRaises(BuildError) as caught:
                    self.build("j")
                self.assertTrue(any(src in item and "图片" in item for item in caught.exception.problems))


if __name__ == "__main__":
    unittest.main()
