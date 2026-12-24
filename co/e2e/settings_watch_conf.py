"""设置变更监视的配置和状态文件。不连接服务器，不读 e2e 通道配置（通道配置的核对在 settings_watch.py）。

配置文件缺省 ~/.config/u8co/settings-watch.json，可用环境变量 U8CO_SETTINGS_WATCH_CONFIG 或 --config 换一份；
样例见 co/e2e/settings-watch.example.json。真实的账套号、地址、凭证路径只写在这份本机文件里，不进仓库。
"""

from __future__ import annotations

import json
import os
import re
import tempfile
from dataclasses import dataclass
from pathlib import Path

from co.e2e import settings_parse as sp
from co.e2e.settings_parse import ConfigError

ENV_PATH = "U8CO_SETTINGS_WATCH_CONFIG"
DEFAULT_PATH = "~/.config/u8co/settings-watch.json"

_TOP_KEYS = frozenset(("accounts", "state_file", "cases", "kuma_push_url", "watchdog_min", "estimate_min", "perm_check"))
_ACCOUNT_KEYS = frozenset(("bridge_url", "secret_file", "lanes"))
_PERM_KEYS = frozenset(("api_url", "token_file", "operators"))
_PERM_OPERATOR_KEYS = frozenset(("accounts", "operator", "operations"))
_ACC = re.compile(r"^\d{3}\Z")
_URL = re.compile(r"^https?://[A-Za-z0-9.-]{1,253}(:\d{1,5})?(/[^\s?#]*)?\Z")


@dataclass(frozen=True)
class AccountWatch:
    """一个被监视的账套：读它的桥（桥服务密钥签名的只读 GET，不用操作员口令）和用它的副本做验证的测试通道配置文件。"""

    acc: str
    bridge_url: str
    secret_file: str
    lanes: tuple[str, ...]


@dataclass(frozen=True)
class PermOperator:
    """权限自检清单的一项：在这些账套上检查该操作员能否做这些操作。"""

    accounts: tuple[str, ...]
    operator: str
    operations: tuple[str, ...]


@dataclass(frozen=True)
class PermCheckConf:
    """操作员权限自检所调的 u8co-api、访问令牌文件（信任项须有 perm_evaluate: true）和写明的操作员清单。"""

    api_url: str
    token_file: str
    operators: tuple[PermOperator, ...] = ()


@dataclass(frozen=True)
class WatchConf:
    accounts: tuple[AccountWatch, ...]
    state_file: str
    cases: tuple[str, ...]
    kuma_push_url: str = ""
    # 会话看门狗分钟数和预计用时；None 取各通道配置里的值。
    watchdog_min: int | None = None
    estimate_min: int | None = None
    # 没配时不做操作员权限自检。
    perm_check: PermCheckConf | None = None


def config_path(flag: str = "") -> Path:
    return Path(flag or os.environ.get(ENV_PATH) or DEFAULT_PATH).expanduser()


def _text(sec: dict, key: str, where: str) -> str:
    value = sec.get(key)
    if not isinstance(value, str) or value.strip() == "":
        raise ConfigError(f"{where} 缺少 {key}（非空字符串）")
    return value.strip()


def _local(value: str) -> str:
    return str(Path(value).expanduser())


def _bridge_url(value: str, where: str) -> str:
    if _URL.fullmatch(value) is None or not value.rstrip("/").endswith("/u8co"):
        raise ConfigError(f"{where}.bridge_url 必须形如 http://主机:端口/u8co")
    return value.rstrip("/")


def _minutes(sec: dict, key: str, low: int, high: int) -> int | None:
    value = sec.get(key)
    if value is None:
        return None
    if type(value) is not int or not low <= value <= high:
        raise ConfigError(f"{key} 必须是 {low} 到 {high} 之间的整数")
    return value


def _lanes(sec: dict, where: str) -> tuple[str, ...]:
    raw = sec.get("lanes")
    if not isinstance(raw, list) or not raw or not all(isinstance(item, str) and item.strip() for item in raw):
        raise ConfigError(f"{where}.lanes 必须是非空的通道配置文件路径列表")
    lanes = tuple(_local(item.strip()) for item in raw)
    if len(set(lanes)) != len(lanes):
        raise ConfigError(f"{where}.lanes 里有重复的通道")
    return lanes


def _account(acc: str, sec: object) -> AccountWatch:
    where = f"accounts.{acc}"
    if _ACC.fullmatch(acc) is None:
        raise ConfigError("accounts 的键必须是 3 位账套号")
    if not isinstance(sec, dict):
        raise ConfigError(f"{where} 必须是对象")
    sp.known(sec, _ACCOUNT_KEYS, where)
    return AccountWatch(
        acc,
        _bridge_url(_text(sec, "bridge_url", where), where),
        _local(_text(sec, "secret_file", where)),
        _lanes(sec, where),
    )


def _cases(raw: object, known_names: tuple[str, ...]) -> tuple[str, ...]:
    if not isinstance(raw, list) or not raw or not all(isinstance(item, str) for item in raw):
        raise ConfigError("cases 必须是非空的用例名列表")
    names = tuple(item.strip() for item in raw)
    if len(set(names)) != len(names):
        raise ConfigError("cases 里有重复的用例名")
    missing = [name for name in names if name not in set(known_names)]
    if missing:
        raise ConfigError("cases 里有未知用例 " + ",".join(missing))
    return names


def _kuma(value: object) -> str:
    if value is None or value == "":
        return ""
    if not isinstance(value, str) or _URL.fullmatch(value.split("?", 1)[0]) is None:
        raise ConfigError("kuma_push_url 必须是 http(s) 地址")
    return value


def operator_key(code: str) -> str:
    """比较操作员编码用的键：U8 的操作员编码不分大小写。"""
    return code.lower()


