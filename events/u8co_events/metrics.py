"""健康检查监听上的 GET /metrics：Prometheus 文本格式 0.0.4。

数值来自监控行（health.Monitor.type_rows）、只读状态库和发布循环的计数，不写任何东西。
发布次数和失败次数只在本进程内存里，重启归零。
"""

from __future__ import annotations

from collections.abc import Iterable, Mapping, Sequence
from typing import Any, Protocol

CONTENT_TYPE = "text/plain; version=0.0.4; charset=utf-8"

Labels = tuple[tuple[str, str], ...]


class Publishing(Protocol):
    """发布循环（outbox.OutboxLoop）里指标和状态要用的部分。"""

    published: int
    failures: int

    def problems(self) -> list[str]: ...

    def head_failure(self, seq: int) -> tuple[int, str | None]: ...


def render(rows: Sequence[Mapping[str, Any]], outbox_events: int, loop: Publishing | None) -> str:
    """loop 为 None 表示发布线程还没有建好，计数都是 0。"""
    published, failures, blocked = (0, 0, 0) if loop is None else (loop.published, loop.failures, bool(loop.problems()))
    # 从没成功轮询过的类型没有样本。
    ages = [
        ((("account", row["account"]), ("type", row["type"])), row["lag_seconds"])
        for row in rows
        if row["lag_seconds"] is not None
    ]
    families = (
        ("u8co_events_published_total", "counter", "已发布的事件数", [((), published)]),
        ("u8co_events_publish_failures_total", "counter", "发布失败次数", [((), failures)]),
        ("u8co_events_outbox_events", "gauge", "出箱里还没发出的事件数", [((), outbox_events)]),
        ("u8co_events_outbox_blocked", "gauge", "发布是否卡住（1 卡住）", [((), int(blocked))]),
        ("u8co_events_poll_age_seconds", "gauge", "距上次成功轮询的秒数", ages),
    )
    return "".join(f"{line}\n" for family in families for line in _family(*family))


def _family(name: str, kind: str, help_text: str, samples: Iterable[tuple[Labels, float]]) -> Iterable[str]:
    yield f"# HELP {name} {help_text}"
    yield f"# TYPE {name} {kind}"
    for labels, value in samples:
        text = ",".join(f'{key}="{_escape(item)}"' for key, item in labels)
        yield f"{name}{{{text}}} {value}" if text else f"{name} {value}"


def _escape(value: str) -> str:
    return value.replace("\\", "\\\\").replace("\n", "\\n").replace('"', '\\"')
