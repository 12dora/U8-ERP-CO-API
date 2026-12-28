"""复合写入闸门 $ref 禁令（C2F）：与桥 ComposeRef.cs 对齐、通用嵌套校验及源码不变量。"""

from __future__ import annotations

import ast
import re
from pathlib import Path

import pytest
from tests.compose_support import _CREATE_SO, _URL, _req
from tests.test_co_gate import FakeBridge, _client
from u8co_api import write_gate_fields
from u8co_api.co_compose import FORBIDDEN_STEP_KEYS
from u8co_api.write_gate_fields import FORBIDDEN_DIRECT, FORBIDDEN_NESTED, FORBIDDEN_TOP, find_forbidden_ref

_ROOT = Path(__file__).resolve().parents[2]
_BRIDGE_SRC = _ROOT / "co" / "bridge" / "src"
_COMPOSE_REF_CS = _BRIDGE_SRC / "ComposeRef.cs"
_API_PKG = _ROOT / "api" / "u8co_api"


def _strip_cs_comments(source: str) -> str:
    no_block = re.sub(r"/\*.*?\*/", "", source, flags=re.S)
    return re.sub(r"//[^\n]*", "", no_block)


def _array(source: str, name: str) -> frozenset[str]:
    cleaned = _strip_cs_comments(source)
    match = re.search(r"\b" + re.escape(name) + r"\s*=\s*new\s+string\[\]\s*\{([^}]*)\}", cleaned, re.S)
    assert match is not None, f"ComposeRef.cs 找不到 {name}"
    return frozenset(re.findall(r'"([^"]+)"', match.group(1)))


def _parse_bridge_forbidden(source: str) -> tuple[frozenset[str], frozenset[str], frozenset[str]]:
    return _array(source, "ForbiddenTop"), _array(source, "ForbiddenNested"), _array(source, "ForbiddenDirect")


def test_forbidden_ref_fields_match_bridge_compose_ref() -> None:
    bridge_top, bridge_nested, bridge_direct = _parse_bridge_forbidden(_COMPOSE_REF_CS.read_text(encoding="utf-8"))
    assert FORBIDDEN_TOP >= bridge_top and bridge_top >= FORBIDDEN_TOP
    assert FORBIDDEN_NESTED >= bridge_nested and bridge_nested >= FORBIDDEN_NESTED
    assert FORBIDDEN_DIRECT >= bridge_direct and bridge_direct >= FORBIDDEN_DIRECT


@pytest.mark.parametrize(
    ("path", "body", "expected_field"),
    [
        ("vouchers/update", {"type": "sale_out", "id": 10, "reverify": {"$ref": "so.ok"}}, "steps.1.body.reverify"),
        ("vouchers/update", {"type": "sale_out", "id": 10, "unverify": {"$ref": "so.ok"}}, "steps.1.body.unverify"),
        (
            "arap/voucher/delete",
            {"flag": "AR", "type": "sale_invoice", "pz_id": "AR1", "with_arap_unverify": {"$ref": "so.ok"}},
            "steps.1.body.with_arap_unverify",
        ),
        (
            "arap/voucher",
            {"flag": "AR", "type": "sale_invoice", "id": 1, "with_arap_verify": {"$ref": "so.ok"}},
            "steps.1.body.with_arap_verify",
        ),
        ("vouchers/create", {"type": "sale_order", "head": {}, "lines": {"$ref": "so.lines"}}, "steps.1.body.lines"),
        ("vouchers/update", {"type": "sale_out", "id": 10, "dispatch": {"$ref": "so.disp"}}, "steps.1.body.dispatch"),
        ("vouchers/verify", {"type": [{"$ref": "so.type"}], "action": "verify", "id": 1}, "steps.1.body.type"),
        (
            "vouchers/update",
            {"type": "sale_out", "id": 10, "reverify": {"nested": {"$ref": "so.ok"}}},
            "steps.1.body.reverify",
        ),
        (
            "arap/writeoff",
            {"flag": "AR", "receipt": {"type": {"$ref": "so.type"}, "id": 1}, "items": []},
            "steps.1.body.receipt.type",
        ),
        (
            "arap/voucher",
            {"flag": "AR", "ids": [{"type": {"$ref": "so.type"}, "id": 1}]},
            "steps.1.body.ids.0.type",
        ),
    ],
)
def test_ref_forbidden_in_gate_fields_and_nested_paths(path: str, body: dict, expected_field: str) -> None:
    fake = FakeBridge()
    res = _client(fake).post(_URL, json=_req([_CREATE_SO, {"path": path, "body": body}]))
    assert res.status_code == 400, res.text
    err = res.json()["error"]
    assert err["code"] == "bad_request"
    assert err["step"] == 1
    assert err["path"] == path
    assert err["field"] == expected_field
    assert fake.calls == []


def test_ref_inside_lines_or_dispatch_elements_is_allowed() -> None:
    fake = FakeBridge()
    step = {
        "path": "vouchers/create",
        "body": {
            "type": "sale_order",
            "head": {"cCusCode": "C900001"},
            "lines": [{"cInvCode": {"$ref": "so.code"}, "iQuantity": 1}],
        },
    }
    res = _client(fake).post(_URL, json=_req([_CREATE_SO, step]))
    assert res.status_code == 200, res.text
    assert len(fake.calls) == 1