def _strings(sec: dict, key: str, where: str) -> tuple[str, ...]:
    raw = sec.get(key)
    if not isinstance(raw, list) or not raw or not all(isinstance(item, str) and item.strip() for item in raw):
        raise ConfigError(f"{where}.{key} 必须是非空的字符串列表")
    values = tuple(item.strip() for item in raw)
    if len(set(values)) != len(values):
        raise ConfigError(f"{where}.{key} 里有重复项")
    return values


def _perm_operator(value: object, where: str) -> PermOperator:
    if not isinstance(value, dict):
        raise ConfigError(f"{where} 必须是对象：{{accounts, operator, operations}}")
    sp.known(value, _PERM_OPERATOR_KEYS, where)
    accounts = _strings(value, "accounts", where)
    if not all(_ACC.fullmatch(acc) for acc in accounts):
        raise ConfigError(f"{where}.accounts 只能是 3 位账套号")
    return PermOperator(accounts, _text(value, "operator", where), _strings(value, "operations", where))


def _perm_operators(value: object) -> tuple[PermOperator, ...]:
    if value is None:
        return ()
    if not isinstance(value, list) or not value:
        raise ConfigError("perm_check.operators 必须是非空列表")
    entries = tuple(_perm_operator(item, f"perm_check.operators[{index}]") for index, item in enumerate(value))
    seen: set[tuple[str, str]] = set()
    for index, entry in enumerate(entries):
        for acc in entry.accounts:
            key = (acc, operator_key(entry.operator))
            if key in seen:
                raise ConfigError(f"perm_check.operators[{index}] 与前面的项重复：账套 {acc} 的同一操作员只能写一项")
            seen.add(key)
    return entries


def _perm_check(value: object) -> PermCheckConf | None:
    if value is None:
        return None
    if not isinstance(value, dict):
        raise ConfigError("perm_check 必须是对象：{api_url, token_file, operators（可选）}")
    sp.known(value, _PERM_KEYS, "perm_check")
    url = _text(value, "api_url", "perm_check")
    if _URL.fullmatch(url) is None:
        raise ConfigError("perm_check.api_url 必须是 http(s) 地址")
    token_file = _local(_text(value, "token_file", "perm_check"))
    return PermCheckConf(url, token_file, _perm_operators(value.get("operators")))


def parse(data: object, known_names: tuple[str, ...]) -> WatchConf:
    if not isinstance(data, dict):
        raise ConfigError("监视配置必须是 JSON 对象")
    sp.known(data, _TOP_KEYS, "监视配置")
    raw = data.get("accounts")
    if not isinstance(raw, dict) or not raw:
        raise ConfigError("accounts 必须是非空对象：{账套号: {bridge_url, secret_file, lanes}}")
    return WatchConf(
        accounts=tuple(_account(acc, sec) for acc, sec in raw.items()),
        state_file=_local(_text(data, "state_file", "监视配置")),
        cases=_cases(data.get("cases"), known_names),
        kuma_push_url=_kuma(data.get("kuma_push_url")),
        watchdog_min=_minutes(data, "watchdog_min", 10, 120),
        estimate_min=_minutes(data, "estimate_min", 1, 240),
        perm_check=_perm_check(data.get("perm_check")),
    )


def load(path: Path, known_names: tuple[str, ...]) -> WatchConf:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except FileNotFoundError:
        raise ConfigError("没有监视配置文件：" + str(path) + "（样例 co/e2e/settings-watch.example.json）") from None
    except (OSError, json.JSONDecodeError) as exc:
        raise ConfigError("监视配置读不了或不是 JSON：" + type(exc).__name__) from None
    return parse(data, known_names)


def lane_problem(acc: str, cfg: object) -> str:
    """通道配置能不能当账套 acc 的验证通道：要拒绝就返回中文说明，否则返回空串。

    通道的账套必须不是被监视的正式账套，且正式账套写在通道的 account.denied 里（测试工具从不碰它）。
    """
    account = str(getattr(cfg, "account", ""))
    denied = tuple(getattr(cfg, "denied", ()))
    if account == acc:
        return f"通道的测试账套与被监视的账套相同（{acc}）"
    if acc not in denied:
        return f"被监视的账套 {acc} 必须写在通道配置的 account.denied 里"
    return ""


def load_state(path: Path) -> dict:
    """状态文件：{"accounts": {账套号: {"parts": {部分: 哈希}, "checked_at": ..., "result": ..., "manual": [未同步的部分]}}}。没有文件就是空状态。"""
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except FileNotFoundError:
        return {"accounts": {}}
    except (OSError, json.JSONDecodeError) as exc:
        raise ConfigError("状态文件读不了或不是 JSON：" + type(exc).__name__) from None
    accounts = data.get("accounts") if isinstance(data, dict) else None
    if not isinstance(accounts, dict):
        raise ConfigError("状态文件格式不对（缺少 accounts 对象）")
    return {"accounts": accounts}


def save_state(path: Path, state: dict) -> None:
    """原子写：先写同目录临时文件再替换，权限 0600。"""
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp = tempfile.mkstemp(prefix=path.name + ".", dir=str(path.parent))
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as handle:
            handle.write(json.dumps(state, ensure_ascii=False, indent=2, sort_keys=True) + "\n")
        os.chmod(tmp, 0o600)
        os.replace(tmp, path)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


def acknowledge(state: dict, acc: str = "") -> list[str]:
    """人工同步完结构类变化后确认：清掉「需人工同步」的待办（acc 为空表示全部账套）。返回被清掉待办的账套号。"""
    cleared = []
    for key, entry in state["accounts"].items():
        if (not acc or key == acc) and isinstance(entry, dict) and entry.get("manual"):
            entry["manual"] = []
            cleared.append(key)
    return cleared
