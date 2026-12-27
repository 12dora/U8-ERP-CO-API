"""桥依赖的 U8 组件、程序集、服务和 EAI 文件都要在兼容性自检的监控清单里（SigTable*.cs、CompatAssemblies.cs）。

静态扫描 co/bridge/{src,private}：新增一个依赖而没有登记时这里失败。不创建 COM 对象的目标类型无法静态得知，成员按名字核对
（某个 SigTable 行里有同名成员即可）。SQL 对象的覆盖见 test_gen_compat_refs.py。
"""

from __future__ import annotations

import importlib.util
import re
import sys
import unittest
from fnmatch import fnmatchcase
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
from compat_cs import call_args, constants, group, tokens  # noqa: E402
from compat_registries import Rule, names  # noqa: E402

_SPEC = importlib.util.spec_from_file_location("gen_compat_refs", SCRIPTS / "gen-compat-refs.py")
assert _SPEC is not None and _SPEC.loader is not None
gen = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(gen)

TOKS = {path.name: tokens(path.read_text(encoding="utf-8-sig")) for path in gen.cs_sources(gen.BRIDGE)}
CONSTS: dict[str, dict[str, str]] = {}
QUALIFIED: dict[str, str] = {}  # "类.常量名" 的值
for _ in range(2):  # 第二遍解开引用别的类常量的常量
    for _name, _toks in TOKS.items():
        CONSTS[_name] = constants(_toks, QUALIFIED)
        for _i, _tok in enumerate(_toks[:-1]):
            if _tok[1] == "class":
                QUALIFIED.update({_toks[_i + 1][1] + "." + key: value for key, value in CONSTS[_name].items()})


def resolve(file_name: str, expr: list) -> str | None:
    """一个实参表达式的常量值：字符串、本文件常量名或 类.常量名；其他表达式返回 None。"""
    words = [tok[1] for tok in expr]
    if len(expr) == 1:
        return words[0] if expr[0][0] == "s" else CONSTS[file_name].get(words[0])
    if len(expr) == 3 and words[1] == ".":
        return QUALIFIED.get(words[0] + "." + words[2])
    return None


def text_of(expr: list) -> str:
    return "".join(tok[1] for tok in expr)


def literals(file_name: str) -> set[str]:
    return {tok[1] for tok in TOKS[file_name] if tok[0] == "s"}


def static_calls(toks: list, owner: str, method: str) -> list[list[list]]:
    """每一处 owner.method(…) 的实参。"""
    found = []
    for i in range(len(toks) - 3):
        if [t[1] for t in toks[i:i + 4]] == [owner, ".", method, "("]:
            found.append(group(toks, i + 3)[0])
    return found


def sigtable_rows() -> list[tuple[str, list, list]]:
    """SigTable*.cs 里每一行的（文件, ProgID 表达式, 成员表达式）。"""
    rows = []
    for name, toks in TOKS.items():
        if not name.startswith("SigTable"):
            continue
        for args in call_args(toks, "Need") + call_args(toks, "NeedRow"):
            if len(args) == 5 and args[2][0][1] != "string":
                rows.append((name, args[2], args[3]))
    return rows


def _sig_progids() -> set[str]:
    found = set()
    for name, progid, _ in sigtable_rows():
        value = resolve(name, progid)
        if value is not None:
            found.add(value)
    for name in TOKS:  # 按数组、参数传进行里的 ProgID
        if name.startswith("SigTable"):
            found |= {lit for lit in literals(name) if "." in lit and " " not in lit and not lit.startswith("/")}
    return {value.lower() for value in found}


SIG_PROGIDS = _sig_progids()
SIG_MEMBERS = {value for name, _, member in sigtable_rows() if (value := resolve(name, member))}

# ProgID 不是常量的创建点：（文件, 表达式）: 取值从哪里来。取值本身由 ProgID 字面量检查覆盖。
DYNAMIC_CREATE = {
    ("ArapAudit.cs", "progId"): "应收 / 应付二选一的 UFAPBO 常量",
    ("ArapCoBo.cs", "progId"): "按单据类型取 UFAPBO 常量",
    ("ArapExGainBill.cs", "progId"): "销售、采购回写组件常量",
    ("ArapZdEngine.cs", "progId"): "NeedCom 的字面量实参",
    ("ArcGl.cs", "progId"): "ArcCurrency / ArcSign 的 ProgID 常量",
    ("IaU8Close.cs", "progId"): "IaU8Close 的常量",
    ("IaU8Engine.cs", "progId"): "IaU8Engine 的常量",
    ("QmCo.cs", "spec.ProgId"): "QmSpec / QmOthSpec 登记的常量",
    ("QmRejCo.cs", "progId"): "QmRejSpec 登记的常量",
    ("UapEngine.cs", "c.Report.ClassName"): "报表组件由 U8 的报表目录决定，SigTableUap 只登记点名的几族",
    ("ComUtil.cs", "progId"): "创建方法本身",
}

