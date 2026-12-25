"""单据读取比对的纯逻辑：取样、差异归并、形态识别、报告。"""

from __future__ import annotations

import json
import unittest

from co.e2e.load_compare import compare_kind, differences, main, report, spread, traits


def _doc(doc_id: int, head: dict, lines: list) -> dict:
    return {"id": doc_id, "response": {"ok": True, "id": doc_id, "head": head, "lines": lines}}


class LoadCompareTests(unittest.TestCase):
    def test_spread_keeps_both_ends(self) -> None:
        self.assertEqual(spread([1, 2, 3], 5), [1, 2, 3])
        picked = spread(list(range(1, 101)), 10)
        self.assertEqual((picked[0], picked[-1], len(set(picked))), (1, 100, 10))

    def test_differences_name_missing_extra_value_and_order(self) -> None:
        old = {"a": "1", "lines": [{"x": "1", "y": "2"}]}
        new = {"a": "1.0", "lines": [{"y": "2", "x": "1"}], "z": ""}
        found = {(kind, path) for kind, path, _a, _b in differences(old, new)}
        self.assertEqual(found, {("value", "a"), ("order", "lines[]"), ("extra", "z")})
        self.assertEqual([d[:2] for d in differences({"a": 1}, {})], [("missing", "a")])
        self.assertEqual([d[:2] for d in differences({"l": [1]}, {"l": []})], [("count", "l[]")])

    def test_key_order_alone_is_not_identical(self) -> None:
        got = compare_kind([_doc(1, {"a": "1", "b": "2"}, [])], [_doc(1, {"b": "2", "a": "1"}, [])])
        self.assertEqual((got["docs"], got["same"]), (1, 0))
        self.assertIn(("order", "response.head"), got["differences"])

    def test_identical_documents_and_errors_are_counted(self) -> None:
        rows = [_doc(1, {"a": "1"}, []), {"id": 2, "error": [404, "not_found", "单据不存在"]}]
        got = compare_kind(rows, json.loads(json.dumps(rows)))
        self.assertEqual((got["docs"], got["same"], got["errors"], got["differences"]), (2, 2, 1, {}))
        self.assertIn("| sale_out | 2 | 2 | 1 |", report({"sale_out": got}))

    def test_traits_read_the_document_shape(self) -> None:
        lines = [{"iQuantity": "-1", "cBatch": "B1", "serials": []}, {"iquantity": "2", "cbcloser": "张三"}]
        seen = traits({"head": {"chdefine1": "文本A"}, "lines": lines, "state": {"verified": True}})
        self.assertEqual(seen, {"red", "multi_line", "batch", "closed", "verified", "extradefine"})

    def test_diff_command_exit_code(self) -> None:
        import tempfile
        from contextlib import redirect_stdout
        from io import StringIO
        from pathlib import Path

        with tempfile.TemporaryDirectory() as root:
            for name, value in (("a", "1"), ("b", "2")):
                folder = Path(root) / name
                folder.mkdir()
                (folder / "other_in.json").write_text(json.dumps([_doc(1, {"v": value}, [])]), encoding="utf-8")
            with redirect_stdout(StringIO()):
                self.assertEqual(main(["diff", f"{root}/a", f"{root}/a"]), 0)
                self.assertEqual(main(["diff", f"{root}/a", f"{root}/b"]), 1)


if __name__ == "__main__":
    unittest.main()
