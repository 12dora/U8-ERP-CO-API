# net.* 步骤（反射调用 U8 自己的 .NET 组件）的脚本校验、写步骤判定、单步超时和输出擦除。不连接服务器。
from __future__ import annotations

import unittest
from pathlib import Path

from co.e2e.tests import support
from co.probe.comprobe import script_writes, validate_script

_HERE = Path(__file__).resolve().parents[1]
_SRC = _HERE / "comprobe"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _ok(*steps: dict) -> list[dict]:
    return validate_script({"steps": list(steps)})


def _source(name: str) -> str:
    return (_SRC / name).read_text(encoding="utf-8-sig")


_LOAD = {"op": "net.load", "dir": "LZW", "assembly": "UFIDA.U8.GL.Rules", "var": "rules"}
_NEW = {"op": "net.new", "assembly": "$rules", "type": "UFIDA.U8.GL.Rules.BalanceRule", "var": "br"}


class NetScriptTests(unittest.TestCase):
    def test_read_script(self) -> None:
        steps = _ok(
            {"op": "login", "sub": "GL"},
            {"op": "net.context"},
            _LOAD,
            {"op": "net.methods", "assembly": "$rules", "type": "UFIDA.U8.GL.Rules.BalanceRule", "name": "GetHdSyTrialData"},
            {"op": "net.get", "target": "$br", "prop": "Count", "max": 5},
        )
        self.assertEqual(len(steps), 5)
        self.assertFalse(script_writes(steps))

    def test_write_ops(self) -> None:
        call = {"op": "net.call", "target": "$br", "method": "GetHdSyTrialData",
                "args": ["11", {"strings": ["1001"]}, {"bool": False}], "var": "t"}
        for step in (_NEW, call, {"op": "net.set", "target": "$br", "prop": "X", "value": 1}):
            with self.subTest(op=step["op"]):
                self.assertTrue(script_writes(_ok(step)))
        for step in ({"op": "net.context"}, _LOAD, {"op": "net.get", "target": "$br", "prop": "X"}):
            with self.subTest(op=step["op"]):
                self.assertFalse(script_writes(_ok(step)))

    def test_load_dir_and_name(self) -> None:
        for bad in ({"dir": "..\\LZW"}, {"dir": "Windows"}, {"dir": ""}, {"assembly": "..\\x"},
                    {"assembly": "a/b"}, {"assembly": "$rules"}, {"var": "1x"}):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                _ok({**_LOAD, **bad})
        for need in ("dir", "assembly", "var"):
            step = dict(_LOAD)
            del step[need]
            with self.subTest(need=need), self.assertRaises(ValueError):
                _ok(step)

    def test_target_or_static(self) -> None:
        _ok({"op": "net.call", "assembly": "$rules", "type": "UFIDA.U8.GL.Rules.Util+Inner", "method": "M"})
        bad = [
            {"op": "net.call", "method": "M"},
            {"op": "net.call", "target": "$br", "assembly": "$rules", "type": "T", "method": "M"},
            {"op": "net.call", "assembly": "$rules", "method": "M"},
            {"op": "net.call", "type": "T", "method": "M"},
            {"op": "net.call", "assembly": "rules", "type": "T", "method": "M"},
            {"op": "net.call", "target": "br", "method": "M"},
            {"op": "net.call", "target": "$__secret", "method": "M"},
            {"op": "net.call", "assembly": "$rules", "type": "T;drop", "method": "M"},
            {"op": "net.new", "target": "$br", "type": "T", "var": "x"},
            {"op": "net.new", "assembly": "$rules", "type": "T"},
        ]
        for step in bad:
            with self.subTest(step=step), self.assertRaises(ValueError):
                _ok(step)

    def test_arg_encodings(self) -> None:
        args = [
            "11", "$codes", 3, 1.5, True, None,
            {"int": 2026}, {"short": 1}, {"bool": True}, {"date": "2026-11-29"},
            {"strings": ["1001", "1002"]}, {"string[]": []},
            {"dict": {"bAllowUnCheckOther": True, "iMoneyDecDgt": 2, "cName": "x", "fRate": 0.5}},
            {"null": "UFIDA.U8.GL.Dto.VoucherDto"},
        ]
        _ok({"op": "net.call", "target": "$br", "method": "M", "args": args, "byref": [1, 13]})
        bad = [
            {"strings": ["a", 1]}, {"strings": "a"}, {"string[]": [None]}, {"dict": {"k": None}},
            {"dict": {"k": [1]}}, {"dict": []}, {"null": 3}, {"null": "a b"}, {"int": 1.5}, {"int": True},
            {"date": "2026/11/29"}, {"list": []}, {"int": 1, "short": 1}, [1], "$__secret", "$1x",
        ]
        for arg in bad:
            with self.subTest(arg=arg), self.assertRaises(ValueError):
                _ok({"op": "net.call", "target": "$br", "method": "M", "args": [arg]})
        with self.assertRaises(ValueError):
            _ok({"op": "net.set", "target": "$br", "prop": "X", "value": {"strings": [1]}})

    def test_byref_tolerate_max(self) -> None:
        call = {"op": "net.call", "target": "$vr", "method": "Save", "args": ["$dto", ""], "byref": [1], "tolerate": True}
        _ok(call)
        for bad in ({"byref": [2]}, {"byref": [-1]}, {"byref": 1}, {"tolerate": 1}, {"max": 0}, {"max": 201},
                    {"iface": "_X"}, {"dispatch_null": [0]}, {"extra": 1}):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                _ok({**call, **bad})

    def test_get_refuses_secret_members(self) -> None:
        for prop in ("ConnString4Dn", "ConnectionString", "cPwd", "Password"):
            with self.subTest(prop=prop), self.assertRaises(ValueError):
                _ok({"op": "net.get", "target": "$ud", "prop": prop})
        _ok({"op": "net.get", "target": "$ud", "prop": "UserName"})

    def test_context_fields(self) -> None:
        _ok({"op": "net.context", "fields": {"cSubID": "GL", "iYear": "2026"}})
        for bad in ({"ConnString4Dn": "x"}, {"connstring4dn": "x"}, {"cPwd": "x"}, {"Password": "x"},
                    {"cSubID": 1}, {"a-b": "x"}, ["cSubID"]):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                _ok({"op": "net.context", "fields": bad})

    def test_timeout(self) -> None:
        for op in ({"op": "call", "target": "$co", "method": "X"}, {"op": "net.call", "target": "$br", "method": "X"},
                   {"op": "net.context"}):
            _ok({**op, "timeout_s": 900})
            _ok({**op, "timeout_s": 1})
            for bad in (0, 901, "300", True, 1.5):
                with self.subTest(op=op["op"], bad=bad), self.assertRaises(ValueError):
                    _ok({**op, "timeout_s": bad})
        with self.assertRaises(ValueError):
            _ok({"op": "get", "target": "$co", "prop": "X", "timeout_s": 10})


