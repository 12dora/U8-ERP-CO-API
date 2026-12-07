"""stdio 方式的多个 U8 身份：工具参数 as 选身份、只读身份、结果标注、--check 检查。

u8 段是默认身份，identities 里是其余身份。只配了默认身份时不加 as 参数，工具定义和请求与没有这个功能时一致。
"""

from __future__ import annotations

from collections.abc import Iterator
from contextlib import contextmanager
from contextvars import ContextVar

from u8co_mcp import report_uap
from u8co_mcp.app_errors import local_failure
from u8co_mcp.config import Config, ConfigError, U8Config, read_password

AS = "as"
WRITE_TOOL = "u8_write"
# 用 U8 登录的工具：带 as 参数、结果带 as。u8_mgmt_* 有自己的各账套登录，不在其内。
LOGIN_TOOLS = ("u8_describe", "u8_read", WRITE_TOOL, "u8_resolve", "u8_idempotency_get", report_uap.NAME)
# 本次调用选定的身份：各工具处理函数构造登录时取它，不必把身份一路传下去；按调用隔离。
_ACTING: ContextVar[U8Config | None] = ContextVar("u8co_acting_identity", default=None)


@contextmanager
def acting(who: U8Config | None) -> Iterator[None]:
    mark = _ACTING.set(who)
    try:
        yield
    finally:
        _ACTING.reset(mark)


def acting_identity() -> U8Config | None:
    """本次调用选定的身份；None 表示默认身份（u8 段）。"""
    return _ACTING.get()


def all_identities(config: Config | None) -> tuple[U8Config, ...]:
    """默认身份在前。没有 u8 段，或 incoming（托管方式从不用本服务的 U8 登录）时为空。"""
    if config is None or config.u8 is None or config.token.type == "incoming":
        return ()
    return (config.u8, *config.identities)


def _label_text(people: tuple[U8Config, ...]) -> str:
    parts = [
        f"{p.name}：{p.label}（{p.acc} / {p.operator}）" if p.label else f"{p.name}（{p.acc} / {p.operator}）"
        for p in people
    ]
    return f"U8 身份，缺省 {people[0].name}。" + "；".join(parts)


def with_identities(tools: list[dict], config: Config | None) -> list[dict]:
    """按身份配置调整工具列表：身份全部只读时不列 u8_write；有两个以上身份时给用 U8 登录的工具加 as。
    不改传入的工具定义，返回的是副本。"""
    people = all_identities(config)
    if not people:
        return tools
    writable = [p.name for p in people if not p.read_only]
    text = _label_text(people)
    out = []
    for tool in tools:
        name = tool["name"]
        if name == WRITE_TOOL and not writable:
            continue
        if len(people) > 1 and name in LOGIN_TOOLS:
            names = writable if name == WRITE_TOOL else [p.name for p in people]
            schema = tool["inputSchema"]
            prop = {"type": "string", "enum": names, "description": text}
            tool = dict(tool, inputSchema=dict(schema, properties=dict(schema["properties"], **{AS: prop})))
        out.append(tool)
    return out


def choose(config: Config | None, name: str, args: dict) -> tuple[U8Config | None, dict]:
    """取出调用选定的身份（缺省 u8 段）并去掉 as 参数；不用 U8 登录的工具返回 (None, args)。"""
    people = all_identities(config)
    if name not in LOGIN_TOOLS or not people:
        return None, args
    args = dict(args)
    wanted = args.pop(AS, None)
    who = people[0] if wanted is None else next((p for p in people if p.name == wanted), None)
    if who is None:
        raise local_failure("bad_arguments", f"没有这个身份，可用：{'、'.join(p.name for p in people)}", field=AS)
    if name == WRITE_TOOL and who.read_only:
        failure = local_failure("read_only", f"身份 {who.name} 只读，不能调用写路由")
        failure.payload = tag(failure.payload, config, who)
        raise failure
    return who, args


def tag(payload: dict, config: Config | None, who: U8Config | None) -> dict:
    """配了多个身份时，在结果里写明是哪个身份调的。"""
    if who is None or len(all_identities(config)) < 2:
        return payload
    return dict(payload, **{AS: who.name})


def check_report(config: Config) -> tuple[list[str], bool]:
    """--check 用：每个身份一行（名称 账套/操作员，只读加「只读」），并确认口令能读到。不登录，不输出口令。"""
    lines, ok = [], True
    for who in all_identities(config):
        line = f"{who.name} {who.acc}/{who.operator}" + (" 只读" if who.read_only else "")
        try:
            read_password(who, use_env=who is config.u8)
        except ConfigError as exc:
            ok = False
            line += f"：口令不可用（{exc}）"
        lines.append(line)
    return lines, ok
