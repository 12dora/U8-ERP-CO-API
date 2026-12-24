"""只读例外（U8CO_READONLY_EXCEPTIONS）：只读账套上允许穿过闸门的写入。

JSON 数组，每项 accounts、operators（或 callers），以及开放的操作：
- open：写操作编号的非空列表，例如 ["vouchers/create:sale_order"]。没有通配；编号不在写操作目录里或不能开放
  （SQL 写入、没有真实用例，见 write_operations）让进程起不来。
- 或原有写法 type、op、voucher / archives（readonly_rule_forms），加载时换成同样的编号。
accounts 须是 U8CO_READONLY_ACCOUNTS 的子集。operators 与 callers 恰好写一个且非空：operators 按操作员编码
（只忽略 ASCII 字母大小写，不去首尾空白），callers 按 API 信任项的 name 逐字比较，这时任何操作员都放行
（操作员仍以自己的口令登录 U8，受 U8 权限和信任项 operators 约束）。

一个请求执行的全部操作（write_operation_ids.operations_of，含连带写入）都有规则命中才放行，各操作可以由不同的规则命中。
制单带 with_arap_verify 时另须是预演。桥 ReadOnlyGate 用同一判定。
"""

from __future__ import annotations

import json
import re
import unicodedata
from dataclasses import dataclass

from u8co_api.readonly_rule_forms import ARCHIVES, FORMS, VOUCHERS, ids_of
from u8co_api.write_operation_ids import audits_first, operations_of
from u8co_api.write_operations import closed_reason

ENV = "U8CO_READONLY_EXCEPTIONS"
_FORM_KEYS = ("type", "op", "archives", "voucher")
_KEYS = frozenset(("accounts", "operators", "callers", "open", *_FORM_KEYS))
# 恰好写其一：按操作员放行，或按调用系统（信任项 name）放行。
_WHO_KEYS = ("operators", "callers")
_OPEN = "open"
OPERATOR = "operator"
CALLER = "caller"
# 信任项 name 的写法（同 trust._NAME）。桥按 API 单独发来的 caller_trust 比较（co_idem.TRUST_FIELD）；
# sha256 不能写（与 caller 摘要的前缀 sha256: 区分），API 与桥的配置校验一致。
_TRUST_NAME = re.compile(r"[A-Za-z][A-Za-z0-9_-]{0,62}\Z")
_DIGEST_TAG = "sha256"
_SIZE = 65536
_ACCOUNT = re.compile(r"^[0-9]{3}\Z")
_ASCII_LOWER = str.maketrans("ABCDEFGHIJKLMNOPQRSTUVWXYZ", "abcdefghijklmnopqrstuvwxyz")


@dataclass(frozen=True)
class ReadOnlyException:
    """一条只读例外。operators、callers 恰好一个非空，保留配置原文；ids 是放行的写操作编号。"""

    accounts: tuple[str, ...]
    operators: tuple[str, ...]
    callers: tuple[str, ...]
    ids: tuple[str, ...]
    # 原有写法的 type、op、archives、voucher，按原样显示在健康检查里；写 open 的为空。
    form: tuple[tuple[str, object], ...] = ()

    def match_kind(self, acc: str, operator: str, trust: str | None) -> str | None:
        """账套与身份命中的种类：operator、caller；不命中为 None。没有已验签的信任项时 callers 一律不命中。"""
        if acc not in self.accounts:
            return None
        if self.callers:
            return CALLER if trust and trust in self.callers else None
        return OPERATOR if ascii_fold(operator) in {ascii_fold(item) for item in self.operators} else None

    def summary(self) -> dict:
        who = {"callers": list(self.callers)} if self.callers else {"operators": list(self.operators)}
        shown = {key: list(value) if isinstance(value, tuple) else value for key, value in self.form}
        return {"accounts": list(self.accounts), **who, **(shown or {_OPEN: list(self.ids)})}


def parse_exceptions(raw: str, read_only: tuple[str, ...]) -> tuple[ReadOnlyException, ...]:
    """解析环境变量。空串为未配置；无效内容让进程起不来。"""
    if not raw:
        return ()
    data = _json(raw)
    if not isinstance(data, list):
        raise SystemExit(f"{ENV} 必须是 JSON 数组")
    return tuple(_one(f"{ENV}[{index}]", item, read_only) for index, item in enumerate(data))


def allows(exceptions: tuple[ReadOnlyException, ...], action: str, payload: dict, trust: str | None = None) -> bool:
    return match_of(exceptions, action, payload, trust) is not None


