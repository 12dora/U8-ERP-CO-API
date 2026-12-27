"""setup --check：按目录里的设置核对文件、调用方密钥、桥的连通与时钟、账套名单、登录。只读，不写任何文件。"""

from __future__ import annotations

import http.client
import json
import os
import stat
from dataclasses import dataclass
from urllib.parse import urlsplit

from u8co_api import keys_cli, managed_dir, setup_dir
from u8co_api.bridge_state import (
    CLOCK_LIMIT,
    CLOCK_NOTICE,
    REFUSED_CAUSE,
    UNHEALTHY_TEXT,
    UNREACHABLE_CHECK,
    clock_refused_text,
    clock_text,
    skew_of,
)
from u8co_api.caller_keys_file import KeyFileError
from u8co_api.caller_keys_store import load_document
from u8co_api.co_bridge import is_auth_failed
from u8co_api.co_client import CoBridge, route_name
from u8co_api.co_clock import login_defaults, set_zone
from u8co_api.config import BridgeRoute, bridge_url_error, parse_bridge_routes, parse_zone
from u8co_api.errors import ApiError
from u8co_api.jwks import LOOPBACK_HOSTS
from u8co_api.private_file import exposed
from u8co_api.setup_dir import COMPOSE, SERVICE_UID, Layout, SetupError, read_bytes, read_env
from u8co_api.setup_templates import push_secret_ok, push_url_ok
from u8co_api.trust import TrustError, check_entry, check_unique, env_entries, parse_rows
from u8co_api.write_policy import decode
from u8co_api.write_policy_manage import Refused, snapshot_of
from u8co_api.write_policy_parse import PolicyError

OK, WARN, FAIL = "通过", "警告", "失败"
# 桥没有任何可用的数据库连接时账套清单的错误说明（co/bridge/src/AccConnStore.cs 的 ResolveSqlClient）。
NO_CONNECTION = "该账套尚无可用数据库连接，请先登录该账套或配置 sql.json"
_NO_CONNECTION_REASON = "no_connection"
_SIMULATED = "指向模拟桥（只供开发，不读写 U8）：确实要用时加 --allow-simulated"


@dataclass(frozen=True)
class Item:
    level: str
    text: str


@dataclass(frozen=True)
class Target:
    """服务会用到的一个桥和走它的账套：缺省桥的 name 是 U8CO_BRIDGE_URL，分流桥是 routes[序号]。"""

    name: str
    url: str
    secret_file: str
    accounts: tuple[str, ...]


def targets(found: Layout, env: dict) -> list[Target]:
    """分流桥文件有问题时抛 SetupError：服务会因此启动不了。"""
    accounts = [acc.strip() for acc in env.get("U8CO_ACCOUNTS", "").split(",") if acc.strip()]
    routed = [
        Target(f"分流桥 {route_name(index)}", one.url.rstrip("/"), one.secret, one.accounts)
        for index, one in enumerate(_routes(found, env, tuple(accounts)))
    ]
    taken = {acc for one in routed for acc in one.accounts}
    url = env.get("U8CO_BRIDGE_URL", "").rstrip("/")
    secret = _effective(found, env, "U8CO_BRIDGE_SECRET_FILE")
    return [Target("U8CO_BRIDGE_URL", url, secret, tuple(acc for acc in accounts if acc not in taken)), *routed]


def _routes(found: Layout, env: dict, accounts: tuple[str, ...]) -> tuple[BridgeRoute, ...]:
    """按服务的规则读分流桥文件；各项的 secret 是这里能读的密钥文件路径。"""
    value = env.get(managed_dir.ROUTES, "")
    if not value:
        return ()
    rel = managed_dir.relative(found, value)
    if rel is None or not managed_dir.is_managed(rel):
        raise SetupError(f"{managed_dir.ROUTES} 指向 {value}，不在部署目录的 config/ 里，走分流桥的账套没有核对")
    data = read_bytes(found, _on_disk(found, value))
    if data is None:
        raise SetupError(f"{managed_dir.ROUTES} 指向的文件 {value} 不存在")
    try:
        return parse_bridge_routes(data.decode("utf-8"), accounts, lambda _where, path: _on_disk(found, path))
    except UnicodeDecodeError:
        raise SetupError(f"{managed_dir.ROUTES}: 不是 UTF-8 文本") from None
    except SystemExit as exc:
        raise SetupError(str(exc)) from None


