"""只读例外（桥 config.json 的 readOnlyAccounts + readOnlyExceptions）：在另一个配成只读、带例外的测试账套上核对放行与拒绝。

本通道账套要能写，不能进只读名单（预检拒绝），所以另用一个测试账套：同一个桥把它同时列进 allowedAccounts、readOnlyAccounts，
readOnlyExceptions 按 docs/configuration.md「只读例外」的采购与存货新增一组配置（RULES），都写 callers。测试数据文件给出：
  readonly_exceptions.account  只读测试账套号（不能是本通道账套，不能在 account.denied 里）
  readonly_exceptions.year     该账套的年度
  readonly_exceptions.caller   例外里 callers 写的信任项 name
通道的测试操作员（同一编码和口令）须能登录该账套，并有采购订单、采购入库单、采购发票、存货档案的相应权限（存货新增要「存货档案编辑」AS009）。没配这组键的通道记 N/A。

该账套不建快照、不还原，因此只发预演（dry_run），且只用不存在的单据 id、供应商和模板存货：放行的请求在业务检查处被拒，什么都不写。
每个请求发三次，正文完全相同，只有调用系统不同：不带 caller_trust、换一个调用系统时须 403 account_read_only；带配置的调用系统时须
越过只读闸门，得到 400 / 404 / 409 的业务拒绝（或 200 dry_run）。401、其它 403、5xx 一律 FAIL（操作员没有权限或登录不上，不能证明已放行）。
caller_trust 平时由 API 按验过签的令牌生成；回归直连桥、持共享密钥，自己写这个字段。

read-only-exception-config：健康检查里该账套只读，且 RULES 每一项都按该调用系统列出。
read-only-exception-purchase：采购订单新增 / 审核 / 弃审 / 删除，采购入库单参照采购订单生单 / 审核 / 弃审 / 删除，
  采购发票参照采购入库单生单 / 复核 / 弃复 / 删除。
read-only-exception-inventory：存货新增。
read-only-exception-closed：没开放的相邻操作带同一个调用系统仍 403：采购订单修改 / 关闭，采购入库单参照到货单、修改，采购发票修改 / 应付审核，存货修改 / 删除，客户新增。
read-only-exception-read：该账套的月结状态 reports/close_status 可读（200）。
"""

from __future__ import annotations

from collections.abc import Callable
from typing import NamedTuple

from co.e2e import testdata
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.steps import auth_fields, invoke
from co.e2e.settings import conf

CREATE = "/v1/vouchers/create"
GENERATE = "/v1/vouchers/generate"
VERIFY = "/v1/vouchers/verify"
UPDATE = "/v1/vouchers/update"
CLOSE = "/v1/vouchers/close"
DELETE = "/v1/vouchers/delete"
ARC_CREATE = "/v1/archives/create"
ARC_UPDATE = "/v1/archives/update"
ARC_DELETE = "/v1/archives/delete"
CLOSE_STATUS = "/v1/reports/close_status"
HEALTH = "/v1/health"
KEYS = ("readonly_exceptions.account", "readonly_exceptions.year", "readonly_exceptions.caller")
Result = tuple[str, str]

_PO = "purchase_order"
_PIN = "purchase_in"
_PINV = "purchase_invoice"
_REFUSED = (403, "account_read_only")
# 越过闸门之后的业务拒绝：字段校验、单据或档案不存在、状态不符。
_BUSINESS = frozenset((400, 404, 409))
_OTHER_CALLER = "e2e-other"
_MISSING_ID = 2147483647
_NONE = "ROX-NONE"

# 该账套须配置的例外：(type, op, voucher 或 archives)。
RULES = (
    ("vouchers", "create", _PO),
    ("vouchers", "verify", _PO),
    ("vouchers", "delete", _PO),
    ("vouchers", "generate", _PIN),
    ("vouchers", "verify", _PIN),
    ("vouchers", "delete", _PIN),
    ("vouchers", "generate", _PINV),
    ("vouchers", "verify", _PINV),
    ("vouchers", "delete", _PINV),
    ("archives", "create", "inventory"),
)


_GEN_LINES = [{"source_line_id": _MISSING_ID, "quantity": 1}]


class Target(NamedTuple):
    account: str
    year: str
    caller: str


class Probe(NamedTuple):
    what: str
    route: str
    body: dict