def match_of(
    exceptions: tuple[ReadOnlyException, ...], action: str, payload: dict, trust: str | None = None
) -> str | None:
    """放行时是主操作命中的种类（审计 read_only_match）：operator 优先于 caller；不放行为 None。与桥 ReadOnlyGate 一致。
    trust 是已验签令牌的信任项 name（request.state.trust_name），不取自请求体。"""
    if not exceptions or (audits_first(action, payload) and payload.get("dry_run") is not True):
        return None
    who = (_text(payload.get("acc")), _text(payload.get("operator")), trust)
    kinds = [_best(exceptions, ident, who) for ident in operations_of(action, payload)]
    return None if None in kinds else kinds[0]


def _best(
    exceptions: tuple[ReadOnlyException, ...], ident: str, who: tuple[str, str, str | None]
) -> str | None:
    kinds = {item.match_kind(*who) for item in exceptions if ident in item.ids}
    return next((kind for kind in (OPERATOR, CALLER) if kind in kinds), None)


def health_of(exceptions: tuple[ReadOnlyException, ...]) -> list[dict] | None:
    """健康检查用的非机密摘要；未配置时省略。"""
    if not exceptions:
        return None
    return [item.summary() for item in exceptions]


def _json(raw: str) -> object:
    if len(raw) > _SIZE:
        raise SystemExit(f"{ENV} 超过 64 KiB")
    try:
        return json.loads(raw)
    except json.JSONDecodeError as exc:
        raise SystemExit(f"{ENV} 不是合法的 JSON（第 {exc.lineno} 行）") from exc


def _one(where: str, raw: object, read_only: tuple[str, ...]) -> ReadOnlyException:
    if not isinstance(raw, dict):
        raise SystemExit(f"{where} 必须是对象")
    unknown = sorted(set(raw) - _KEYS)
    if unknown:
        raise SystemExit(f"{where} 有不认识的键: {', '.join(unknown)}")
    absent = [key for key in ("accounts", *(() if _OPEN in raw else ("type", "op"))) if key not in raw]
    if absent:
        raise SystemExit(f"{where} 缺少: {', '.join(absent)}")
    who = [key for key in _WHO_KEYS if key in raw]
    if len(who) != 1:
        raise SystemExit(f"{where} 必须恰好写 operators 或 callers 之一（两个都写或都不写都不行）")
    ids, form = _open(where, raw) if _OPEN in raw else _form(where, raw)
    by_caller = who[0] == "callers"
    return ReadOnlyException(
        accounts=_accounts(where, raw["accounts"], read_only),
        operators=() if by_caller else _operators(where, raw["operators"]),
        callers=_callers(where, raw["callers"]) if by_caller else (),
        ids=ids,
        form=form,
    )


def _open(where: str, raw: dict) -> tuple[tuple[str, ...], tuple]:
    mixed = [key for key in _FORM_KEYS if key in raw]
    if mixed:
        raise SystemExit(f"{where} 写了 open 就不能再写 {'、'.join(mixed)}")
    found = _strings(where, raw[_OPEN], _OPEN, False)
    for ident in found:
        reason = closed_reason(ident)
        if reason is not None:
            raise SystemExit(f"{where}.open 里的 {ident!r} 不能开放：{reason}")
    return found, ()


def _form(where: str, raw: dict) -> tuple[tuple[str, ...], tuple[tuple[str, object], ...]]:
    """原有写法：换成编号，另留下原样显示的键。"""
    type_, op = _kind(where, raw["type"], raw["op"])
    archives = _archives(where, type_, op, raw)
    voucher = _voucher(where, type_, op, raw)
    shown = {"type": type_, "op": op, "archives": archives, "voucher": voucher}
    kinds = archives or (() if voucher is None else (voucher,))
    return ids_of(type_, op, kinds), tuple((key, value) for key, value in shown.items() if value is not None)


def _callers(where: str, raw: object) -> tuple[str, ...]:
    # 信任项 name，逐字比较、不能重复、不能是 sha256。
    found = _strings(where, raw, "callers", False)
    for name in found:
        if _TRUST_NAME.fullmatch(name) is None or name == _DIGEST_TAG:
            raise SystemExit(
                f"{where}.callers 里的项必须是信任项的 name（字母开头，字母、数字、_、-，不能是 sha256）: {name!r}"
            )
    return found


