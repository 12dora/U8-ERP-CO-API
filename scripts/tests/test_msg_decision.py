"""消息文本判定门禁（scripts/quality/check_msg_decision.py）的单元测试。"""

from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts/quality"))

import check_msg_decision as gate  # noqa: E402  上一行把脚本目录加进了导入路径


class CsScanTests(unittest.TestCase):
    def test_positive_cs_message_comparisons(self) -> None:
        src = "\n".join(
            [
                "class Demo {",
                "    bool A(Exception ex) { return ex.Message.StartsWith(\"x\"); }",
                "    bool B(Exception ex) { return ex.Message.EndsWith(\"x\"); }",
                "    bool C(Exception ex) { return ex.Message.Contains(\"x\"); }",
                "    bool D(Exception ex) { return ex.Message.IndexOf(\"x\") >= 0; }",
                "    bool E(Exception ex) { return ex.Message == \"失败\"; }",
                "    bool F(Exception ex) { return Regex.IsMatch(ex.Message, \"abc\"); }",
                "    bool G(Exception ex) { string s = ex.Message ?? \"\"; return s.IndexOf(\"x\") >= 0; }",
                "    bool H(Exception ex) { return FirstLine(ex.Message).Contains(\"x\"); }",
                "    bool I(Exception ex) { return ex.Message.Equals(\"失败\"); }",
                "    bool J(Exception ex) { var s = ex.Message; return s == \"失败\"; }",
                "    bool K(Exception ex) { string s = ex.Message; return s.Equals(\"失败\"); }",
                "    bool L(Reply reply) { string body = reply.Body ?? \"\"; return body.IndexOf(\"token失效\") >= 0; }",
                "    bool M(string problem) { return problem.StartsWith(\"出箱\"); }",
                "    bool N(Exception ex) { return (ex.Message ?? \"\").Contains(\"失败\"); }",
                "    bool O(Exception ex) { return (ex.Message ?? string.Empty).IndexOf(\"失败\") >= 0; }",
                "    bool P(string message) { return (message ?? \"\").Equals(\"失败\"); }",
                "}",
            ]
        )
        hits = gate.scan_cs_text("co/bridge/src/Demo.cs", src)
        self.assertEqual([item.line for item in hits], [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17])

    def test_negative_cs_safe_patterns(self) -> None:
        src = "\n".join(
            [
                "class Demo {",
                "    // ex.Message.Contains(\"ignored in comment\")",
                "    /* ex.Message == \"ignored in block\" */",
                "    string A(Exception ex) { return ex.Message == null ? \"\" : ex.Message.Trim(); }",
                "    bool B(Exception ex) { return ex.Message != null && ex.Message != \"\"; }",
                "    bool C(BridgeException ex) { return ex.Code == \"login_failed\" && ex.Retryable; }",
                "    bool D(string code) { return code.StartsWith(\"C900\"); }",
                "    string E(BridgeException ex) { return string.Equals(ex.Code, \"bad_request\") ? ex.Message : \"\"; }",
                "    string F() { return \"ex.Message.Contains(x)\"; }",
                "    string G() { return @\"ex.Message == \"\"abc\"\"\"; }",
                "    string H(Exception ex) { return (ex.Message ?? \"\").Trim(); }",
                "    bool I(Exception ex, string code) { return Keep(ex.Message ?? \"\", code.Contains(\"x\")); }",
                "}",
            ]
        )
        self.assertEqual(gate.scan_cs_text("co/bridge/src/Demo.cs", src), [])


class PyScanTests(unittest.TestCase):
    def test_positive_py_message_comparisons(self) -> None:
        src = "\n".join(
            [
                "import re",
                "CONST = '未知路径'",
                "def f(exc, message, error, body):",
                "    a = 'dup' in message",
                "    b = message.startswith('失败')",
                "    c = exc.message == '口令错'",
                "    d = error == '余额为零'",
                "    e = 'bad' in str(exc)",
                "    g = re.search('x', body.get('message'))",
                "    h = '失败' in (message or '')",
                "    raw = body.get('message')",
                "    text = raw.strip() if isinstance(raw, str) else ''",
                "    k = text == CONST",
                "    return a, b, c, d, e, g, h, k",
            ]
        )
        hits = gate.scan_py_text("api/u8co_api/demo.py", src)
        self.assertEqual([item.line for item in hits], [4, 5, 6, 7, 8, 9, 10, 13])

    def test_negative_py_safe_patterns(self) -> None:
        src = "\n".join(
            [
                "def handle(message: dict[str, object]) -> bool:",
                "    return 'id' in message and 'error' in message",
                "",
                "def check(exc, code: str, field: str | None) -> bool:",
                "    ok = exc.message is not None and exc.message != ''",
                "    return ok and code == 'bad_request' and field == 'ic_customers'",
            ]
        )
        self.assertEqual(gate.scan_py_text("api/u8co_api/demo.py", src), [])


class AllowAndRepoTests(unittest.TestCase):
    def _write(self, root: Path, rel: str, content: str) -> None:
        path = root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding="utf-8")

    def test_allow_matching_and_shrink_enforcement(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._write(root, "co/bridge/src/A.cs", 'class A { bool F(Exception ex) { return ex.Message == "x"; } }\n')
            self._write(root, "co/bridge/src/ASelfTest.cs", 'class T { bool F(Exception ex) { return ex.Message == "x"; } }\n')
            allow = {"max_count": 1, "entries": [{"file": "co/bridge/src/A.cs", "contains": 'ex.Message == "x"', "reason": "U8 原文"}]}
            self._write(root, gate.ALLOW_REL, json.dumps(allow, ensure_ascii=False))
            errors, allowed = gate.check_repo(root)
            self.assertEqual(errors, [])
            self.assertEqual(allowed, 1)

            # 一条豁免只允许匹配一行：同一文件里再多一行同类匹配必须失败。
            self._write(
                root,
                "co/bridge/src/A.cs",
                'class A {\n    bool F(Exception ex) { return ex.Message == "x"; }\n    bool G(Exception ex) { return ex.Message == "x"; }\n}\n',
            )
            errors, _ = gate.check_repo(root)
            self.assertEqual(len(errors), 1)
            self.assertIn("CS-MSG-DECISION", errors[0])

            # 清理掉旧代码后，零豁免条目必须可以通过。
            self._write(root, "co/bridge/src/A.cs", "class A { bool F(BridgeException ex) { return ex.Retryable; } }\n")
            errors, _ = gate.check_repo(root)
            self.assertEqual(len(errors), 1)
            self.assertIn("MSG-ALLOW-STALE", errors[0])

            zero = {"max_count": 0, "entries": []}
            self._write(root, gate.ALLOW_REL, json.dumps(zero, ensure_ascii=False))
            errors, allowed = gate.check_repo(root)
            self.assertEqual(errors, [])
            self.assertEqual(allowed, 0)

            # max_count 未同步调小时必须失败。
            allow["max_count"] = 2
            self._write(root, gate.ALLOW_REL, json.dumps(allow, ensure_ascii=False))
            errors, _ = gate.check_repo(root)
            self.assertTrue(any("MSG-ALLOW-TIGHTEN" in e for e in errors))

    def test_script_has_no_private_path_literal(self) -> None:
        text = (ROOT / gate.SCRIPT_REL).read_text(encoding="utf-8")
        self.assertNotIn("co/bridge/" + "private", text)

    def test_repository_passes(self) -> None:
        errors, allowed = gate.check_repo(ROOT)
        self.assertEqual(errors, [])
        self.assertGreaterEqual(allowed, 0)


if __name__ == "__main__":
    unittest.main()
