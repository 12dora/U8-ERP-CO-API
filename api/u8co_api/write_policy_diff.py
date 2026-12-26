"""两份写入策略的差异与是否放宽，与桥 WritePolicyDiff.cs 同一套规则（共用向量 write_policy_diff_vectors.json）。

每项差异是 {id, widens, text}：widens 为 True 表示比原来放得多，写入新文件前要在确认清单里点名。id 不含逗号。
账套按生效内容比较：列出的账套取自己的规则、操作员、限额；未列出的账套按 unlisted 和 defaults。
"""

from __future__ import annotations

from decimal import Decimal

from u8co_api.write_operations import op_label, type_label
from u8co_api.write_policy_parse import Limits, Operators, Snapshot

DAY_SECONDS = 86400
# 账套限额四项：(文件里的键, Limits 字段, 中文名)。
QUOTA_FIELDS = (
    ("writesPerMinute", "per_minute", "每分钟写入次数"),
    ("writesPerDay", "per_day", "每日写入次数"),
    ("maxLines", "max_lines", "单次行数"),
    ("maxAmount", "max_amount", "单笔金额"),
)
_MODES = {"off": "不检查", "warn": "提示", "block": "拒绝"}


def differences(old: Snapshot | None, new: Snapshot) -> list[dict]:
    """old 为 None 表示现有策略缺失或无效（写入全部拒绝）；没有启用策略时传放行一切的快照。"""
    if old is None:
        text = "当前没有可用的策略（写入全部拒绝），换成这份后按新内容放行"
        # 重新有可用策略一律算放宽：换成冻结的文档后，解除冻结只会列出冻结这一项。
        return [_item("policy.unavailable", True, text)]
    found: list[dict] = []
    for part in (_freeze, _reload, _windows, _dates, _license, _unlisted, _defaults, _accounts, _same_month):
        found.extend(part(old, new))
    return found


def _item(ident: str, widens: bool, text: str) -> dict:
    return {"id": ident, "widens": bool(widens), "text": text}


def _freeze(old: Snapshot, new: Snapshot) -> list[dict]:
    found = []
    if old.freeze_global != new.freeze_global:
        text = "全部账套的写入被冻结" if new.freeze_global else "全部账套的写入冻结解除"
        found.append(_item("freeze.global", not new.freeze_global, text))
    before, after = set(old.freeze_accounts), set(new.freeze_accounts)
    for acc in sorted(before ^ after):
        if acc in after:
            found.append(_item("freeze." + acc, False, f"账套 {acc} 的写入被冻结"))
        elif new.freeze_global:
            found.append(_item("freeze." + acc, False, f"账套 {acc} 从冻结名单去掉（全部账套仍然冻结）"))
        else:
            found.append(_item("freeze." + acc, True, f"账套 {acc} 的写入冻结解除"))
    if old.freeze_reason != new.freeze_reason:
        text = "冻结原因改为：" + new.freeze_reason if new.freeze_reason else "冻结原因删除"
        found.append(_item("freeze.reason", False, text))
    return found


def _reload(old: Snapshot, new: Snapshot) -> list[dict]:
    if old.reload_seconds == new.reload_seconds:
        return []
    text = f"策略重读间隔由 {old.reload_seconds} 秒改为 {new.reload_seconds} 秒"
    return [_item("reloadSeconds", False, text)]


def open_spans(snap: Snapshot, day: int) -> list[tuple[int, int]]:
    """星期 day（1 是星期一）可写的秒数区间，相接和重叠的并在一起。"""
    if snap.windows is None:
        return [(0, DAY_SECONDS)]
    merged: list[tuple[int, int]] = []
    for start, end in sorted((w.start, w.end) for w in snap.windows if day in w.days):
        if merged and start <= merged[-1][1]:
            merged[-1] = (merged[-1][0], max(merged[-1][1], end))
        else:
            merged.append((start, end))
    return merged


def days_text(days: frozenset[int]) -> str:
    """{1,2,3,5} 写成 1-3,5。"""
    runs: list[list[int]] = []
    for day in sorted(days):
        if runs and day == runs[-1][1] + 1:
            runs[-1][1] = day
        else:
            runs.append([day, day])
    return ",".join(str(a) if a == b else f"{a}-{b}" for a, b in runs)


def clock_text(seconds: int) -> str:
    return f"{seconds // 3600:02d}:{seconds % 3600 // 60:02d}"


def _windows_text(snap: Snapshot) -> str:
    if snap.windows is None:
        return "不限"
    return "；".join(f"星期{days_text(w.days)} {clock_text(w.start)}-{clock_text(w.end)}" for w in snap.windows)


def _windows(old: Snapshot, new: Snapshot) -> list[dict]:
    changed = widens = False
    for day in range(1, 8):
        before, after = open_spans(old, day), open_spans(new, day)
        changed = changed or before != after
        widens = widens or any(not any(a <= s and e <= b for a, b in before) for s, e in after)
    if not changed:
        return []
    text = f"可写时段由「{_windows_text(old)}」改为「{_windows_text(new)}」"
    return [_item("windows", widens, text)]


def _dates(old: Snapshot, new: Snapshot) -> list[dict]:
    found = []
    for day in sorted(old.deny_dates ^ new.deny_dates):
        added = day in new.deny_dates
        text = f"{day} 整天禁止写入" if added else f"{day} 不再禁止写入"
        found.append(_item("denyDates." + day, not added, text))
    return found


def _raised(old, new) -> bool:
    # 0 表示不限。
    return old != 0 and (new == 0 or new > old)


def _number(value: int | Decimal) -> str:
    return "不限" if value == 0 else format(Decimal(value).normalize(), "f")