def _doc(kind: str, **extra: object) -> dict:
    return {"type": kind, "id": _MISSING_ID, **extra}


def _gen(source: str) -> dict:
    return _doc(_PIN, source_type=source, head={"cwhcode": _NONE}, lines=_GEN_LINES)


_PO_BODY = {
    "type": _PO,
    "head": {"cvencode": _NONE, "cdepcode": _NONE},
    "lines": [{"cinvcode": _NONE, "iquantity": 1, "itaxprice": 1}],
}
PURCHASE = (
    Probe("采购订单新增", CREATE, _PO_BODY),
    Probe("采购订单审核", VERIFY, _doc(_PO, action="verify")),
    Probe("采购订单弃审", VERIFY, _doc(_PO, action="unverify")),
    Probe("采购订单删除", DELETE, _doc(_PO)),
    Probe("采购入库单参照采购订单", GENERATE, _gen(_PO)),
    Probe("采购入库单审核", VERIFY, _doc(_PIN, action="verify")),
    Probe("采购入库单弃审", VERIFY, _doc(_PIN, action="unverify")),
    Probe("采购入库单删除", DELETE, _doc(_PIN)),
    Probe("采购发票参照采购入库单", GENERATE, _doc(_PINV, source_type=_PIN, head={"cpbvcode": _NONE}, lines=_GEN_LINES)),
    Probe("采购发票复核", VERIFY, _doc(_PINV, action="verify")),
    Probe("采购发票弃复", VERIFY, _doc(_PINV, action="unverify")),
    Probe("采购发票删除", DELETE, _doc(_PINV)),
)
_ARC = {"code": _NONE, "fields": {"name": "只读例外回归"}}
INVENTORY = (Probe("存货新增", ARC_CREATE, dict(_ARC, archive="inventory", template=_NONE + "-T")),)
CLOSED = (
    Probe("采购订单修改", UPDATE, _doc(_PO, head={"cmemo": "只读例外回归"})),
    Probe("采购订单关闭", CLOSE, _doc(_PO, action="close")),
    Probe("采购入库单参照到货单", GENERATE, _gen("arrival")),
    Probe("采购入库单修改", UPDATE, _doc(_PIN, head={"cmemo": "只读例外回归"})),
    Probe("采购发票修改", UPDATE, _doc(_PINV, head={"cpbvmemo": "只读例外回归"})),
    Probe("采购发票应付审核", VERIFY, _doc(_PINV, action="arap_verify")),
    Probe("存货修改", ARC_UPDATE, dict(_ARC, archive="inventory")),
    Probe("存货删除", ARC_DELETE, {"archive": "inventory", "code": _NONE}),
    Probe("客户新增", ARC_CREATE, dict(_ARC, archive="customer")),
)


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:160]


def _send(env: Env, target: Target, probe: Probe, caller: str | None) -> tuple[int, dict]:
    """在只读账套上发一次预演；caller 为 None 时不带 caller_trust。"""
    fields = _login(env, target)
    fields.update(probe.body, dry_run=True)
    if caller is not None:
        fields["caller_trust"] = caller
    return invoke(env.client, probe.route, fields)


def _login(env: Env, target: Target) -> dict:
    fields = auth_fields(env)
    # 登录日期要在该账套的年度里。
    date = env.today if env.today[:4] == target.year else target.year + "-12-31"
    fields.update(acc=target.account, year=target.year, date=date)
    return fields


def _refused(env: Env, target: Target, probe: Probe, caller: str | None) -> str:
    status, payload = _send(env, target, probe, caller)
    if (status, payload.get("code")) == _REFUSED:
        return ""
    who = "不带调用系统" if caller is None else f"调用系统 {caller}"
    return f"{probe.what}（{who}）应 403 account_read_only，实际 " + _brief(status, payload)


def _admitted(env: Env, target: Target, probe: Probe) -> str:
    status, payload = _send(env, target, probe, target.caller)
    if status in _BUSINESS or (status == 200 and payload.get("dry_run") is True):
        return ""
    return f"{probe.what}（调用系统 {target.caller}）应越过只读闸门，实际 " + _brief(status, payload)


def _open(env: Env, target: Target, probes: tuple[Probe, ...]) -> Result:
    for probe in probes:
        problem = (
            _refused(env, target, probe, None)
            or _refused(env, target, probe, _OTHER_CALLER)
            or _admitted(env, target, probe)
        )
        if problem:
            return "FAIL", problem
    return "PASS", f"{len(probes)} 种写入只对配置的调用系统放行（预演）"