def run(found: Layout, login: tuple[str, str, str] | None = None, allow_simulated: bool = False) -> list[Item]:
    env = read_env(found)
    if not env:
        return [Item(FAIL, f"{found.env} 不存在或是空的，先运行 u8co-api setup")]
    secret_path = _effective(found, env, "U8CO_BRIDGE_SECRET_FILE")
    items = _files(found, env, secret_path)
    items += _keys(found, env) + _documents(found, env)
    try:
        bridges = targets(found, env)
    except SetupError as exc:
        return [*items, Item(FAIL, str(exc)), *_events(found, env)]
    for one in bridges:
        reach = _reach(found, one, allow_simulated)
        items += reach
        if reach[-1].level != FAIL:
            items += _signed(found, env, one, login)
    if login and not any(login[0] in one.accounts for one in bridges):
        items.append(Item(FAIL, f"登录测试没有做：账套 {login[0]} 不在 U8CO_ACCOUNTS 里"))
    return items + _events(found, env)


def _effective(found: Layout, env: dict, setting: str) -> str:
    """服务实际用的文件：按设置找，没设的按标准位置。"""
    value = managed_dir.file_settings(found, env).get(setting, "")
    return _on_disk(found, value) if value else found.path(*managed_dir.FIXED[setting].split("/"))


def _on_disk(found: Layout, value: str) -> str:
    """服务看到的路径 → 这里能读的路径；不在部署目录里的原样返回。"""
    rel = managed_dir.relative(found, value) if value else None
    return found.path(*rel.split("/")) if rel else value


def _secret(found: Layout, path: str) -> str:
    try:
        value = (read_bytes(found, path) or b"").decode("ascii", "replace").strip()
    except SetupError:
        return ""
    return value if len(value) == 64 and not set(value) - set("0123456789abcdef") else ""


def _files(found: Layout, env: dict, secret_path: str) -> list[Item]:
    items = []
    if found.runtime == COMPOSE and not os.path.isfile(found.compose):
        items.append(Item(FAIL, "缺少 compose.yml，重新运行 setup 生成"))
    if not _secret(found, secret_path):
        items.append(Item(FAIL, f"桥共享密钥 {secret_path} 缺失、无法读取或非 64 位小写十六进制"))
    else:
        items += _ownership(found, secret_path)
    accounts = env.get("U8CO_ACCOUNTS", "")
    items.append(Item(OK, f"开放账套 {accounts}") if accounts else Item(FAIL, ".env 没有 U8CO_ACCOUNTS"))
    return items


def _ownership(found: Layout, path: str) -> list[Item]:
    if os.name == "nt":
        return []
    name = os.path.relpath(path, found.root)
    if found.runtime == COMPOSE:
        if os.stat(path).st_uid == SERVICE_UID:
            return []
        return [Item(FAIL, f"{name} 不属于服务账户，服务无法读取：请以 root 重新运行 setup（docker run 加 --user 0）")]
    with open(path, "rb") as handle:
        wide = exposed(handle.fileno())
    return [Item(WARN, f"{name} 对其他账户开放，应为 0400 或 0600")] if wide else []


def _service_uid(found: Layout) -> int | None:
    """服务账户。直接部署没给 --owner 时是当前账户；以 root 运行则认不出来，为 None。"""
    if found.runtime == COMPOSE:
        return SERVICE_UID
    if found.service:
        return found.service[0]
    return setup_dir.euid() or None


def _private_for_service(found: Layout, path: str) -> list[Item]:
    """事件服务要读的私密文件：服务账户读得了，别的账户没有任何权限，否则它拒绝启动。"""
    if os.name == "nt" or not os.path.isfile(path):
        return []
    name = os.path.relpath(path, found.root)
    with open(path, "rb") as handle:
        info, wide = os.fstat(handle.fileno()), exposed(handle.fileno())
    if _service_uid(found) not in (None, info.st_uid) or not info.st_mode & stat.S_IRUSR:
        how = "docker run 加 --user 0" if found.runtime == COMPOSE else "加 --owner 服务账户"
        return [Item(FAIL, f"服务账户无法读取 {name}：请以 root 重新运行 setup（{how}）")]
    return [Item(FAIL, f"{name} 对其他账户开放，事件服务拒绝读取：应为 0400 或 0600")] if wide else []