class AmendmentScriptTests(unittest.TestCase):
    def test_dict_steps(self) -> None:
        steps = _ok(
            {"op": "dict.new", "var": "h"},
            {"op": "dict.new", "var": "sd", "kind": "scripting"},
            {"op": "dict.set", "dict": "$h", "key": "cCode", "value": {"strings": ["a"]}},
            {"op": "dict.set", "dict": "$h", "key": {"int": 1}, "value": "$sysconn"},
            {"op": "dict.get", "dict": "$h", "key": "cCode", "var": "v"},
            {"op": "dict.rows", "dict": "$h", "max": 5},
        )
        self.assertFalse(script_writes(steps))
        bad = [
            {"op": "dict.new", "var": "h", "kind": "map"},
            {"op": "dict.new"},
            {"op": "dict.set", "dict": "$h", "key": "k"},
            {"op": "dict.set", "dict": "h", "key": "k", "value": 1},
            {"op": "dict.set", "dict": "$h", "key": None, "value": 1},
            {"op": "dict.set", "dict": "$h", "key": {"null": "String"}, "value": 1},
            {"op": "dict.set", "dict": "$h", "key": "k", "value": "$__secret"},
            {"op": "dict.set", "dict": "$h", "key": "k", "value": "$__connstr"},
            {"op": "dict.get", "dict": "$__connstr", "key": "k"},
            {"op": "dict.rows", "dict": "$h", "max": 0},
        ]
        for step in bad:
            with self.subTest(step=step), self.assertRaises(ValueError):
                _ok(step)

    def test_sql_var_and_vars(self) -> None:
        _ok({"op": "sql", "query": "select top 1 id, cCode from T", "var": "row", "vars": {"vid": "id", "code": "cCode"}})
        for bad in ({"var": "1x"}, {"vars": {}}, {"vars": ["id"]}, {"vars": {"1x": "id"}}, {"vars": {"v": 1}},
                    {"vars": {"v": ""}}):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                _ok({"op": "sql", "query": "select 1 as id", **bad})

    def test_connstr_only_in_calls(self) -> None:
        _ok({"op": "call", "target": "$co", "method": "Init", "args": ["$__connstr"]})
        _ok({"op": "net.call", "target": "$br", "method": "Init", "args": ["$__connstr", "$sysconn"]})
        bad = [
            {"op": "net.new", "assembly": "$rules", "type": "T", "var": "x", "args": ["$__connstr"]},
            {"op": "net.set", "target": "$br", "prop": "X", "value": "$__connstr"},
            {"op": "set", "target": "$co", "prop": "X", "value": "$__connstr"},
            {"op": "sql", "query": "select ?", "params": ["$__connstr"]},
            {"op": "call", "target": "$__connstr", "method": "X"},
            {"op": "net.call", "target": "$br", "method": "X", "args": [["$__connstr"]]},
        ]
        for step in bad:
            with self.subTest(step=step), self.assertRaises(ValueError):
                _ok(step)


