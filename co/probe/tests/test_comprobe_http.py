# http.post 步骤（向本机 U8 自己的 HTTP 服务发 JSON POST）的脚本校验、写步骤判定和 C# 源码约定。不连接服务器。
from __future__ import annotations

import unittest
from pathlib import Path

from co.e2e.tests import support
from co.probe.comprobe import script_writes, validate_script, write_block_reason

_SRC = Path(__file__).resolve().parents[1] / "comprobe"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _ok(*steps: dict) -> list[dict]:
    return validate_script({"steps": list(steps)})


def _source(name: str) -> str:
    return (_SRC / name).read_text(encoding="utf-8-sig")


_POST = {"op": "http.post", "url": "http://localhost:8080/api/x", "body": "{\"a\":1}"}


class HttpScriptTests(unittest.TestCase):
    def test_full_step(self) -> None:
        steps = _ok(
            {"op": "login", "sub": "SA"},
            {**_POST, "headers": {"Authorization": "$token", "X-Trace": "abc"}, "var": "resp",
             "timeout_s": 300, "tolerate": True, "max": 20000},
            {**_POST, "url": "http://127.0.0.1:9/", "body": "$payload"},
            {**_POST, "url": "http://localhost:65535"},
        )
        self.assertEqual(len(steps), 4)

    def test_url_local_only(self) -> None:
        for url in ("http://localhost:8080/a", "http://127.0.0.1:1/", "http://localhost:80", "http://127.0.0.1:65535/a?b=1&c=2"):
            with self.subTest(url=url):
                _ok({**_POST, "url": url})
        bad = (
            "https://localhost:8080/a", "http://localhost/a", "http://example.com:8080/a", "http://198.51.100.5:8080/",
            "http://localhost.example.com:8080/", "http://localhost:8080" + "@" + "evil.example/", "http://user" + "@localhost:8080/",
            "http://localhost:0/", "http://localhost:65536/", "http://localhost:123456/", "http://[::1]:8080/",
            "http://127.0.0.2:8080/", "http://localhost:8080/a b", "http://localhost:8080/a#x", " http://localhost:8080/",
            "http://localhost:8080/a\r\nHost: x", "ftp://localhost:21/", "HTTP://LOCALHOST:8080/", "localhost:8080", "", None, 8080,
        )
        for url in bad:
            with self.subTest(url=url), self.assertRaisesRegex(ValueError, "只允许本机地址"):
                _ok({**_POST, "url": url})

    def test_body(self) -> None:
        _ok({**_POST, "body": ""})
        for bad in (None, 1, {"a": 1}, ["x"], "$", "$1x", "$__secret", "$__connstr", "$a b"):
            with self.subTest(body=bad), self.assertRaises(ValueError):
                _ok({**_POST, "body": bad})
        with self.assertRaises(ValueError):
            _ok({**_POST, "body": "x" * (1024 * 1024 + 1)})

    def test_headers(self) -> None:
        _ok({**_POST, "headers": {}}, {**_POST, "headers": None})
        bad = (
            [], "x", {"A B": "v"}, {"A:B": "v"}, {"": "v"}, {"X-A": 1}, {"X-A": None}, {"X-A": "a\r\nB: c"}, {"X-A": "a\x00"},
            {"X-A": "$__secret"}, {"X-A": "$__connstr"}, {"X-A": "$"}, {"X-A": "$a-b"}, {"X-A": "v" * 4097},
            {"Content-Type": "text/plain"}, {"content-length": "1"}, {"HOST": "x"}, {"Transfer-Encoding": "chunked"},
            {"Connection": "keep-alive"}, {"Expect": "100-continue"}, {"User-Agent": "x"},
        )
        for headers in bad:
            with self.subTest(headers=headers), self.assertRaises(ValueError):
                _ok({**_POST, "headers": headers})

    def test_other_fields(self) -> None:
        for key, value in (("timeout_s", 0), ("timeout_s", 301), ("timeout_s", "5"), ("timeout_s", True), ("timeout_s", 1.5),
                           ("max", 0), ("max", 20001), ("max", "9"), ("var", "1x"), ("var", "a b"), ("var", "$a"),
                           ("tolerate", "yes"), ("extra", 1), ("method", "PUT"), ("target", "$x")):
            with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                _ok({**_POST, key: value})
        for need in ("url", "body"):
            step = dict(_POST)
            del step[need]
            with self.subTest(need=need), self.assertRaises(ValueError):
                _ok(step)

    def test_is_write_step(self) -> None:
        # 与 net.call 同样的安全规则：脚本含 http.post 就要调试会话开着、快照在、看门狗剩余够。
        self.assertTrue(script_writes(_ok(_POST)))
        self.assertTrue(script_writes(_ok({"op": "login", "sub": "SA"}, _POST)))
        snaps = "UFDATA_801_2024_u8co_e2e_snap,UFMeta_801_u8co_e2e_snap"
        for minutes, done, snap, expect in (("12", "no", snaps, ""), ("4", "no", snaps, "5"), ("12", "yes", snaps, "还原"),
                                            ("12", "no", "none", "快照")):
            status = "snapshots %s\ndone %s\nminutes_left %s" % (snap, done, minutes)
            with self.subTest(minutes=minutes, done=done, snap=snap):
                reason = write_block_reason(_ok(_POST), status)
                self.assertIn(expect, reason)
                self.assertEqual(reason == "", expect == "")
        self.assertEqual(write_block_reason(_ok({"op": "sql", "query": "select 1"}), "snapshots none\ndone yes"), "")