def _keys(found: Layout, env: dict) -> list[Item]:
    hint = "u8co-api keys create --name app --accounts all --read"
    path = _effective(found, env, "U8CO_KEYS_FILE")
    if not os.path.isfile(path):
        if "U8CO_KEYS_FILE" in managed_dir.file_settings(found, env):
            return [Item(FAIL, f"调用方密钥文件 {path} 不存在，服务启动不了：重新运行 setup 生成，或 {hint}")]
        return [Item(WARN, f"暂无调用方密钥（仅使用 OIDC 时可忽略）：{hint}")]
    try:
        rows = load_document(path)["keys"]
        active = [row for row in rows if keys_cli.view(row)["state"] == "active"]
    except (KeyFileError, OSError) as exc:
        return [Item(FAIL, f"调用方密钥文件有问题: {exc}")]
    if not active:
        return [Item(WARN, f"没有有效的调用方密钥：{hint}")]
    return [Item(OK, f"有效的调用方密钥 {len(active)} 把"), *_ownership(found, path)]


def _policy(data: bytes, _env: dict) -> None:
    snapshot_of(decode(data))


def _trust(data: bytes, env: dict) -> None:
    check_unique((*(check_entry(row) for row in parse_rows(data, managed_dir.TRUST)), *env_entries(env)))


def _documents(found: Layout, env: dict) -> list[Item]:
    """设置指向的写入策略和信任配置文件：要在，内容要有效。"""
    items = []
    for setting, parse in ((managed_dir.POLICY, _policy), (managed_dir.TRUST, _trust)):
        value = env.get(setting, "")
        if not value:
            continue
        # 容器部署时别处的文件在这里可能看不到。
        level = WARN if found.runtime == COMPOSE and managed_dir.relative(found, value) is None else FAIL
        try:
            data = read_bytes(found, _on_disk(found, value))
            if data is None:
                items.append(Item(level, f"{setting} 指向的文件 {value} 不存在"))
            else:
                parse(data, env)
        except SetupError as exc:
            items.append(Item(level, str(exc)))
        except (PolicyError, Refused, TrustError) as exc:
            items.append(Item(FAIL, f"{setting} 指向的文件 {value} 无效: {exc}"))
    return items


def _signed(found: Layout, env: dict, one: Target, login: tuple[str, str, str] | None) -> list[Item]:
    """用这个桥自己的密钥核对走它的账套和登录。"""
    secret = _secret(found, one.secret_file)
    if not secret:
        # 缺省桥的密钥有问题时 _files 已经报了。部署目录以外的（如另加的 docker secret）这里可能读不到。
        if one.name == "U8CO_BRIDGE_URL":
            return []
        level = FAIL if one.secret_file.startswith(found.path("")) else WARN
        text = f"无法读取 {one.name} 的密钥 {one.secret_file} 或格式非 64 位小写十六进制，已跳过对应账套的核对"
        return [Item(level, text)]
    bridge = CoBridge(one.url, secret, 90)
    items = _access(bridge, env, one.accounts)
    if login and login[0] in one.accounts and all(item.level != FAIL for item in items):
        items.append(_login(bridge, env, login))
    return items


def probe(url: str, timeout: float = 8.0) -> tuple[int, str, bool]:
    """不签名的健康请求：返回 (HTTP 状态码, Date 头, 是否模拟桥)。连不上抛 OSError 或 HTTPException。"""
    parts = urlsplit(url)
    kind = http.client.HTTPSConnection if parts.scheme == "https" else http.client.HTTPConnection
    conn = kind(parts.hostname, parts.port, timeout=timeout)
    try:
        conn.request("GET", parts.path + "/v1/health", headers={"Connection": "close"})
        response = conn.getresponse()
        return response.status, response.getheader("Date") or "", _simulated(response.read(65536))
    finally:
        conn.close()