class NetSourceTests(unittest.TestCase):
    """C# 侧没有离线测试工程：这里核对源码里和脚本校验必须一致的约定。"""

    def test_ops_known_and_dispatched(self) -> None:
        parse = _source("ProbeParse.cs")
        net = _source("ProbeNet.cs")
        for op in ("net.context", "net.load", "net.new", "net.call", "net.get", "net.set", "net.methods"):
            with self.subTest(op=op):
                self.assertIn('"' + op + '"', parse)
                self.assertIn('"' + op + '"', net)
                self.assertIn('"' + op + '"', _source("ProbeWatch.cs"))
        self.assertIn("ProbeNet.Exec(run, step)", _source("ProbeMain.cs"))
        self.assertIn("ProbeWatch.Seconds(step)", parse)

    def test_load_dirs_match(self) -> None:
        from co.probe.comprobe_net import NET_DIRS

        ctx = _source("ProbeNetCtx.cs")
        line = next(item for item in ctx.splitlines() if "LoadDirs = new string[]" in item)
        self.assertEqual(tuple(part.strip(' "') for part in line.split("{")[1].split("}")[0].split(",")), NET_DIRS)
        self.assertIn('"LZW", "LServer", "Framework", "U8Framework", "Interop", ""', ctx)

    def test_redaction_and_secret_rules(self) -> None:
        secret = _source("ProbeSecret.cs")
        self.assertIn(r'(?i)(password|pwd|user\s+id)\s*=', secret)
        self.assertIn("StringComparison.OrdinalIgnoreCase", secret)
        self.assertIn("RegexOptions.IgnoreCase", secret)
        # 只有一份规则：别的文件不再各自写正则或整串比对。
        for name in ("ProbeOut.cs", "ProbeNetOut.cs"):
            text = _source(name)
            self.assertNotIn("password|pwd", text, name)
            self.assertNotIn("HasHidden", text, name)
        out = _source("ProbeNetOut.cs")
        self.assertIn('"\\"***\\""', out)
        self.assertIn("Append(Text(Convert.ToString(entry.Key", out)
        ctx = _source("ProbeNetCtx.cs")
        # 连接串只写进 UserData：不进变量表、不进输出。
        self.assertNotIn("run.Put", ctx)
        self.assertNotIn("ConnText)", ctx.replace("SqlText(run.ConnText)", ""))
        self.assertIn('lower.Contains("conn")', ctx)

    def test_hidden_strings(self) -> None:
        # 口令、登录连接串、UFSystem 连接串和 ConnString4Dn 都登记为不能输出的整串。
        run = _source("ProbeRun.cs")
        self.assertIn("ProbeSecret.Hide(secret)", run)
        # 连接串连同其中拆出的数据库口令一起登记。
        self.assertIn("ProbeSecret.HideConn(raw)", _source("ProbeLogin.cs"))
        self.assertIn("ProbeSecret.HideConn(text)", _source("ProbeDict.cs"))
        self.assertIn("ProbeSecret.HideConn(conn)", _source("ProbeNetCtx.cs"))
        self.assertIn('"Password", "Pwd"', _source("ProbeSecret.cs"))
        self.assertIn("ProbeSecret.IsSecret(text)", _source("ProbeNetOut.cs"))
        out = _source("ProbeOut.cs")
        self.assertIn('ProbeSecret.IsSecret((string)value) ? "***"', out)
        self.assertIn('ProbeSecret.IsSecret(text) ? "***"', out)
        self.assertIn("ProbeSecret.Replace(", out)
        # 口令、连接串不进变量表（Put 是唯一入口）。
        put = run[run.index("public void Put("):run.index("public object NeedRef(")]
        self.assertIn("ProbeSecret.IsSecret(text)", put)
        self.assertIn("secret_refused", put)
        net = _source("ProbeNet.cs")
        self.assertIn('name == "UserData"', net)
        self.assertIn("ProbeNetCtx.Secretish(name)", net)
        self.assertLess(net.index("GuardRead(target, name)"), net.index("ProbeNetMember.Read(target, member)"))
        scrub = _source("ProbeHost.cs")
        self.assertIn('(?:\\"[^\\"]*\\"|', scrub)
        call = _source("ProbeCall.cs")
        self.assertIn('ConnRef = "$__connstr"', call)
        self.assertNotIn("run.Put(", call[call.index("if (text == ConnRef)"):call.index("if (text == ConnRef)") + 200])
        self.assertIn("ProbeDict.Exec(run, step)", _source("ProbeMain.cs"))
        for op in ("dict.new", "dict.set", "dict.get", "dict.rows"):
            self.assertIn('"' + op + '"', _source("ProbeParse.cs"))
        self.assertIn("查询没有返回行", _source("ProbeSql.cs"))

    def test_watch_single_final_line(self) -> None:
        # 主线程每次输出前认领本步；看门狗判超时后主线程不再输出、不再返回，最后一行只来自看门狗。
        watch = _source("ProbeWatch.cs")
        claim = watch[watch.index("public static void Claim()"):watch.index("static void Loop()")]
        self.assertIn("Thread.Sleep(Timeout.Infinite)", claim)
        self.assertIn("_armed = false;\n                _fired = true;", watch)
        out = _source("ProbeOut.cs")
        self.assertIn("ProbeWatch.Claim();", out)
        self.assertEqual(out.count("Console.WriteLine("), 1)
        self.assertIn("Claim();", watch[watch.index("public static void Disarm()"):])

    def test_overloads_and_conversions(self) -> None:
        args = _source("ProbeNetArgs.cs")
        self.assertIn("RefsFit(ps, refs)", args)
        self.assertIn("!(entry.Key is string)", args)
        self.assertIn("value is double || value is float", args)
        net = _source("ProbeNet.cs")
        self.assertNotIn("CheckRefs", net)
        self.assertIn("if (raw.Length == 0 && type.IsValueType)", net)

    def test_timeout_exit(self) -> None:
        watch = _source("ProbeWatch.cs")
        self.assertIn("public const int ExitCode = 3;", watch)
        self.assertIn("Environment.Exit(ExitCode)", watch)
        self.assertIn("DefaultSeconds = 300", watch)
        self.assertIn("MaxSeconds = 900", watch)
        main = _source("ProbeMain.cs")
        self.assertLess(main.index("ProbeWatch.Arm("), main.index("Dispatch(run, step)"))
        self.assertIn("ProbeWatch.Disarm()", main)

    def test_new_files_stay_small(self) -> None:
        for path in sorted(_SRC.glob("ProbeNet*.cs")) + [_SRC / n for n in ("ProbeWatch.cs", "ProbeDict.cs", "ProbeSecret.cs")]:
            with self.subTest(path=path.name):
                text = path.read_text(encoding="utf-8-sig")
                self.assertLessEqual(len(text.splitlines()), 500)
                for banned in ('$"', "?.", "nameof(", "out var "):
                    self.assertNotIn(banned, text)


if __name__ == "__main__":
    unittest.main()