class HttpSourceTests(unittest.TestCase):
    """C# 侧没有离线测试工程：这里核对源码里和脚本校验必须一致的约定。"""

    def test_wired_in(self) -> None:
        main = _source("ProbeMain.cs")
        self.assertIn("ProbeHttp.Exec(run, step)", main)
        # 写步骤预算和 tolerate 都认 http.post。
        self.assertIn('"http.post"', main[main.index("WriteOps"):])
        self.assertIn('op == "http.post"', main[main.index("static bool Tolerated"):main.index("static bool IsWindowClosed")])
        self.assertIn('op == "http.post"', _source("ProbeParse.cs"))
        watch = _source("ProbeWatch.cs")
        self.assertIn("ProbeHttp.WatchSeconds(step)", watch)
        self.assertIn("ProbeWatch.Seconds(step)", _source("ProbeParse.cs"))

    def test_local_only_and_no_leaks(self) -> None:
        text = _source("ProbeHttp.cs")
        self.assertIn(r"^http://(localhost|127\.0\.0\.1):([0-9]{1,5})(/[^\s#\x00-\x1f]*)?\z", text)
        self.assertIn("只允许本机地址", text)
        for needle in ("req.AllowAutoRedirect = false", "req.Proxy = null", 'req.Method = "POST"',
                       "application/json; charset=utf-8", "new UTF8Encoding(false)"):
            self.assertIn(needle, text)
        # 头的值只进请求：输出里没有头的值，错误里只带名字；响应体经 ProbeSecret 擦除，像口令的不存进变量。
        self.assertNotIn("kv.Value", text[text.index("static string HeaderJson"):])
        self.assertIn("ProbeSecret.IsSecret(text)", text)
        self.assertIn("ProbeSecret.IsSecret(body)", text)
        self.assertIn("run.NeedRef(", text)
        self.assertNotIn("__secret", text)
        self.assertNotIn("__connstr", text)

    def test_null_response_stream(self) -> None:
        # 204 等响应的 GetResponseStream 可能为 null：Drain 必须先判空，返回空响应体。
        text = _source("ProbeHttp.cs")
        drain = text[text.index("static byte[] Drain"):text.index("static string Decode")]
        self.assertIn("if (stream == null)", drain)
        self.assertLess(drain.index("if (stream == null)"), drain.index("stream.Read("))
        self.assertIn("return new byte[0];", drain)

    def test_limits_match_validator(self) -> None:
        from co.probe.comprobe_http import FORBIDDEN_HEADERS, HEADER_MAX, MAX_MAX, TIMEOUT_MAX

        text = _source("ProbeHttp.cs")
        self.assertIn("const int MaxSeconds = %d;" % TIMEOUT_MAX, text)
        self.assertIn("const int MaxMax = %d;" % MAX_MAX, text)
        self.assertIn("const int HeaderCap = %d;" % HEADER_MAX, text)
        block = text[text.index("static readonly string[] Forbidden"):text.index("// 看门狗的秒数")]
        names = {part.strip(' "') for part in block.split("{", 1)[1].split("}", 1)[0].replace("\n", " ").split(",")}
        self.assertEqual(names, set(FORBIDDEN_HEADERS))
        self.assertIn("DefaultSeconds = 60;", text)


if __name__ == "__main__":
    unittest.main()
