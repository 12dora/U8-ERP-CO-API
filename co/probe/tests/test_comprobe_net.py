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

    def test_context_var(self) -> None:
        _ok({"op": "net.context", "var": "ud"},
            {"op": "call", "target": "$proxy", "method": "LoginEx", "args": ["$tok", "$task", "$ud", "$sub"]})
        with self.assertRaises(ValueError):
            _ok({"op": "net.context", "var": "1x"})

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
        self.assertIn("Append(Key(entry.Key))", out)
        ctx = _source("ProbeNetCtx.cs")
        # 连接串字符串只写进 UserData 的字段，从不进变量表或输出；UserData 对象本身经 ProbeOut.Keep 存成不透明句柄（var 可选）。
        self.assertNotIn("run.Put", ctx)
        self.assertNotIn("ConnText)", ctx.replace("SqlText(run.ConnText)", ""))
        self.assertIn("ProbeOut.Keep(run, step, data, line)", ctx)
        # 口令类成员名的判断只有一份，在 ProbeGuard；ProbeNetCtx 只调用它。
        self.assertIn("ProbeGuard.Secretish(name)", ctx)
        guard = _source("ProbeGuard.cs")
        for word in ("conn", "pwd", "password", "ufdbname", "secret", "credential"):
            self.assertIn('"' + word + '"', guard)
        self.assertNotIn('"token"', guard[guard.index("SecretWords"):guard.index("BlockedSpaces")])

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
        self.assertIn("HoldsSecret(value)", put)
        self.assertIn("secret_refused", put)
        # 字符数组、数组 / 列表 / 字典里的口令字符串同样不进变量表。
        self.assertIn("char[] chars = value as char[];", run)
        self.assertIn("AnySecret(map.Keys, depth, ref budget) || AnySecret(map.Values, depth, ref budget)", run)
        net = _source("ProbeNet.cs")
        member = net[net.index("static void Member("):]
        self.assertLess(member.index("ProbeGuard.Member(name)"), member.index("ProbeNetMember.Read(target, member)"))
        scrub = _source("ProbeHost.cs")
        self.assertIn('(?:\\"[^\\"]*\\"|', scrub)
        call = _source("ProbeCall.cs")
        self.assertIn('ConnRef = "$__connstr"', call)
        self.assertNotIn("run.Put(", call[call.index("if (text == ConnRef)"):call.index("if (text == ConnRef)") + 200])
        self.assertIn("ProbeDict.Exec(run, step)", _source("ProbeMain.cs"))
        for op in ("dict.new", "dict.set", "dict.get", "dict.rows"):
            self.assertIn('"' + op + '"', _source("ProbeParse.cs"))
        self.assertIn("查询没有返回行", _source("ProbeSql.cs"))

    def test_opaque_handles(self) -> None:
        # 带密对象可进变量表、可当参数传，输出只给类型名；字符串照旧拒绝存。
        guard = _source("ProbeGuard.cs")
        self.assertIn("public static bool IsOpaque(object value)", guard)
        self.assertIn('"UFSoft.U8.Framework.LoginContext.UserData"', guard)
        self.assertIn("value is IConvertible", guard[guard.index("IsOpaque(object value)"):])
        self.assertIn('\\"opaque\\":true', _source("ProbeNetOut.cs"))
        self.assertIn('\\"opaque\\":true', _source("ProbeOut.cs"))
        self.assertIn("ProbeOut.Keep(run, step, data, line)", _source("ProbeNetCtx.cs"))
        # 只剩一份规则：ProbeSecret 只管字符串，成员和目标规则只在 ProbeGuard。
        for name in sorted(p.name for p in _SRC.glob("*.cs")):
            text = _source(name)
            with self.subTest(name=name):
                self.assertNotIn("RefuseMember", text)
                self.assertNotIn("ProbeSecret.IsOpaque", text)
                self.assertNotIn("GuardRead", text)

    def test_opaque_never_a_target(self) -> None:
        # CR-E P0-1 / P0-2 / P1-1：每条调用路径在调用前都按 ProbeGuard 查目标和成员名（静态调用、非带密对象同样查名字）。
        net = _source("ProbeNet.cs")
        call = net[net.index("static void Call("):net.index("static void Member(")]
        self.assertLess(call.index("ProbeGuard.Target(target.Obj, target.Type)"), call.index(".Invoke("))
        self.assertLess(call.index("ProbeGuard.Method(method)"), call.index(".Invoke("))
        self.assertLess(call.index("ProbeGuard.Args(picked.Method.DeclaringType, picked.Args)"), call.index(".Invoke("))
        self.assertNotIn("IsOpaque(target.Obj)", call)
        self.assertIn("ProbeGuard.MarkAll(ret, picked.Args, refs)", call)
        new = net[net.index("static void New("):net.index("static void Call(")]
        self.assertLess(new.index("ProbeGuard.Target(null, type)"), new.index(".Invoke("))
        self.assertLess(new.index("ProbeGuard.Args(type, raw)"), new.index(".Invoke("))
        member = net[net.index("static void Member("):]
        self.assertLess(member.index("ProbeGuard.Target(target.Obj, target.Type)"), member.index("Find(target, name)"))
        self.assertIn("ProbeGuard.Args(target.Type, new object[] { value0 })", member)
        com = _source("ProbeCall.cs")
        for fn, use in (("static void Call(", "Guard(target, method, true, bound.Args);"),
                        ("static void Get(", "Guard(target, prop, false, null);"),
                        ("static void Set(", "Guard(target, prop, false, new object[] { value });")):
            body = com[com.index(fn):]
            body = body[:body.index("\n        }\n")]
            with self.subTest(fn=fn):
                self.assertIn(use, body)
                self.assertLess(body.index(use), body.index("Com" if fn != "static void Call(" else "Invoke("))
        guard = com[com.index("static void Guard("):]
        self.assertIn("ProbeGuard.Method(member);", guard[:500])
        self.assertIn("ProbeGuard.Member(member);", guard[:600])
        self.assertIn("ProbeGuard.Target(target, target.GetType());", guard[:900])

    def test_service_objects_not_opaque(self) -> None:
        # 实测（w3-1-15 等）：BalanceRule 这类服务对象（基类里有私有连接字段、公共方法）必须能当目标。
        # 带密只看点名类型和公共字段、属性：类型扫描不带 NonPublic，不看方法；实例扫描只看公共字段和公共引用类型属性。
        guard = _source("ProbeGuard.cs")
        scan = guard[guard.index("static bool TypeHit("):guard.index("static bool Blocked(")]
        self.assertNotIn("NonPublic", guard)
        self.assertNotIn("MethodInfo", scan)
        self.assertIn("PropertyInfo p = m as PropertyInfo;", scan)
        self.assertIn("FieldInfo f = m as FieldInfo;", scan)
        self.assertIn("BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy", guard)
        values = scan[scan.index("static bool SecretValues("):]
        self.assertIn("GetFields(BindingFlags.Public | BindingFlags.Instance)", values)
        # 公共引用类型属性都看（CR-F P1-3：属性里装着带密对象也算），值类型跳过。
        self.assertIn("!p.PropertyType.IsValueType", values)
        self.assertIn('{ "UFSoft.U8.Framework.LoginContext.UserData" }', guard)

    def test_secret_names_by_word(self) -> None:
        # 实测 w3-1-15：VoucherDetailDto 的 cBankReconNo（Recon 里有 conn）把整个 DTO 误判成带密。按词判断后不算。
        from co.probe.comprobe_net import _secretish, _words

        self.assertEqual(_words("cBankReconNo"), ["c", "bank", "recon", "no"])
        self.assertEqual(_words("ConnString4Dn"), ["conn", "string", "dn"])
        for name in ("cBankReconNo", "iReconcile", "bconnected_flag", "cCode", "UserName", "cdigest", "userToken"):
            with self.subTest(name=name):
                self.assertFalse(_secretish(name))
        for name in ("ConnString4Dn", "ConnectionString", "DbConnection", "cPwd", "u8_pwd", "Password", "dbpassword",
                     "UfDbName", "connstring4dn", "cSecret", "Credential", "PASSWORD"):
            with self.subTest(name=name):
                self.assertTrue(_secretish(name))
        _ok({"op": "net.set", "target": "$r0", "prop": "cBankReconNo", "value": "x"},
            {"op": "net.get", "target": "$r0", "prop": "cBankReconNo"})
        guard = _source("ProbeGuard.cs")
        self.assertIn('{ "conn", "pwd", "passw", "secret", "credential" }', guard)
        self.assertIn('{ "ufdbname", "connstr", "connectionstring", "password", "passwd" }', guard)
        self.assertIn("word.StartsWith(SecretWords[i], StringComparison.Ordinal)", guard)

    def test_opacity_ignores_short_hidden_substrings(self) -> None:
        # 判带密不按短口令做子串匹配：整值相等，或登记串至少 8 个字符才按包含算；输出擦除仍按 IsSecret（任意长度、子串）。
        secret = _source("ProbeSecret.cs")
        value = secret[secret.index("public static bool IsSecretValue("):secret.index("public static bool IsSecret(")]
        self.assertIn("const int MinInside = 8;", secret)
        self.assertIn("item.Length >= MinInside", value)
        self.assertIn("string.Equals(text, item, StringComparison.OrdinalIgnoreCase)", value)
        guard = _source("ProbeGuard.cs")
        self.assertIn("ProbeSecret.IsSecretValue(text)", guard)
        self.assertNotIn("ProbeSecret.IsSecret(text)", guard)

    def test_crf_nested_containers(self) -> None:
        # CR-F P1-1：多层嵌套的数组、列表、字典也要看（带密句柄与口令字符串），有层数和项数上限。
        guard = _source("ProbeGuard.cs")
        self.assertIn("const int MaxDepth = 4;", guard)
        holds = guard[guard.index("static bool Holds("):guard.index("// 类型级")]
        self.assertIn("Holds(item, depth + 1, ref budget)", holds)
        self.assertIn("if (depth >= MaxDepth)\n            {\n                return true;", holds)
        self.assertIn("if (--budget < 0 || IsOpaque(value))", holds)
        run = _source("ProbeRun.cs")
        self.assertIn("SecretIn(item, depth + 1, ref budget)", run)
        self.assertIn("depth >= 4", run)

    def test_crf_dom_paths(self) -> None:
        # CR-F P1-2：dom.set 不收带密句柄、不 ToString 非标量；dom.xml 输出经 ProbeSecret 擦除。
        rows = _source("ProbeRows.cs")
        scalar = rows[rows.index("static string ScalarText("):rows.index("static string ColsOf(")]
        self.assertLess(scalar.index("ProbeGuard.IsOpaque(value)"), scalar.index("Nums.Invariant(value)"))
        self.assertIn("!(value is IConvertible)", scalar)
        dom = _source("ProbeDom.cs")
        xml = dom[dom.index("static void Xml("):dom.index("static void Keep(")]
        self.assertIn("ProbeSecret.Replace(xml)", xml)
        self.assertIn('ProbeSecret.IsSecret(xml) ? "***"', xml)

    def test_crf_taint(self) -> None:
        # CR-F P1-3：net.new 的带密参数、带密参数调用的 byref 写回、net.set / set 写进带密句柄，都让结果或目标带密；
        # 公共非字符串属性装着带密对象、或成员声明类型是点名类型，也算带密。
        net = _source("ProbeNet.cs")
        new = net[net.index("static void New("):net.index("static void Call(")]
        self.assertLess(new.index("ProbeGuard.Mark(obj)"), new.index("ProbeOut.Keep(run, step, obj, line)"))
        call = net[net.index("static void Call("):net.index("static void Member(")]
        self.assertLess(call.index("ProbeGuard.MarkAll(ret, picked.Args, refs)"), call.index("WriteBack(run"))
        member = net[net.index("static void Member("):]
        self.assertIn("ProbeGuard.Mark(target.Obj)", member)
        com = _source("ProbeCall.cs")
        ccall = com[com.index("static void Call("):com.index("static void Guard(")]
        self.assertLess(ccall.index("ProbeGuard.MarkAll(ret, bound.Args, refs)"), ccall.index("WriteBack(run"))
        self.assertIn("ProbeGuard.Mark(target)", com[com.index("static void Set("):])
        guard = _source("ProbeGuard.cs")
        self.assertIn("Mark(args[refs[i]])", guard)
        self.assertIn("!p.PropertyType.IsValueType", guard)
        self.assertIn("Array.IndexOf(OpaqueTypes, declared.FullName) >= 0", guard)

    def test_crf_map_and_names(self) -> None:
        # CR-F P2-1：NetOut.Map 里键名像口令的值输出 ***；P2-2：访问器前缀不分大小写，缩写处断词。
        out = _source("ProbeNetOut.cs")
        self.assertIn('hidden ? "\\"***\\"" : Item(entry.Value, 1)', out)
        from co.probe.comprobe_net import _secretish, _words

        self.assertEqual(_words("DBConn"), ["db", "conn"])
        self.assertEqual(_words("UFPwd"), ["uf", "pwd"])
        self.assertEqual(_words("cBankReconNo"), ["c", "bank", "recon", "no"])
        for name in ("DBConn", "SQLConn", "UFPwd", "DBPwd", "XMLConn"):
            with self.subTest(name=name):
                self.assertTrue(_secretish(name))
        for method in ("GET_Password", "Get_UfDbName", "SET_ConnString4Dn"):
            with self.subTest(method=method), self.assertRaises(ValueError):
                _ok({"op": "call", "target": "$login", "method": method})
        guard = _source("ProbeGuard.cs")
        self.assertIn('text.StartsWith("get_", StringComparison.OrdinalIgnoreCase)', guard)
        self.assertIn("static bool Acronym(string name, int i)", guard)

    def test_guard_complexity_split(self) -> None:
        guard = _source("ProbeGuard.cs")
        blocked = guard[guard.index("static bool Blocked("):guard.index("static bool BlockedKind(")]
        self.assertIn("BlockedKind(type) || BlockedSpace(", blocked)

    def test_reflection_and_serializers_blocked(self) -> None:
        guard = _source("ProbeGuard.cs")
        for space in ("System.Reflection", "System.Runtime.Serialization", "System.Xml.Serialization",
                      "System.Runtime.InteropServices"):
            self.assertIn('"' + space + '"', guard)
        # 只序列化公共成员的 JSON 序列化器可以当目标（U8 客户端保存凭证用 Newtonsoft）；带密参数由框架参数规则挡住。
        spaces = guard[guard.index("BlockedSpaces = new string[]"):guard.index("};", guard.index("BlockedSpaces = new string[]"))]
        self.assertNotIn('"Newtonsoft.Json"', spaces)
        self.assertIn('name.StartsWith("Newtonsoft.", StringComparison.Ordinal)', guard)
        for kind in ("typeof(MemberInfo)", "typeof(Assembly)", "typeof(Delegate)", "typeof(Activator)", "typeof(Marshal)"):
            self.assertIn(kind, guard)
        self.assertIn('name == "mscorlib"', guard)

    def test_opaque_dicts_and_keys(self) -> None:
        # CR-E P0-3 / P1-2 / P2-1：带密字典不能 get / set / rows；键名像口令的项不输出；带密句柄不调 ToString。
        d = _source("ProbeDict.cs")
        exec_body = d[d.index("public static void Exec("):d.index("static void New(")]
        self.assertLess(exec_body.index("ProbeGuard.IsOpaque(dict)"), exec_body.index('op == "dict.set"'))
        self.assertIn("ProbeGuard.Member((string)key)", d)
        self.assertIn("KeyText(key)", d)
        self.assertNotIn("Convert.ToString(key))", d)
        self.assertIn("ProbeGuard.Secretish((string)keys[i])", d)
        out = _source("ProbeNetOut.cs")
        key = out[out.index("string Key(object key)"):]
        self.assertLess(key.index("ProbeGuard.IsOpaque(key)"), key.index("Convert.ToString"))

    def test_python_refuses_secret_members(self) -> None:
        for step in ({"op": "net.call", "target": "$x", "method": "get_ConnectionString"},
                     {"op": "net.call", "assembly": "$a", "type": "T", "method": "get_UfDbName"},
                     {"op": "call", "target": "$login", "method": "set_Password", "args": ["x"]},
                     {"op": "get", "target": "$login", "prop": "UfDbName"},
                     {"op": "set", "target": "$x", "prop": "cSecret", "value": "a"},
                     {"op": "net.set", "target": "$x", "prop": "Credential", "value": "a"}):
            with self.subTest(step=step), self.assertRaises(ValueError):
                _ok(step)
        _ok({"op": "call", "target": "$proxy", "method": "LoginEx", "args": ["$userToken"]})
        # 普通方法名里带 conn 不算（只拦属性和访问器）。
        _ok({"op": "net.call", "target": "$dao", "method": "CreateConnection"},
            {"op": "call", "target": "$co", "method": "GetConnectionInfo"})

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
        for path in sorted(_SRC.glob("ProbeNet*.cs")) + [_SRC / n for n in ("ProbeWatch.cs", "ProbeDict.cs", "ProbeSecret.cs", "ProbeGuard.cs")]:
            with self.subTest(path=path.name):
                text = path.read_text(encoding="utf-8-sig")
                self.assertLessEqual(len(text.splitlines()), 500)
                for banned in ('$"', "?.", "nameof(", "out var "):
                    self.assertNotIn(banned, text)


if __name__ == "__main__":
    unittest.main()
