"""OpenAPI 用的文档数据（scripts/docs/sync_api_docs.py）：提交的文件与文档一致，结构符合 API 端的读取口径。

只用标准库：python3 -m unittest discover -s scripts/tests。
"""

from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts" / "docs"))

import sync_api_docs  # noqa: E402
from docsite.pages import Page  # noqa: E402

DOCS = ROOT / "docs"


@unittest.skipUnless((DOCS / "nav.json").exists(), "没有 docs/")
class CommittedDataTest(unittest.TestCase):
    def test_committed_files_match_the_docs(self) -> None:
        old = sync_api_docs.stale(DOCS)
        self.assertEqual(old, [], "运行 python3 scripts/docs/sync_api_docs.py 重新生成")

    def test_routes_have_module_page_and_cards(self) -> None:
        data = json.loads((sync_api_docs.OUT_DIR / sync_api_docs.DOCS_FILE).read_text(encoding="utf-8"))
        names = [m["name"] for m in data["modules"]]
        self.assertEqual(names[:2], [sync_api_docs.GUIDE_MODULE, sync_api_docs.SHARED_MODULE])
        route = data["routes"]["vouchers/create"]
        self.assertEqual(route["module"], sync_api_docs.SHARED_MODULE)
        self.assertEqual(route["page"], "guide/vouchers.html")
        for name, entry in data["routes"].items():
            self.assertIn(entry["module"], names, name)
            self.assertTrue(entry["cards"], name)


class CardScanTest(unittest.TestCase):
    def _page(self, body: str, path: str = "ref/sales/x.md", group: str | None = "销售") -> Page:
        page = Page(path, "x", "接口目录", group)
        page.body = body
        return page

    def test_purpose_anchor_and_first_request_example(self) -> None:
        body = (
            "## 新增 {#create}\n\n新增一张单据。另有说明。\n\n```op\nPOST vouchers/create\ntype: a, b\n```\n\n"
            '```json 响应\n{"ok": true}\n```\n\n```json 请求\n{"type": "a"}\n```\n\n'
            "## 删除\n\n```op\nPOST vouchers/delete\ntype: a\n```\n\n```json 请求\n{bad\n```\n"
        )
        cards = sync_api_docs.page_cards(self._page(body))
        self.assertEqual([c.route for c in cards], ["vouchers/create", "vouchers/delete"])
        first, second = cards
        self.assertEqual(first.purpose, "新增一张单据。")
        self.assertEqual(first.anchors, ["op-vouchers-create-a", "op-vouchers-create-b"])
        self.assertEqual(first.example, {"type": "a"})
        self.assertEqual(second.purpose, "")  # 新小节、没有正文
        self.assertIsNone(second.example)  # 不是合法 JSON

    def test_module_prefers_shared_page_then_heaviest_group(self) -> None:
        order = ["销售", "系统"]

        def card(path: str, group: str | None, values: list[str]):
            return sync_api_docs.CardData("r", values, self._page("", path, group), ["x"], "")

        shared = [card("ref/sales/a.md", "销售", ["a"]), card(sync_api_docs.SHARED_PAGE, None, [])]
        self.assertEqual(sync_api_docs.module_of(shared, order), sync_api_docs.SHARED_MODULE)
        mixed = [card("ref/sales/a.md", "销售", ["a"]), card("ref/system/m.md", "系统", ["a", "b"])]
        self.assertEqual(sync_api_docs.module_of(mixed, order), "系统")
        guide = [card("guide/quickstart.md", None, [])]
        self.assertEqual(sync_api_docs.module_of(guide, order), sync_api_docs.GUIDE_MODULE)


if __name__ == "__main__":
    unittest.main()