def _kind(where: str, type_: object, op: object) -> tuple[str, str]:
    if not isinstance(type_, str) or type_ not in FORMS:
        raise SystemExit(f"{where}.type 只能是 {'、'.join(FORMS)}")
    if not isinstance(op, str) or op not in FORMS[type_]:
        raise SystemExit(f"{where}.op 在 type={type_} 时只能是 {'、'.join(FORMS[type_])}")
    return type_, op


def _archives(where: str, type_: str, op: str, item: dict) -> tuple[str, ...] | None:
    # type=archives 的 create、delete 必须列出档案种类；其它 type、op 不能写这个键（null 也不行）。
    eligible = FORMS[type_][op].kinds
    if type_ != ARCHIVES or not eligible:
        if "archives" in item:
            raise SystemExit(f"{where}.archives 只能用于 type=archives 的 op=create 或 delete")
        return None
    if "archives" not in item:
        raise SystemExit(f"{where}.archives 在 op={op} 时必须给出")
    found = _strings(where, item["archives"], "archives", False)
    for kind in found:
        if kind not in eligible:
            allowed = "、".join(sorted(eligible))
            raise SystemExit(f"{where}.archives 里的 {kind!r} 不能开放 op={op}（目前只有 {allowed}）")
    return found


def _voucher(where: str, type_: str, op: str, item: dict) -> str | None:
    # 单据类型须是该 op 可写的之一；单据类型固定的 op 可省。type=archives 不能写这个键（null 也不行）。
    if type_ == ARCHIVES:
        if "voucher" in item:
            raise SystemExit(f"{where}.voucher 只能用于 type=vouchers、workflow 或 arap")
        return None
    form = FORMS[type_][op]
    if "voucher" not in item:
        if form.fixed:
            return None
        scope = f"op={op}" if type_ == VOUCHERS else f"type={type_}"
        raise SystemExit(f"{where}.voucher 在 {scope} 时必须给出")
    voucher = item["voucher"]
    if not isinstance(voucher, str) or voucher not in form.kinds:
        scope = f"op={op}" if type_ == VOUCHERS else f"type={type_} 的 op={op}"
        raise SystemExit(f"{where}.voucher 在 {scope} 时只能是 {'、'.join(form.kinds)}")
    return voucher


def _accounts(where: str, raw: object, read_only: tuple[str, ...]) -> tuple[str, ...]:
    found = _strings(where, raw, "accounts", False)
    for acc in found:
        if _ACCOUNT.fullmatch(acc) is None:
            raise SystemExit(f"{where}.accounts 里的账套号必须是三位数字: {acc!r}")
        if acc not in read_only:
            raise SystemExit(f"{where}.accounts 里的账套 {acc} 不在 U8CO_READONLY_ACCOUNTS 里")
    return found


def _operators(where: str, raw: object) -> tuple[str, ...]:
    found = _strings(where, raw, "operators", True)
    for who in found:
        if not _operator_code(who):
            raise SystemExit(f"{where}.operators 里的项必须是有效的 U8 操作员编码: {who}")
    return found


def _strings(where: str, raw: object, key: str, ignore_case: bool) -> tuple[str, ...]:
    if not isinstance(raw, list) or not raw:
        raise SystemExit(f"{where}.{key} 必须是非空数组")
    found: list[str] = []
    seen: set[str] = set()
    for item in raw:
        if not isinstance(item, str) or not item:
            raise SystemExit(f"{where}.{key} 里的项必须是非空字符串")
        token = ascii_fold(item) if ignore_case else item
        if token in seen:
            raise SystemExit(f"{where}.{key} 有重复的项: {item}")
        seen.add(token)
        found.append(item)
    return tuple(found)


def _operator_code(code: str) -> bool:
    # 与桥 ConfigRules.OperatorCode + JsonSafe 相同：1 到 20 个字符，不含空白、控制字符、单引号、分号、双引号、反斜杠。
    if not code or len(code) > 20:
        return False
    return all(ch > " " and ch not in "';\"\\" and unicodedata.category(ch) != "Cc" for ch in code)


def ascii_fold(code: str) -> str:
    """操作员比较的唯一规则（与桥 ReadOnlyGate.AsciiIgnoreCase 一致）：只把 A–Z 折成 a–z，其余字符（含非 ASCII）逐字比较。
    不用 casefold：它把 ß 折成 ss 等，桥做不到，两侧会不一致。"""
    return code.translate(_ASCII_LOWER)


def _text(value: object) -> str:
    return value if isinstance(value, str) else ""
