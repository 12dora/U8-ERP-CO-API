"""客户端方法与离线工具：账套设置指纹（meta/settings_fingerprint）、单据画像（meta/parity_profile）与画像对比。"""

from __future__ import annotations

import datetime as dt
import json
import re
import urllib.parse
from pathlib import Path
from typing import Any

# 与 api/u8co_api/co_models_parity_profile.py、co/client/tests/fixtures/parity_sets.json 镜像一致。
PARITY_PROFILE_ROUTES = ("dispatch_from_order", "invoice_from_dispatch")
SETTINGS_FINGERPRINT_PARTS = (
    "sales-ref-views",
    "sales-extradefine-cols",
    "sales-voucher-templates",
    "sales-voucher-template-texts",
    "sales-voucher-defaults",
    "sa-voucher-field-config",
    "sa-refer-fill-config",
    "sa-voucher-cell-check",
    "sa-field-exch",
    "acc-options",
    "aa-agreement",
    "bank",
)

_ACC = re.compile(r"^\d{3}\Z")
_MAX_EXCLUDE = 5000
_MAX_DETAIL_LIMIT = 1000
_ID_MAX = 2147483647
_EXCLUDE_FILE_MAX = 512 * 1024
_PROFILE_FILE_MAX = 2 * 1024 * 1024


def _check_acc(acc: str) -> str:
    if type(acc) is not str or _ACC.fullmatch(acc) is None:
        raise ValueError("账套号必须是 3 位数字")
    return acc


def _check_date(value: str, label: str) -> str:
    if type(value) is not str:
        raise ValueError(f"{label} 必须是 yyyy-MM-dd 日期")
    try:
        parsed = dt.date.fromisoformat(value)
    except ValueError as exc:
        raise ValueError(f"{label} 必须是 yyyy-MM-dd 日期") from exc
    if parsed.isoformat() != value:
        raise ValueError(f"{label} 必须是 yyyy-MM-dd 日期")
    return value


def _check_exclude_ids(ids: list[int] | None) -> list[int] | None:
    if ids is None:
        return None
    if not isinstance(ids, list):
        raise ValueError("exclude_ids 必须是整数列表")
    if len(ids) > _MAX_EXCLUDE:
        raise ValueError(f"exclude_ids 最多 {_MAX_EXCLUDE} 个")
    out: list[int] = []
    seen: set[int] = set()
    for item in ids:
        if type(item) is not int or item < 1 or item > _ID_MAX:
            raise ValueError("exclude_ids 每项必须是正整数")
        if item not in seen:
            seen.add(item)
            out.append(item)
    return out


def _fingerprint_qs(acc: str, detail: dict[str, Any] | None) -> str:
    pairs: list[tuple[str, str]] = [("acc", _check_acc(acc))]
    if not detail:
        return urllib.parse.urlencode(pairs)
    if not isinstance(detail, dict):
        raise ValueError("detail 必须是字典")
    if detail.get("detail") is False:
        return urllib.parse.urlencode(pairs)
    part = detail.get("part")
    if type(part) is not str or part not in SETTINGS_FINGERPRINT_PARTS:
        raise ValueError("detail 模式必须指定合法的 part")
    pairs.append(("detail", "1"))
    pairs.append(("part", part))
    _append_paging(pairs, detail.get("offset"), detail.get("limit"))
    return urllib.parse.urlencode(pairs)


def _append_paging(pairs: list[tuple[str, str]], offset: Any, limit: Any) -> None:
    if offset is not None:
        if type(offset) is not int or offset < 0:
            raise ValueError("offset 必须是非负整数")
        pairs.append(("offset", str(offset)))
    if limit is not None:
        if type(limit) is not int or not 1 <= limit <= _MAX_DETAIL_LIMIT:
            raise ValueError(f"limit 必须是 1 到 {_MAX_DETAIL_LIMIT} 的整数")
        pairs.append(("limit", str(limit)))


def parse_exclude_file(path: str) -> list[int]:
    """读取每行一个单据主键的排除列表文件（忽略空行和 # 注释，去重，上限 5000）。"""
    raw = Path(path).read_bytes()
    if len(raw) > _EXCLUDE_FILE_MAX:
        raise ValueError("exclude 文件超过 512 KiB")
    text = raw.decode("utf-8")
    ids: list[int] = []
    seen: set[int] = set()
    for lineno, line in enumerate(text.splitlines(), 1):
        token = line.split("#", 1)[0].strip()
        if not token:
            continue
        if not token.isascii() or not token.isdecimal():
            raise ValueError(f"exclude 文件第 {lineno} 行不是正整数：{token}")
        num = int(token)
        if num < 1 or num > _ID_MAX:
            raise ValueError(f"exclude 文件第 {lineno} 行主键超出范围：{num}")
        if num not in seen:
            seen.add(num)
            ids.append(num)
    if len(ids) > _MAX_EXCLUDE:
        raise ValueError(f"exclude 文件最多 {_MAX_EXCLUDE} 个主键")
    return ids


def load_profile_file(path: str) -> dict[str, Any]:
    raw = Path(path).read_bytes()
    if len(raw) > _PROFILE_FILE_MAX:
        raise ValueError("画像文件超过 2 MiB")
    data = json.loads(raw.decode("utf-8"))
    if not isinstance(data, dict) or not isinstance(data.get("columns"), dict):
        raise ValueError(f"不是有效的单据画像 JSON：{path}")
    return data