def _license(old: Snapshot, new: Snapshot) -> list[dict]:
    found = []
    if old.max_logins != new.max_logins:
        text = f"接口同时登录上限由 {_number(old.max_logins)} 改为 {_number(new.max_logins)}"
        found.append(_item("license.maxConcurrentLogins", _raised(old.max_logins, new.max_logins), text))
    before, after = set(old.hold_states), set(new.hold_states)
    for state in sorted(before ^ after):
        added = state in after
        text = f"许可状态为 {state} 时" + ("暂停写入" if added else "不再暂停写入")
        found.append(_item("license.holdWritesWhen." + state, not added, text))
    return found


def _unlisted(old: Snapshot, new: Snapshot) -> list[dict]:
    if old.unlisted_allow == new.unlisted_allow:
        return []
    words = ("放行全部写入", "一律不放行")
    after, before = words if new.unlisted_allow else words[::-1]
    return [_item("unlisted", new.unlisted_allow, f"未列出的账套由{before}改为{after}")]


def _defaults(old: Snapshot, new: Snapshot) -> list[dict]:
    found = []
    reach = old.unlisted_allow and new.unlisted_allow
    for key, name, label in QUOTA_FIELDS:
        before, after = getattr(old.defaults, name), getattr(new.defaults, name)
        if before != after:
            text = f"缺省{label}上限由 {_number(before)} 改为 {_number(after)}"
            found.append(_item("defaults." + key, reach and _raised(before, after), text))
    return found


def effective(snap: Snapshot, acc: str) -> tuple[set[tuple[str, str]], Operators, Limits]:
    """账套生效的放行组合 (type, op)、操作员名单和限额。"""
    account = snap.account(acc)
    if account is None:
        atoms = {("*", "*")} if snap.unlisted_allow else set()
        return atoms, Operators(), snap.defaults
    atoms = {(rule.type, op) for rule in account.rules for op in rule.ops}
    return atoms, account.operators, account.limits


def _covered(atom: tuple[str, str], rules: set[tuple[str, str]]) -> bool:
    return any(type_ in ("*", atom[0]) and op in ("*", atom[1]) for type_, op in rules)


def _accounts(old: Snapshot, new: Snapshot) -> list[dict]:
    found = []
    for acc in sorted(set(old.accounts) | set(new.accounts)):
        before, after = effective(old, acc), effective(new, acc)
        found.extend(_atoms(acc, before[0], after[0]))
        found.extend(_operators(acc, before, after))
        if before[0] and after[0]:
            found.extend(_quotas(acc, before[2], after[2]))
    return found


def _atoms(acc: str, before: set, after: set) -> list[dict]:
    found = []
    for adding, source, other in ((True, after, before), (False, before, after)):
        word, verb = ("add", "新放行") if adding else ("remove", "不再放行")
        for type_, op in sorted(source):
            if not _covered((type_, op), other):
                text = f"账套 {acc} {verb}：{type_label(type_)}（{op_label(op)}）"
                found.append(_item(f"{acc}.{word}.{type_}.{op}", adding, text))
    return found


def _operators(acc: str, before: tuple, after: tuple) -> list[dict]:
    old, new = before[1], after[1]
    if old == new:
        return []
    names = old.allow | old.deny | new.allow | new.deny
    # 代表名单里没有写到的任意操作员：取一个四个名单都没有的串。
    other = "\x01"
    while other in names:
        other += "\x01"
    names |= {other}
    newly = any(new.permits(name) and not old.permits(name) for name in names)
    text = "只允许 " + "、".join(sorted(new.allow)) if new.allow else "任何操作员"
    if new.deny:
        text += "；禁止 " + "、".join(sorted(new.deny))
    widens = newly and bool(before[0]) and bool(after[0])
    return [_item(acc + ".operators", widens, f"账套 {acc} 的操作员名单改为：{text}")]


def _quotas(acc: str, old: Limits, new: Limits) -> list[dict]:
    found = []
    for key, name, label in QUOTA_FIELDS:
        before, after = getattr(old, name), getattr(new, name)
        if before != after:
            text = f"账套 {acc} 的{label}上限由 {_number(before)} 改为 {_number(after)}"
            found.append(_item(f"{acc}.quota.{key}", _raised(before, after), text))
    return found


def _month_rules(snap: Snapshot, type_: str) -> list:
    if snap.same_month is None:
        return []
    return sorted((r for r in snap.same_month.rules if r.type == type_), key=lambda r: (r.acc, r.op))


def _month_text(rules: list) -> str:
    parts = []
    for rule in rules:
        who = "所有账套" if rule.acc == "*" else f"账套 {rule.acc} "
        parts.append(f"{who}的{op_label(rule.op)}：{_MODES[rule.mode]}")
    return "；".join(parts) or "不检查"


def _same_month(old: Snapshot, new: Snapshot) -> list[dict]:
    both = [s.same_month for s in (old, new) if s.same_month is not None]
    found = []
    for type_ in sorted({rule.type for month in both for rule in month.rules}):
        before, after = _month_rules(old, type_), _month_rules(new, type_)
        accs = {"*"} | {r.acc for r in before + after}
        ops = {"*"} | {r.op for r in before + after}
        pairs = [(_mode(old, a, type_, o), _mode(new, a, type_, o)) for a in accs for o in ops]
        if all(x == y for x, y in pairs):
            continue
        widens = any(x == "block" and y != "block" for x, y in pairs)
        text = f"跨月检查（{type_label(type_)}）由「{_month_text(before)}」改为「{_month_text(after)}」"
        found.append(_item("sameMonth." + type_, widens, text))
    return found


def _mode(snap: Snapshot, acc: str, type_: str, op: str) -> str:
    return "off" if snap.same_month is None else snap.same_month.mode(acc, type_, op)