# 形如 ProgID 但不是 COM 组件的字面量。
NOT_PROGID = {
    "AccInformationDao.SaveOptions": ".NET 类型名.方法名（提示文字）",
    "DataObjectReBuilder.MergeWithExclude": ".NET 类型名.方法名",
    "GlPostTx.VouchPostAll": "审计里的步骤名",
    "MOrder.Pack": "U8 API 实体名",
    "TargetProviderFactory.m_cstBFProvider": ".NET 字段",
    "ThreadDBConnInfo.DBConnectionType": ".NET 字段",
    "VoucherRule.FilingVoucher": ".NET 类型名.方法名",
    "U8PzInsert.Transact": "审计与预演里的步骤名",
    "UFQMCo.AddVoucher": "审计里的步骤名",
    "UFQMCo.DelVoucher": "审计里的步骤名",
}
_PROGID = re.compile(r"(?:[A-Z]\w{3,}|gl_report)\.[A-Za-z]\w+")
_FILE_NAME = re.compile(r".*\.(xml|dll|exe|json|txt|config|hex|lock|log)", re.I)


def progid_literals() -> dict[str, set[str]]:
    tables = {line.lower() for line in gen.OUT.read_text(encoding="ascii").split("\n")}
    found: dict[str, set[str]] = {}
    for name in TOKS:
        if name.startswith("SigTable"):
            continue
        for lit in literals(name) | set(CONSTS[name].values()):
            if _PROGID.fullmatch(lit) and not _FILE_NAME.fullmatch(lit) and lit.split(".")[0].lower() not in tables:
                found.setdefault(lit, set()).add(name)
    return found


class ProgIdTest(unittest.TestCase):
    def test_created_progids_have_rows(self) -> None:
        missing, dynamic = [], set()
        for name, toks in TOKS.items():
            for args in static_calls(toks, "ComUtil", "Create"):
                value = resolve(name, args[0])
                if value is None:
                    dynamic.add((name, text_of(args[0])))
                elif value.lower() not in SIG_PROGIDS:
                    missing.append(name + " " + value)
        self.assertEqual(missing, [], "创建的 ProgID 没有 SigTable 行")
        self.assertEqual(dynamic - set(DYNAMIC_CREATE), set(), "新的动态 ProgID：核对取值来源后记进 DYNAMIC_CREATE")
        self.assertEqual(set(DYNAMIC_CREATE) - dynamic - {("ComUtil.cs", "progId")}, set(), "DYNAMIC_CREATE 有过期项")

    def test_progid_literals_have_rows(self) -> None:
        found = progid_literals()
        missing = {lit: sorted(files) for lit, files in found.items()
                   if lit.lower() not in SIG_PROGIDS and lit not in NOT_PROGID}
        self.assertEqual(missing, {}, "ProgID 没有 SigTable 行（不是 COM 组件的记进 NOT_PROGID）")
        self.assertEqual(set(NOT_PROGID) - set(found), set(), "NOT_PROGID 有过期项")


# 成员所在对象没有 ProgID 或是系统组件（SigTable 只核对注册），按对象分组。
UNREGISTERED_MEMBERS = {
    "USERPVO 的分单字段集合（按 CLSID 建）": "VouchFormats",
    "ADO 的连接、命令、记录集、参数、字段、错误": """ActiveConnection Append BeginTrans Cancel Clear Close CommandText CommandTimeout
        CommitTrans ConnectionTimeout Count CreateParameter CursorLocation Description EOF Errors Execute Fields Item MoveNext
        Name NativeError NextRecordset Open Parameters RecordCount RollbackTrans SQLState State Type Value""",
    "MSXML 文档与节点": """appendChild async attributes baseName cloneNode createNode documentElement getAttribute item length
        loadXML nodeName ownerDocument parentNode removeAttribute removeChild selectNodes selectSingleNode setAttribute
        setProperty text xml""",
    "Scripting.Dictionary": "Keys Items Count Add",
    "U8 API 框架返回的扩展实体": "GetSubEntity NewItem Serialize SetValue",
    "U8 组件返回的对象：报表过滤条件项、制单公共对象、现金流量集合": "Key RangeInput varValue varValue2 WbTableName Save Count",
}
ALLOWED_MEMBERS = {word for words in UNREGISTERED_MEMBERS.values() for word in words.split()}