@pytest.mark.parametrize("field", sorted(FORBIDDEN_TOP))
def test_every_forbidden_top_entry_is_refused(field: str) -> None:
    assert find_forbidden_ref({field: {"$ref": "so.x"}}) == field
    assert find_forbidden_ref({field: {"deep": [{"$ref": "so.x"}]}}) == field


@pytest.mark.parametrize("field", sorted(FORBIDDEN_DIRECT))
def test_every_forbidden_direct_entry_is_refused(field: str) -> None:
    assert find_forbidden_ref({field: {"$ref": "so.x"}}) == field
    assert find_forbidden_ref({field: [{"inner": {"$ref": "so.x"}}]}) is None


@pytest.mark.parametrize("pattern", sorted(FORBIDDEN_NESTED))
def test_every_forbidden_nested_entry_is_refused(pattern: str) -> None:
    parent, child = pattern.split(".", 1)
    if parent.endswith("[]"):
        key = parent[:-2]
        assert find_forbidden_ref({key: [{child: {"$ref": "so.x"}}]}) == f"{key}.0.{child}"
    else:
        assert find_forbidden_ref({parent: {child: {"$ref": "so.x"}}}) == f"{parent}.{child}"


def test_forbidden_nested_is_interpreted_generically(monkeypatch) -> None:
    monkeypatch.setattr(write_gate_fields, "FORBIDDEN_NESTED", frozenset(("sources[].type", "meta.kind")))
    assert find_forbidden_ref({"sources": [{"type": {"$ref": "so.t"}}]}) == "sources.0.type"
    assert find_forbidden_ref({"meta": {"kind": {"nested": {"$ref": "so.k"}}}}) == "meta.kind"
    assert find_forbidden_ref({"sources": [{"type": "dispatch", "id": {"$ref": "so.id"}}]}) is None


def _module_str_consts(tree: ast.Module) -> dict[str, str]:
    consts: dict[str, str] = {}
    for stmt in tree.body:
        if isinstance(stmt, ast.Assign) and isinstance(stmt.value, ast.Constant) and isinstance(stmt.value.value, str):
            for target in stmt.targets:
                if isinstance(target, ast.Name):
                    consts[target.id] = stmt.value.value
    return consts


def _resolve_str(node: ast.AST, consts: dict[str, str]) -> str | None:
    if isinstance(node, ast.Constant) and isinstance(node.value, str):
        return node.value
    if isinstance(node, ast.Name) and node.id in consts:
        return consts[node.id]
    return None


def _is_payload_name(node: ast.AST) -> bool:
    return isinstance(node, ast.Name) and node.id == "payload"


def _call_get_key(node: ast.AST, consts: dict[str, str]) -> str | None:
    if isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute):
        if node.func.attr == "get" and _is_payload_name(node.func.value) and node.args:
            return _resolve_str(node.args[0], consts)
    return None


def _in_compare_key(node: ast.AST, consts: dict[str, str]) -> str | None:
    if isinstance(node, ast.Compare) and len(node.ops) == 1 and len(node.comparators) == 1:
        if isinstance(node.ops[0], (ast.In, ast.NotIn)) and _is_payload_name(node.comparators[0]):
            return _resolve_str(node.left, consts)
    return None


def _payload_node_key(node: ast.AST, consts: dict[str, str]) -> str | None:
    if isinstance(node, ast.Subscript) and _is_payload_name(node.value):
        return _resolve_str(node.slice, consts)
    return _call_get_key(node, consts) or _in_compare_key(node, consts)


def _payload_key_literals(path: Path) -> set[str]:
    tree = ast.parse(path.read_text(encoding="utf-8"))
    consts = _module_str_consts(tree)
    found: set[str] = set()
    for node in ast.walk(tree):
        key = _payload_node_key(node, consts)
        if key is not None:
            found.add(key)
    return found


def test_gate_payload_get_literals_are_covered_by_forbidden_sets() -> None:
    nested_parents = {entry.split(".", 1)[0].removesuffix("[]") for entry in FORBIDDEN_NESTED}
    # 非分类/非闸门触发的数据字段（行数/金额/单据主键/表头内容），允许在含 $ref 步骤里引用前步标量。
    non_gate_data = {"id", "head", "source_ids", "sources"}
    # 写成 $ref 时编号读不出（?），只读账套不放行，见 test_write_operations。
    unreadable = {"through", "cancel_no", "cancel_nos", "steps"}
    covered = set(FORBIDDEN_TOP) | set(FORBIDDEN_DIRECT) | set(FORBIDDEN_STEP_KEYS) | nested_parents | non_gate_data | unreadable
    for name in ("write_class.py", "write_implied.py", "write_operation_ids.py"):
        literals = _payload_key_literals(_API_PKG / name)
        missing = literals - covered
        assert not missing, f"{name} 存在未纳入闸门 $ref 禁令的 payload 键读取: {sorted(missing)}"