def _purchase(env: Env, target: Target) -> Result:
    return _open(env, target, PURCHASE)


def _inventory(env: Env, target: Target) -> Result:
    return _open(env, target, INVENTORY)


def _closed(env: Env, target: Target) -> Result:
    for probe in CLOSED:
        problem = _refused(env, target, probe, target.caller)
        if problem:
            return "FAIL", problem
    return "PASS", f"{len(CLOSED)} 种没开放的写入仍 403 account_read_only"


def _config(env: Env, target: Target) -> Result:
    rows = env.client.health().get("read_only_exceptions")
    found: set[tuple[str, str, str]] = set()
    for row in rows if isinstance(rows, list) else []:
        if target.account in (row.get("accounts") or []) and target.caller in (row.get("callers") or []):
            kinds = row.get("archives") or [row.get("voucher")]
            found.update((str(row.get("type")), str(row.get("op")), str(kind)) for kind in kinds)
    missing = ["/".join(rule) for rule in RULES if rule not in found]
    if missing:
        return "FAIL", "只读例外缺少：" + "、".join(missing)
    return "PASS", f"{len(RULES)} 项例外都按调用系统列出"


def _read(env: Env, target: Target) -> Result:
    status, payload = invoke(env.client, CLOSE_STATUS, _login(env, target))
    if status != 200:
        return "FAIL", "只读账套上读月结状态应 200，实际 " + _brief(status, payload)
    return "PASS", "reports/close_status 200"


def target_of() -> Target | None:
    """测试数据里的只读账套；没配全为 None。"""
    if testdata.first_missing(KEYS):
        return None
    return Target(*(testdata.value(key) for key in KEYS))


def _problem(env: Env, target: Target) -> str:
    """不能在这个账套上跑的原因：发出任何请求之前先查。"""
    if target.account == env.operator.acc or target.account in conf().denied:
        return f"readonly_exceptions.account 不能是本通道账套或 account.denied 里的账套：{target.account}"
    read_only = env.client.health().get("read_only_accounts")
    if not isinstance(read_only, list) or target.account not in read_only:
        return f"桥没有把账套 {target.account} 列为只读（readOnlyAccounts），不发写请求"
    return ""


def _wrap(body: Callable[[Env, Target], Result]) -> Callable[[Env, CaseSpec, Step], Result]:
    def run(env: Env, _spec: CaseSpec, _step: Step) -> Result:
        target = target_of()
        if target is None:
            return "N/A", "测试数据没有配置 readonly_exceptions（带只读例外的测试账套）"
        problem = _problem(env, target)
        return ("FAIL", problem) if problem else body(env, target)

    return run


READONLY_EXCEPTION_OPS = {
    "rox_config": _wrap(_config),
    "rox_purchase": _wrap(_purchase),
    "rox_inventory": _wrap(_inventory),
    "rox_closed": _wrap(_closed),
    "rox_read": _wrap(_read),
}


def _routes(probes: tuple[Probe, ...]) -> tuple[str, ...]:
    return tuple(dict.fromkeys(probe.route for probe in probes))


_CASES = (
    ("config", "只读例外：健康检查列出采购与存货新增各项（按调用系统）", "rox_config", (HEALTH,)),
    ("purchase", "只读例外：采购订单、采购入库单、采购发票的开放操作只对配置的调用系统放行（预演）", "rox_purchase", _routes(PURCHASE)),
    ("inventory", "只读例外：存货新增只对配置的调用系统放行（预演）", "rox_inventory", _routes(INVENTORY)),
    ("closed", "只读例外：没开放的相邻写入仍 403 account_read_only（预演）", "rox_closed", _routes(CLOSED)),
    ("read", "只读账套：月结状态 reports/close_status 可读", "rox_read", (CLOSE_STATUS,)),
)


def readonly_exception_cases() -> list[CaseSpec]:
    # 只碰另一个账套，和本通道的用例互不影响；同一标签让这几条彼此不同时跑。
    tags = frozenset(("readonly-exception",))
    return [
        CaseSpec("read-only-exception-" + name, title, (), (Step("custom", sql_name=op, id_from="none"),),
                 name != "config", tags=tags, routes=routes)
        for name, title, op, routes in _CASES
    ]
