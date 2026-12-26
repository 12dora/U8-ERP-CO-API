"""状态告警：给健康检查和启动检查用的纯判断，不连桥、不连 Redis。

- type_problems：某个（账套, 类型）的删除扫描失败、扫描过期（水位倒退由 health 判断，见 health._recent_resets）；
- reseed_problem：状态库是新的但 Redis 里已经有事件流（多半是状态卷丢了），拒绝悄悄重新回填。
"""

from __future__ import annotations

from collections.abc import Callable
from datetime import datetime, timedelta

from u8co_events.config import Config
from u8co_events.state import Store
from u8co_events.status import TypeStatus, parse_utc

# 扫描超过间隔的这么多倍还没成功，算过期。
SCAN_STALE_FACTOR = 3


def _scan_stale(st: TypeStatus, now: datetime, cfg: Config) -> bool:
    if cfg.delete_scan_minutes <= 0 or st.watermark is None:
        return False
    last = parse_utc(st.last_scan_at)
    if last is None:
        # 首次扫描紧跟着首轮回填；没扫成时 scan_error 会有值，这里不重复报。
        return False
    limit = timedelta(minutes=cfg.delete_scan_minutes * SCAN_STALE_FACTOR, seconds=cfg.poll_interval_seconds)
    return now - last > limit


def type_problems(st: TypeStatus, now: datetime, cfg: Config) -> list[str]:
    """一个（账套, 类型）需要人看的问题。增量轮询的延迟由 health 自己判断，这里不重复。"""
    name = f"{st.account}/{st.type}"
    problems: list[str] = []
    if st.scan_error:
        problems.append(f"{name} 删除扫描失败：{st.scan_error}")
    if _scan_stale(st, now, cfg):
        problems.append(f"{name} 删除扫描超过 {cfg.delete_scan_minutes * SCAN_STALE_FACTOR:.0f} 分钟未成功")
    return problems


def reseed_problem(cfg: Config, store: Store, stream_exists: Callable[[str], bool]) -> str | None:
    """启动前调用。返回 None 表示可以启动，否则返回拒绝启动的原因。

    stream_exists(name) 由发布端提供（Redis 用 EXISTS）；stdout 发布端传 lambda _: False。
    """
    if cfg.allow_reseed or not store.is_fresh():
        return None
    names = [cfg.redis.stream_prefix + account.acc for account in cfg.accounts]
    existing = [name for name in names if stream_exists(name)]
    if not existing:
        return None
    return (
        f"状态库为空，但 Redis 中已存在事件流 {', '.join(existing)}，可能因状态卷丢失所致。直接启动将从当前重新回填，"
        "并丢失上次水位之后的变更及发件箱中未发出的事件。确认后请在配置中设置 allow_reseed=true 并重新启动"
    )
