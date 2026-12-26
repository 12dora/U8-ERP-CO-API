"""配置文件的取值：类型、范围和未知键的检查。不合格一律抛 ConfigError。"""

from __future__ import annotations

from collections.abc import Mapping


class ConfigError(RuntimeError):
    pass


def known(sec: Mapping, keys: frozenset[str], where: str) -> None:
    extra = sorted(key for key in sec if key not in keys)
    if extra:
        raise ConfigError(f"{where} 里有不认识的键 {extra[0]!r}；可用的键：{', '.join(sorted(keys))}")


def section(data: Mapping, name: str, keys: frozenset[str]) -> Mapping:
    value = data.get(name)
    if value is None:
        return {}
    if not isinstance(value, dict):
        raise ConfigError(f"配置项 {name} 必须是对象")
    known(value, keys, "配置项 " + name)
    return value


def text(sec: Mapping, key: str, default: str, where: str) -> str:
    value = sec.get(key)
    if value is None:
        return default
    if not isinstance(value, str):
        raise ConfigError(f"配置项 {where} 必须是字符串")
    return value.strip()


def flag(sec: Mapping, key: str, default: bool, where: str) -> bool:
    value = sec.get(key)
    if value is None:
        return default
    if not isinstance(value, bool):
        raise ConfigError(f"配置项 {where} 必须是 true 或 false")
    return value


def number(sec: Mapping, key: str, default: float, bounds: tuple[float, float], where: str) -> float:
    value = sec.get(key)
    if value is None:
        return default
    # bool 是 int 的子类，要单独挡掉。
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ConfigError(f"配置项 {where} 必须是数字")
    low, high = bounds
    if not low <= value <= high:
        raise ConfigError(f"配置项 {where} 必须在 {low:g} 到 {high:g} 之间")
    return float(value)


def integer(sec: Mapping, key: str, default: int, bounds: tuple[int, int], where: str) -> int:
    value = sec.get(key)
    if value is not None and (isinstance(value, bool) or not isinstance(value, int)):
        raise ConfigError(f"配置项 {where} 必须是整数")
    return int(number(sec, key, default, bounds, where))


def file_path(value: str, where: str) -> str:
    if not value:
        raise ConfigError(f"缺少配置项 {where}")
    if "\0" in value:
        raise ConfigError(f"配置项 {where} 不是合法路径")
    return value