def _fmt_counts(counts: dict[str, Any] | None) -> str:
    if not isinstance(counts, dict):
        return ""
    parts = [f"{k}={counts.get(k, 0)}" for k in ("SAME", "DIFF", "TARGET_NULL", "SOURCE_NULL", "BOTH_NULL")]
    return " ".join(parts)


def diff_profiles(old: dict[str, Any], new: dict[str, Any]) -> str:
    """比较新旧两份单据画像，返回可读的中文变更清单。"""
    old_cols = old.get("columns") or {}
    new_cols = new.get("columns") or {}
    lines = _diff_header(old, new)
    changed, added, removed = _partition_changes(old_cols, new_cols)
    if not changed and not added and not removed:
        lines.append("无分类或列变更。")
    _append_section(lines, f"分类变更（{len(changed)} 列）：", changed)
    _append_section(lines, f"新增列（{len(added)} 列）：", added)
    _append_section(lines, f"移除列（{len(removed)} 列）：", removed)
    lines.extend(_skip_lines(old.get("skipped"), new.get("skipped")))
    return "\n".join(lines) + "\n"


def _skip_lines(old: Any, new: Any) -> list[str]:
    """新画像生效后生单会停止照搬的列（桥已排除受保护的列）及与旧画像的差别，供确认的人核对。"""
    if not isinstance(new, list):
        return ["新画像没有「停止照搬的列」清单（请用当前版本重新生成）。"]
    now = sorted(str(item) for item in new)
    before = {str(item) for item in old} if isinstance(old, list) else set()
    lines = [f"生效后停止照搬的列（{len(now)} 列）：" + ("、".join(now) if now else "无")]
    if isinstance(old, list):
        lines.extend(_skip_change(sorted(set(now) - before), "新增停止照搬"))
        lines.extend(_skip_change(sorted(before - set(now)), "恢复照搬"))
    return lines


def _skip_change(items: list[str], title: str) -> list[str]:
    return [f"  {title}：" + "、".join(items)] if items else []


def _diff_header(old: dict[str, Any], new: dict[str, Any]) -> list[str]:
    route_old = old.get("route", "?")
    route_new = new.get("route", "?")
    w_old = old.get("window") or {}
    w_new = new.get("window") or {}
    lines = [
        f"单据画像对比：{route_old}" + (f" -> {route_new}" if route_old != route_new else ""),
        f"  旧窗口：{w_old.get('date_from', '?')}..{w_old.get('date_to', '?')}（n_docs={old.get('n_docs', '?')}）",
        f"  新窗口：{w_new.get('date_from', '?')}..{w_new.get('date_to', '?')}（n_docs={new.get('n_docs', '?')}）",
    ]
    return lines


def _partition_changes(old_cols: dict[str, Any], new_cols: dict[str, Any]) -> tuple[list[str], list[str], list[str]]:
    changed: list[str] = []
    added: list[str] = []
    removed: list[str] = []
    for col in sorted(set(old_cols) | set(new_cols)):
        if col not in old_cols:
            nc = new_cols[col]
            added.append(f"  + {col}: {nc.get('class', '?')} ({_fmt_counts(nc.get('counts'))})")
        elif col not in new_cols:
            oc = old_cols[col]
            removed.append(f"  - {col}: {oc.get('class', '?')} ({_fmt_counts(oc.get('counts'))})")
        else:
            oc, nc = old_cols[col], new_cols[col]
            if oc.get("class") != nc.get("class"):
                changed.append(
                    f"  ~ {col}: {oc.get('class', '?')} -> {nc.get('class', '?')} "
                    f"(旧 {_fmt_counts(oc.get('counts'))} | 新 {_fmt_counts(nc.get('counts'))})"
                )
    return changed, added, removed


def _append_section(lines: list[str], title: str, items: list[str]) -> None:
    if not items:
        return
    lines.append(title)
    lines.extend(items)


class U8CoParityProfileMixin:
    """并入 U8CoClient：账套设置指纹与单据画像方法。"""

    def settings_fingerprint(self, acc: str, detail: dict[str, Any] | None = None) -> dict[str, Any]:
        qs = _fingerprint_qs(acc, detail)
        return self._call("GET", f"/v1/meta/settings_fingerprint?{qs}", None, signed=True)

    def parity_profile(
        self,
        call: Any,
        route: str,
        window: tuple[str, str],
        exclude_ids: list[int] | None = None,
    ) -> dict[str, Any]:
        if route not in PARITY_PROFILE_ROUTES:
            raise ValueError("route 必须是 dispatch_from_order 或 invoice_from_dispatch")
        if not isinstance(window, tuple) or len(window) != 2:
            raise ValueError("window 必须是 (date_from, date_to)")
        date_from = _check_date(window[0], "date_from")
        date_to = _check_date(window[1], "date_to")
        if date_from > date_to:
            raise ValueError("date_from 不能晚于 date_to")
        fields: dict[str, Any] = {
            "acc": call.acc,
            "year": call.year,
            "operator": call.operator,
            "password": call.password,
            "date": call.date,
            "route": route,
            "date_from": date_from,
            "date_to": date_to,
        }
        cleaned = _check_exclude_ids(exclude_ids)
        if cleaned is not None:
            fields["exclude_ids"] = cleaned
        return self.call("/v1/meta/parity_profile", fields)
