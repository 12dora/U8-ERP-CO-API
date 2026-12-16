"""正式桥保护：禁止普通回归、调试会话和分片任务部署、启停或托管正式桥。

规则只在本模块定义：从独立配置文件（环境变量 U8CO_RELEASE_CONFIG，缺省 ~/.config/u8co/release.json，
格式同通道配置）读出正式服务器和桥标识。
- 未设置环境变量且缺省文件不存在 → 不做限制；
- 环境变量显式设为空串（""） → 显式禁用保护（供测试隔离本机配置）；
- 环境变量显式设为非空路径但文件不存在，或配置文件加载失败 → 直接报错（fail closed）。
只有 co.e2e.release 在 release_scope() 内允许操作正式桥。
"""

from __future__ import annotations

import os
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path

from co.e2e.lane import fingerprint, same_server
from co.e2e.settings import ConfigError, E2EConfig, load_lane

ENV_RELEASE_CONFIG = "U8CO_RELEASE_CONFIG"
DEFAULT_RELEASE_CONFIG = "~/.config/u8co/release.json"
DISABLED_SENTINEL = ""

_in_release = False


def release_config_path() -> Path:
    raw = os.environ.get(ENV_RELEASE_CONFIG)
    if raw:
        return Path(raw).expanduser()
    return Path(DEFAULT_RELEASE_CONFIG).expanduser()


def _load_required(target: Path, source: str = "") -> E2EConfig:
    if not target.exists() and not target.is_symlink():
        raise ConfigError(f"找不到正式桥配置 {target}{source}")
    return load_lane(target)


def load_protected(path: Path | None = None) -> E2EConfig | None:
    if path is not None:
        return _load_required(path)
    raw = os.environ.get(ENV_RELEASE_CONFIG)
    if raw is not None:
        if raw == DISABLED_SENTINEL:
            return None
        return _load_required(Path(raw).expanduser(), f"（由 {ENV_RELEASE_CONFIG} 指定）")
    target = Path(DEFAULT_RELEASE_CONFIG).expanduser()
    if not target.exists() and not target.is_symlink():
        return None
    return load_lane(target)


_PATH_KEYS = frozenset(("bridge_root", "remote_root"))
_PROTECTED_KEYS = ("service_name", "bridge_root", "bridge_port", "remote_root", "task_prefix")


def _norm_key(key: str, value: str) -> str:
    low = value.strip().lower()
    return low.rstrip("\\/") if key in _PATH_KEYS else low


def targets_protected(cfg: E2EConfig, protected: E2EConfig) -> bool:
    left = fingerprint(cfg)
    right = fingerprint(protected)
    same = {key for key in _PROTECTED_KEYS if _norm_key(key, left[key]) == _norm_key(key, right[key])}
    if {"service_name", "bridge_root"} <= same:
        return True
    if not same_server(cfg, protected):
        return False
    return bool(same)


@contextmanager
def release_scope() -> Iterator[None]:
    """只在 co.e2e.release 部署正式桥期间放行，退出时恢复原状态。"""
    global _in_release
    previous = _in_release
    _in_release = True
    try:
        yield
    finally:
        _in_release = previous


def assert_unprotected(cfg: E2EConfig) -> None:
    if _in_release:
        return
    protected = load_protected()
    if protected is None:
        return
    if targets_protected(cfg, protected):
        raise RuntimeError(
            f"目标是正式桥（服务 {protected.service_name}）：正式桥只能用 python -m co.e2e.release 部署"
        )