def _simulated(body: bytes) -> bool:
    try:
        return json.loads(body).get("simulated") is True
    except (ValueError, AttributeError, RecursionError):
        return False


def require_real_bridges(found: Layout, url: str, accounts: tuple[str, ...]) -> None:
    """写配置之前核对新的缺省桥和保留的分流桥：模拟桥只在明确选择时接受。连不上的留给随后的检查报告。"""
    env = {**read_env(found), "U8CO_BRIDGE_URL": url, "U8CO_ACCOUNTS": ",".join(accounts)}
    for one in targets(found, env):
        try:
            simulated = not bridge_url_error(one.url) and probe(one.url)[2]
        except (OSError, http.client.HTTPException, ValueError):
            continue
        if simulated:
            raise SetupError(f"{one.name} {_SIMULATED}")


def _reach(found: Layout, one: Target, allow_simulated: bool) -> list[Item]:
    """地址能不能用；最后一项是失败时不再往下查。"""
    url = one.url
    problem = bridge_url_error(url)
    if problem:
        return [Item(FAIL, f"{one.name} 无效: {problem}")]
    if found.runtime == COMPOSE and urlsplit(url).hostname in LOOPBACK_HOSTS:
        return [Item(FAIL, f"{one.name} 为本机回环地址，在容器内指向容器自身：请改用桥所在计算机的网络地址")]
    try:
        status, date, simulated = probe(url)
    except (OSError, http.client.HTTPException, ValueError) as exc:
        reason = type(exc).__name__
        return [Item(FAIL, f"无法连接桥 {url}（{reason}）：{UNREACHABLE_CHECK}")]
    clock = _clock(date)
    if status == 503:
        return [*clock, Item(FAIL, UNHEALTHY_TEXT)]
    if status != 200:
        return [*clock, Item(FAIL, f"{url} 返回 HTTP {status}，可能不是 CO 桥")]
    if simulated and not allow_simulated:
        return [*clock, Item(FAIL, f"{one.name} {_SIMULATED}")]
    kind = "模拟桥" if simulated else "桥"
    return [*clock, Item(WARN if simulated else OK, f"{kind}可达 {url}")]


def _clock(date: str) -> list[Item]:
    skew = skew_of(date)
    if skew is None:
        return [Item(WARN, "桥未返回时间，未核对时钟偏差")]
    if abs(skew) > CLOCK_LIMIT:
        return [Item(FAIL, clock_refused_text(skew))]
    return [Item(WARN if abs(skew) > CLOCK_NOTICE else OK, clock_text(skew))]


def _access(bridge: CoBridge, env: dict, accounts: tuple[str, ...]) -> list[Item]:
    read_only = env.get("U8CO_READONLY_ACCOUNTS", "").split(",")
    try:
        # 没有账套走这个桥时也签名请求一次，核对密钥和来源地址。
        rows = bridge.account_sets(list(accounts)) if accounts else bridge.meta()
    except ApiError as exc:
        return _refused(exc)
    found = {row.get("acc"): row for row in rows.get("accounts") or []}
    items = [Item(OK, "桥接受本机的签名请求")]
    for acc in accounts:
        if acc not in found:
            items.append(Item(FAIL, f"账套 {acc} 不在桥的 allowedAccounts 里，或 U8 里没有这个账套"))
        elif found[acc].get("read_only") and acc not in read_only:
            items.append(Item(WARN, f"账套 {acc} 在桥上是只读，写请求会被拒绝"))
        else:
            items.append(Item(OK, f"账套 {acc} 可用"))
    return items


def _is_no_connection(exc: ApiError) -> bool:
    detail = exc.detail if isinstance(exc.detail, dict) else None
    if detail is not None and "reason" in detail:
        return detail["reason"] == _NO_CONNECTION_REASON
    if exc.has_reason:
        return False
    # 旧版桥未返回 detail.reason 时退回原消息比较。
    return exc.message == NO_CONNECTION