# 成员名不是常量的调用点（文件: 个数），名字由 MEMBER_SOURCES 取出核对。
DYNAMIC_MEMBER_SITES = {
    "ArapAudit.cs": 2, "ArapCoBo.cs": 1, "ArapExGainBill.cs": 1, "PuPrice.cs": 1, "PurchaseCo.cs": 1, "QmRejCo.cs": 1,
    "QmWfModify.cs": 1, "ReturnsApplyTran.cs": 2, "SoSave.cs": 1, "StockCallGen.cs": 2,
    "StockCallIn.cs": 2, "VoucherCloseRun.cs": 2, "WfLtm.cs": 2, "WfProxy.cs": 1,
}
# 这些名字经变量传到调用点：（文件通配, 取法）。
MEMBER_SOURCES = (
    Rule("ArapAuditSql.cs", "assigned", "Sign|CancelSign"),
    Rule("ArapCo.cs", "assigned", "method"),
    Rule("ArapCo.cs", "args", "Write", (2,)),
    Rule("ArapCo.cs", "args", "InTrans", (1,)),
    Rule("ArapExGainBill.cs", "args", "Write2", (2,)),
    Rule("PuPrice*.cs", "args", "Check", (2,)),
    Rule("PurchaseCo.cs", "assigned", "name"),
    Rule("QmRej*.cs", "args", "Run", (0,)),
    Rule("QmWfModify.cs", "args", "Call", (1,)),
    Rule("ReturnsApplyTran.cs", "args", "Run", (2,)),
    Rule("SoSave.cs", "args", "AskNo", (3,)),
    Rule("StockCall*.cs", "args", "AtOf", (0,)),
    Rule("StockCallGen.cs", "args", "DictPart", (1,)),
    Rule("VoucherCloseSpec.cs", "assigned", "ItemsCloseMethod|ItemsOpenMethod|WholeCloseMethod|WholeOpenMethod"),
    Rule("VoucherCloseRun.cs", "assigned", "method"),
    Rule("WfLtm.cs", "args", "Pi|Quiet", (1,)),
    Rule("WfProxy.cs", "args", "CallProxy", (1,)),
)


def member_exprs(name: str) -> list[list]:
    toks = TOKS[name]
    found = []
    for method in ("Call", "CallRef", "Get", "GetAt", "Set"):
        found += [args[1] for args in static_calls(toks, "ComUtil", method)]
    for method in ("Call", "Get", "Set"):
        found += [args[2] for args in static_calls(toks, "ComIface", method)]
    return found


class MemberTest(unittest.TestCase):
    def test_called_members_have_rows(self) -> None:
        missing, sites = set(), {}
        for name in TOKS:
            if fnmatchcase(name, "Com*.cs") and not name.startswith("Compat"):
                continue  # ComUtil、ComIface 本身
            for expr in member_exprs(name):
                value = resolve(name, expr)
                if value is None:
                    sites[name] = sites.get(name, 0) + 1
                elif value not in SIG_MEMBERS and value not in ALLOWED_MEMBERS:
                    missing.add(name + " " + value)
        self.assertEqual(missing, set(), "调用的成员没有 SigTable 行（系统组件和无 ProgID 的对象记进 UNREGISTERED_MEMBERS）")
        self.assertEqual(sites, DYNAMIC_MEMBER_SITES, "成员名是变量的调用点有变化：核对名字来源（MEMBER_SOURCES）后更新")

    def test_dynamic_member_names_have_rows(self) -> None:
        for rule in MEMBER_SOURCES:
            found = {value for name, toks in TOKS.items() if fnmatchcase(name, rule.files)
                     for value in names(rule, toks) if value}
            self.assertTrue(found, "取不到任何名字：" + rule.files + " " + rule.name)
            self.assertEqual(found - SIG_MEMBERS - ALLOWED_MEMBERS, set(), rule.files + " 的成员没有 SigTable 行")

    def test_constructed_audit_members(self) -> None:
        # ArapAuditSql 按 "PU" / "SA" 拼出可审核检查的名字。
        self.assertIn("VouchCanSign", literals("ArapAuditSql.cs"))
        self.assertLessEqual({"PUVouchCanSign", "SAVouchCanSign"}, SIG_MEMBERS)

    def test_allowed_members_are_used(self) -> None:
        used = {resolve(name, expr) for name in TOKS for expr in member_exprs(name)}
        used |= {value for rule in MEMBER_SOURCES for name, toks in TOKS.items()
                 if fnmatchcase(name, rule.files) for value in names(rule, toks)}
        self.assertEqual(ALLOWED_MEMBERS - used, set(), "UNREGISTERED_MEMBERS 有过期项")


def declared_files() -> tuple[set[str], set[str]]:
    """CompatAssemblies 登记的程序集 / DLL / 服务程序文件名和 EAI 文件（相对 EAI\\XML）。"""
    toks = TOKS["CompatAssemblies.cs"]
    files = set()
    for call, suffix in (("Asm", ".dll"), ("Many", ".dll"), ("Native", ""), ("Program", ".exe")):
        for args in call_args(toks, call):
            value = resolve("CompatAssemblies.cs", args[0])
            if value is not None:
                files.add(value + suffix)
    eai = {lit for lit in literals("CompatAssemblies.cs") if re.fullmatch(r"\w+\\[\w.]+\.(xml|xsl)", lit)}
    return files, eai