_CS_STR_RE = re.compile(r'@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'')
_CS_METH_RE = re.compile(r"\b([A-Za-z_]\w*)\s*\(")
_CS_PROP_RE = re.compile(r"\b(?:public|internal|private|protected)\b[^;=]*?\b([A-Za-z_]\w*)\s*$")
_CS_SKIP = frozenset({"if", "for", "foreach", "while", "switch", "catch", "using", "lock", "return", "new", "throw"})


def _cs_member_name(stripped: str) -> str | None:
    if not stripped or stripped.startswith(("{", "}", "[")):
        return None
    m = _CS_METH_RE.search(stripped)
    if m:
        return None if m.group(1) in _CS_SKIP else m.group(1)
    if any(ch in stripped for ch in ("(", ";", "=")):
        return None
    pm = _CS_PROP_RE.search(stripped)
    return pm.group(1) if pm else None


def _cs_call_sites(cleaned: str, pattern: str) -> list[tuple[str, str]]:
    """逐行追踪 C# 大括号深度（跳过字符串字面量），返回每个匹配调用点所属的 (成员名, 代码行)。"""
    rx = re.compile(pattern)
    depth = 0
    pending: str | None = None
    current: str | None = None
    sites: list[tuple[str, str]] = []
    for line in cleaned.splitlines():
        no_str = _CS_STR_RE.sub("", line)
        if depth == 2:
            pending = _cs_member_name(no_str.strip()) or pending
        for _ in rx.finditer(line):
            sites.append((current or pending or "<top>", line))
        new_depth = depth + no_str.count("{") - no_str.count("}")
        if depth <= 2 and new_depth >= 3:
            current = pending
        elif new_depth <= 2:
            current = None
        depth = new_depth
    return sites


def test_bridge_ado_open_only_in_allowed_owners() -> None:
    # 不变量：按 file:function 逐调用点核对，除允许的属主函数外，
    # 桥源码不得自行打开数据库连接（AdoXml.Open、ComUtil.Create("ADODB.Connection")、new SqlConnection），
    # 且 SalesVerify.cs:Reread 中的 AdoXml.Open 必须受 Compose.Active 保护（组合激活时复用共享连接）。
    checks = (
        (
            r"\bAdoXml\.Open\s*\(",
            {
                "WorkContext.cs:Conn",
                "WorkContext.cs:OpenFresh",
                "CompatDbJob.cs:Run",
                "UapCache.cs:DropWith",
                "SalesVerify.cs:Reread",
            },
            "AdoXml.Open(",
        ),
        (
            r'ComUtil\.Create\s*\(\s*"ADODB\.Connection"',
            {"AdoXml.cs:Open", "LicenseSql.cs:Open"},
            'ComUtil.Create("ADODB.Connection")',
        ),
        (
            r"\bnew\s+(?:System\.Data\.SqlClient\.)?SqlConnection\s*\(",
            {
                "AccConnStore.cs:QueryBeginYear",
                # 账套维护的独立维护连接（master，sysadmin 探测与维护 SQL），不参与组合写入事务。
                "AccConnStore.cs:ProbeIsSysAdmin",
                # 管理命令 --database、--app-server：命令行进程里核对数据库连接，不参与组合写入。
                "DatabaseCheck.cs:Probe", "AppServerCli.cs:ProbeDatabase",
                "AccountSqlExec.cs:Open",
                "ComposeWatchSql.cs:EnsureConn",
                "GlPostSql.cs:Read",
                "GlPostSql.cs:Write",
                "SettingsFingerprintRoute.cs:Execute",
                # 操作权限自检：只读系统库，不登录 U8，不参与组合写入。
                "PermCheckOps.cs:Execute",
                # 制单引擎遗留清扫：后台线程按本桥账套库与 tempdb 各开独立连接，只删本实例标签的旧锁与临时表。
                "ArapZdSweep.cs:SweepAll",
                "ArapZdSweep.cs:SweepOneSql",
                # 账套清单：只读系统库，不登录 U8，不参与组合写入。
                "MetaAccounts.cs:Read",
                # 登录被 U8 拒绝之后核对年度：只读系统库，不参与组合写入。
                "LoginYearCheck.cs:Query",
                # 账套名称缓存：后台线程只读系统库，不参与组合写入。
                "AccountNames.cs:Query",
            },
            "new SqlConnection(",
        ),
    )
    for pattern, allowed, label in checks:
        found_sites: set[str] = set()
        for cs in sorted(_BRIDGE_SRC.glob("*.cs")):
            cleaned = _strip_cs_comments(cs.read_text(encoding="utf-8"))
            for member, line in _cs_call_sites(cleaned, pattern):
                site = f"{cs.name}:{member}"
                found_sites.add(site)
                if label == "AdoXml.Open(" and site == "SalesVerify.cs:Reread":
                    assert "Compose.Active" in line and "Compose.SharedConn()" in line
        unexpected = found_sites - allowed
        assert not unexpected, f"不允许直接调用 {label} 的桥源码调用点: {sorted(unexpected)}"