def _refused(exc: ApiError) -> list[Item]:
    if is_auth_failed(exc):
        return [Item(FAIL, f"桥拒绝了请求：{REFUSED_CAUSE}")]
    if exc.status == 404:
        return [Item(WARN, "桥的版本没有账套清单接口，账套名单没有核对")]
    if exc.status == 503 and _is_no_connection(exc):
        # 桥启动后还没有人登录过这些账套，又没有配置 sql.json：不影响调用。
        return [Item(WARN, f"未核对账套名单（{exc.message}）。请于首次调用后再运行 setup --check")]
    return [Item(FAIL, f"无法读取账套清单: {exc.message}")]


def _login(bridge: CoBridge, env: dict, login: tuple[str, str, str]) -> Item:
    acc, operator, password = login
    if env.get("U8CO_TIMEZONE"):
        set_zone(parse_zone(env["U8CO_TIMEZONE"]))
    date, year = login_defaults()
    body = {"acc": acc, "operator": operator, "password": password, "year": year, "date": date}
    try:
        bridge.call("/v1/login-check", body)
    except ApiError as exc:
        return Item(FAIL, f"账套 {acc} 操作员 {operator} 登录测试未通过: {exc.message}")
    return Item(OK, f"账套 {acc} 操作员 {operator} 登录测试通过")


def _events(found: Layout, env: dict) -> list[Item]:
    wanted = "events" in env.get("COMPOSE_PROFILES", "").split(",")
    if not wanted and not (found.runtime != COMPOSE and os.path.isfile(found.events_config)):
        return []
    try:
        data = read_bytes(found, found.events_config) or b""
        document = json.loads(data)
        accounts = len(document["accounts"])
    except (ValueError, KeyError, TypeError, SetupError):
        return [Item(FAIL, "事件服务的 events/config.json 缺失或未配置账套：请运行 setup --events")]
    push = managed_dir.push_settings(data)
    used = _used_files(document, push is not None)
    checked = {label: _event_file(found, label, value) for label, value in used}
    items = [item for problems in checked.values() for item in problems]
    if not accounts:
        items.append(Item(FAIL, "事件服务缺少操作员凭证文件: 未配置任何账套"))
    elif not any(problems for label, problems in checked.items() if label.startswith("accounts[")):
        items.append(Item(OK, f"事件服务配置了 {accounts} 个账套"))
    if push is None:
        return items
    if not checked["push.secret_file"]:
        items.append(Item(OK, "事件推送的验签密钥可用"))
    return [*items, _push_address(push)]


def _used_files(document: dict, pushing: bool) -> list[tuple[str, str]]:
    """事件服务要读的文件：（配置项, 与它一样去掉首尾空白的路径）。推送的两项只在推送时用，CA 可以不设。"""
    fields = managed_dir.event_files(document)
    named = [(label, str(holder.get(key) or "").strip()) for label, holder, key in fields]
    return [
        (label, value)
        for label, value in named
        if not label.startswith("push.") or (pushing and (value or label == "push.secret_file"))
    ]


def _event_file(found: Layout, label: str, value: str) -> list[Item]:
    """按配置里写的路径核对一个文件，返回发现的问题。除 CA 证书外都是私密文件。"""
    if not value:
        return [Item(FAIL, f"events/config.json 没有 {label}")]
    what = "事件推送的验签密钥" if label == "push.secret_file" else f"events/config.json 的 {label} 指向的文件"
    # 容器部署时别处的文件在这里可能看不到。
    level = WARN if found.runtime == COMPOSE and managed_dir.relative(found, value) is None else FAIL
    path = _on_disk(found, value)
    try:
        data = read_bytes(found, path)
    except SetupError as exc:
        return [Item(level, str(exc))]
    if data is None:
        return [Item(level, f"{what} {value} 不存在")]
    if label == "push.ca_file":
        return []
    if label == "push.secret_file" and not push_secret_ok(data):
        return [Item(FAIL, f"{what} {value} 格式无效：应为 whsec_ 加 24 到 64 字节的 base64")]
    return _private_for_service(found, path)


def _push_address(push: dict) -> Item:
    """只看写法，不发请求。"""
    if push_url_ok(str(push.get("url") or "")):
        return Item(OK, "事件推送地址写法正确（没有发送请求）")
    return Item(FAIL, "events/config.json 的 push.url 要是带主机名的 http(s) 地址，只用 ASCII 字符，不带账号口令和锚点")