DECLARED, EAI_FILES = declared_files()
SYSTEM_DLLS = {"kernel32.dll", "advapi32.dll", "oleaut32.dll", "mscoree.dll"}
# 形如程序集限定名但不是要加载的程序集。
NOT_ASSEMBLY = {
    "U8.AA.AppServerConfig.RightServerName": "U8 配置键",
}
_ASSEMBLY = re.compile(r"(?:UFIDA|UFSoft|Newtonsoft|U8|SI_UFSoft|Yonyou\w*|YonYou)(?:\.\w+)+")
# 没有导入样式表的 EAI 根标签（U8 安装目录的 EAI\XML\StyleSheet 里没有同名文件）。
ROOTS_WITHOUT_STYLESHEET = frozenset(
    "aa_bank bank capitalvouchers currency currencyrate define dsign expenseitem purchasetype reason saletype shippingchoice".split())


def eai_roots() -> set[str]:
    found = set()
    for name, toks in TOKS.items():
        for rule in (Rule("*", "args", "Eai", (1,)), Rule("ArcKind*.cs", "args", "Flat|Class", (1,)),
                     Rule("[AF][ra]*.cs", "assigned", "Root|CardRoot")):
            if fnmatchcase(name, rule.files):
                found |= set(names(rule, toks))
        found |= {m for lit in literals(name) for m in re.findall(r"roottag=['\"](\w+)['\"]", lit)}
    return {root for root in found if re.fullmatch(r"[a-z][a-z_]{3,}", root)}


class AssemblyTest(unittest.TestCase):
    def test_native_and_dll_names_are_declared(self) -> None:
        used = set()
        for name, toks in TOKS.items():
            used |= {resolve(name, args[0]) or text_of(args[0]) for args in call_args(toks, "DllImport")}
            used |= {lit for lit in literals(name) if re.fullmatch(r"[\w.]+\.dll", lit)}
        lowered = {value.lower() for value in DECLARED}
        self.assertEqual({v for v in used if v.lower() not in lowered and v.lower() not in SYSTEM_DLLS}, set())

    def test_assembly_names_are_declared(self) -> None:
        declared = [value[:-4] for value in DECLARED if value.endswith(".dll")]
        missing, seen = {}, set()
        for name in TOKS:
            for lit in literals(name) | set(CONSTS[name].values()):
                if not _ASSEMBLY.fullmatch(lit) or lit.lower() in SIG_PROGIDS or lit.lower().endswith(".dll"):
                    continue
                seen.add(lit)
                if lit not in NOT_ASSEMBLY and not any(lit == d or lit.startswith(d + ".") for d in declared):
                    missing.setdefault(lit, set()).add(name)
        self.assertEqual(missing, {}, "加载的程序集或类型不在 CompatAssemblies 登记的程序集里")
        self.assertEqual(set(NOT_ASSEMBLY) - seen, set(), "NOT_ASSEMBLY 有过期项")

    def test_service_programs_are_declared(self) -> None:
        used = {m for name in TOKS for lit in literals(name) for m in re.findall(r"U8\w*Pool(?![\w.])", lit)}
        self.assertTrue(used)
        self.assertEqual({value for value in used if value + ".exe" not in DECLARED}, set())


class EaiTest(unittest.TestCase):
    def test_dispatch_files(self) -> None:
        for name in ("Dir.xml", "Distribute.xml", "ImOperation.xml"):
            self.assertIn("Operation\\" + name, EAI_FILES)

    def test_every_root_has_its_stylesheet(self) -> None:
        sheets = {value.split("\\")[1][:-4].lower() for value in EAI_FILES if value.startswith("StyleSheet\\")}
        roots = eai_roots()
        self.assertGreaterEqual(roots, {"customer", "storeqc", "voucher", "customerlinker", "currencyrate"})
        self.assertEqual(roots - sheets - ROOTS_WITHOUT_STYLESHEET, set(), "EAI 根标签的样式表没有登记")
        self.assertEqual(ROOTS_WITHOUT_STYLESHEET - roots, set(), "ROOTS_WITHOUT_STYLESHEET 有过期项")
        self.assertEqual(sheets - roots, set(), "登记了没有用到的样式表")


class ScannerTest(unittest.TestCase):
    def test_resolve_and_rows(self) -> None:
        self.assertGreater(len(sigtable_rows()), 150)
        self.assertIn("u8apvoucher.voucher_proc", SIG_PROGIDS)
        self.assertIn("u8distribute.idistribute", SIG_PROGIDS)
        self.assertIn("ProcessEx", SIG_MEMBERS)


if __name__ == "__main__":
    unittest.main()
