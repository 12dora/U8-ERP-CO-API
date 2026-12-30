"""setup 要写什么：参数优先，其次连接文件、目录里已有的设置，仍缺的才提问。没要求改的项保持原值。"""

from __future__ import annotations

import argparse
import glob
import ipaddress
import os
import sys
from dataclasses import dataclass, field
from importlib import metadata
from urllib.parse import urlsplit

from u8co_api import connect_file, keys_cli, managed_dir, pairing, setup_tls
from u8co_api.caller_keys_file import LEVELS
from u8co_api.caller_keys_store import load_document
from u8co_api.config import bridge_url_error, parse_accounts
from u8co_api.readonly_exceptions import parse_exceptions
from u8co_api.setup_ask import Asker, secret_text
from u8co_api.setup_dir import COMPOSE, Layout, SetupError, read_bytes, read_env
from u8co_api.setup_templates import REDIS_PROFILE, push_url_ok

DEFAULT_LISTEN = "127.0.0.1:8080"
_PASSWORD_TRIES = 3


@dataclass
class Plan:
    fresh: bool
    bridge_url: str = ""
    secret: str = field(default="", repr=False)
    accounts: tuple[str, ...] = ()
    read_only: tuple[str, ...] = ()
    unenabled_accounts: tuple[str, ...] = ()
    host: str = "127.0.0.1"
    port: int = 8080
    # 镜像仓库前缀和版本，只用于容器部署。
    image_prefix: str = ""
    image_version: str = ""
    events: bool = False
    # 事件服务随部署启动；只有配置而已停用的部署为假，不改 COMPOSE_PROFILES。
    events_enabled: bool = False
    # 事件用 HTTP 推送；push_url 只含这次要写的地址。
    push: bool = False
    push_url: str = field(default="", repr=False)
    # 账套 → (操作员, 口令)，只含这次要写的。
    operators: dict[str, tuple[str, str]] = field(default_factory=dict, repr=False)
    # 要新建的第一把调用方密钥：(名称, 权限)。
    key: tuple[str, tuple[str, ...]] | None = None
    key_file: str = ""
    connect_path: str = ""
    tls: setup_tls.TlsPlan | None = None
    https: bool = False


def collect(args: argparse.Namespace, found: Layout, asker: Asker) -> Plan:
    _check_options(args)
    env = read_env(found)
    plan = Plan(fresh=not env, key_file=args.key_file)
    if env:
        managed_dir.require_managed(found, env)
    plan.tls = setup_tls.collect_tls(args, found)
    plan.https = setup_tls.tls_enabled(env, plan.tls)
    if uses_auth_code(args):
        given = _pair_connection(args, asker)
        asker = Asker(False)
    else:
        plan.connect_path = _connect_path(args.connect, found, plan.fresh, quiet=args.json)
        given = _load_connection(plan.connect_path, args.connect_password_file, asker) if plan.connect_path else None
    plan.bridge_url = _bridge_url(args, given, env, asker)
    plan.secret = _secret(args, given, found, asker)
    plan.accounts, plan.read_only = _accounts(args, given, env, asker)
    if given:
        plan.unenabled_accounts = tuple(acc for acc in given.accounts if acc not in plan.accounts)
    _check_retained(found, env, plan.accounts, plan.read_only)
    plan.host, plan.port = _listen(args, env, found.runtime, asker)
    if found.runtime == COMPOSE:
        plan.image_prefix, plan.image_version = _image(args, env, asker)
    _events(plan, args, env, found, asker)
    plan.key = _first_key(plan, args, found, asker)
    if plan.key and not plan.key_file and args.json:
        plan.key_file = found.path("app.key")
    return plan


def uses_auth_code(args: argparse.Namespace) -> bool:
    """连接信息用授权码取得（--auth-code 不带值时在终端询问）。"""
    return args.auth_code is not None or bool(args.auth_code_file)


def _check_options(args: argparse.Namespace) -> None:
    if uses_auth_code(args):
        if args.auth_code is not None and args.auth_code_file:
            raise SetupError("--auth-code 与 --auth-code-file 不能同时使用")
        if args.connect:
            raise SetupError("--auth-code 与 --connect 不能同时使用")
        if args.bridge_url or args.bridge_secret_file:
            raise SetupError("--auth-code 不能与 --bridge-url 或 --bridge-secret-file 同时使用")
    if args.key_file and args.no_key:
        raise SetupError("--key-file 与 --no-key 不能同时使用")


def _pair_connection(args: argparse.Namespace, asker: Asker) -> connect_file.Connection:
    """用授权码取回连接信息。在终端里失败时说明原因并重新询问，直到成功或按 Ctrl+C。"""
    code = secret_text(args.auth_code_file, "--auth-code-file").strip() if args.auth_code_file else args.auth_code
    if not asker.interactive:
        return pairing.claim(code or asker.required("授权码", "--auth-code 或 --auth-code-file"))
    while True:
        code = code or asker.text("授权码（在 U8 应用服务器上生成）")
        if not code:
            continue
        try:
            return pairing.claim(code)
        except pairing.PairingError as exc:
            print(exc, file=sys.stderr)
            code = ""


def _connect_path(named: str, found: Layout, fresh: bool, quiet: bool = False) -> str:
    if named:
        # 容器里当前目录不是挂载目录，相对路径再到目录里找一次。
        return named if os.path.exists(named) else found.path(named)
    if not fresh:
        return ""
    files = sorted(glob.glob(found.path("*" + connect_file.SUFFIX)))
    if len(files) > 1:
        raise SetupError("目录里有多个连接文件，用 --connect 指定一个")
    if files and not quiet:
        print(f"使用连接文件 {os.path.basename(files[0])}")
    return files[0] if files else ""


def _load_connection(path: str, password_file: str, asker: Asker) -> connect_file.Connection:
    if password_file:
        return connect_file.read(path, secret_text(password_file, "--connect-password-file"))
    try:
        return connect_file.read(path)
    except connect_file.PasswordRequired:
        if not asker.interactive:
            raise SetupError("连接文件受口令保护：用 --connect-password-file 给出口令文件") from None
    for attempt in range(1, _PASSWORD_TRIES + 1):
        try:
            return connect_file.read(path, asker.hidden("连接文件口令"))
        except connect_file.ConnectFileError as exc:
            if attempt == _PASSWORD_TRIES:
                raise
            print(exc)
    raise SetupError("无法打开连接文件")


def _bridge_url(args: argparse.Namespace, given, env: dict, asker: Asker) -> str:
    url = args.bridge_url or (given.bridge_url if given else "") or env.get("U8CO_BRIDGE_URL", "")
    url = url or asker.required("U8 连接服务地址（http://主机:18089/u8co）", "--bridge-url 或 --connect")
    url = url.rstrip("/")
    problem = bridge_url_error(url)
    if problem:
        raise SetupError(f"U8 连接服务地址无效: {problem}")
    return url


def _secret(args: argparse.Namespace, given, found: Layout, asker: Asker) -> str:
    if args.bridge_secret_file:
        value = secret_text(args.bridge_secret_file, "--bridge-secret-file").strip()
    else:
        value = given.secret if given else (read_bytes(found, found.secret) or b"").decode("ascii", "replace").strip()
    value = value or asker.required("连接密钥", "--bridge-secret-file 或 --connect", hidden=True)
    if len(value) != 64 or set(value) - set("0123456789abcdef"):
        raise SetupError("连接密钥必须是 64 位小写十六进制")
    return value


def _codes(raw: str, option: str) -> tuple[str, ...]:
    try:
        return parse_accounts("" if raw.strip() == "none" else raw, option)
    except SystemExit as exc:
        raise SetupError(str(exc)) from None


def _accounts(args: argparse.Namespace, given, env: dict, asker: Asker) -> tuple[tuple[str, ...], tuple[str, ...]]:
    doc = given if not env else None
    raw = args.accounts or (",".join(doc.accounts) if doc else "") or env.get("U8CO_ACCOUNTS", "")
    asked = not raw
    raw = raw or asker.required("开放的账套（3 位账套号，逗号分隔）", "--accounts 或 --connect")
    accounts = _codes(raw, "--accounts")
    if not accounts:
        raise SetupError("至少要开放一个账套")
    return accounts, _read_only(args, doc, env, accounts, asker if asked else None)


def _read_only(args, given, env: dict, accounts: tuple[str, ...], asker: Asker | None) -> tuple[str, ...]:
    if args.readonly_accounts:
        chosen = _codes(args.readonly_accounts, "--readonly-accounts")
        if set(chosen) - set(accounts):
            raise SetupError("只读账套必须都在开放的账套里")
        return chosen
    if given:
        kept = given.read_only_accounts
    elif "U8CO_READONLY_ACCOUNTS" in env or asker is None:
        kept = _codes(env.get("U8CO_READONLY_ACCOUNTS", ""), "U8CO_READONLY_ACCOUNTS")
    else:
        kept = _codes(asker.text("其中只读的账套（可空）"), "只读账套")
    return tuple(acc for acc in kept if acc in accounts)


def _check_retained(found: Layout, env: dict, accounts: tuple[str, ...], read_only: tuple[str, ...]) -> None:
    """保留下来的只读例外和分流桥路由要和新的账套名单对得上，否则服务启动不了。"""
    try:
        parse_exceptions(env.get("U8CO_READONLY_EXCEPTIONS", ""), read_only)
    except SystemExit as exc:
        raise SetupError(f"{exc}。请先修正 U8CO_READONLY_EXCEPTIONS，再修改账套") from None
    routed = managed_dir.routes(found, env, managed_dir.reader(found))
    named = [acc for row in routed for acc in row.get("accounts") or () if isinstance(acc, str)]
    dropped = sorted(set(named) - set(accounts))
    if dropped:
        raise SetupError(f"分流桥路由中仍包含账套 {'、'.join(dropped)}：请先修改 {managed_dir.ROUTES} 指向的文件，再修改账套")


def _listen(args: argparse.Namespace, env: dict, runtime: str, asker: Asker) -> tuple[str, int]:
    if runtime == COMPOSE:
        current = env.get("U8CO_PUBLISH", "")
    elif "U8CO_API_HOST" in env:
        host = env["U8CO_API_HOST"]
        current = f"[{host}]:" if ":" in host else f"{host}:"
        current += env.get("U8CO_API_PORT", "8080")
    else:
        current = ""
    default_port = 8080
    if current:
        try:
            _, default_port = parse_listen(current)
        except SetupError:
            if not args.listen:
                raise
    text = args.listen or current or asker.text("接口监听地址（只给本机用保持缺省）", DEFAULT_LISTEN)
    return parse_listen(text or DEFAULT_LISTEN, default_port)


def _image(args: argparse.Namespace, env: dict, asker: Asker) -> tuple[str, str]:
    # 发布的镜像在构建时写入 U8CO_IMAGE_PREFIX；自己从源码构建的镜像要给出。
    prefix = args.image_prefix or env.get("U8CO_IMAGE_PREFIX") or os.environ.get("U8CO_IMAGE_PREFIX", "")
    prefix = prefix or asker.required("镜像仓库前缀（如 ghcr.io/所有者）", "--image-prefix")
    return prefix.rstrip("/"), args.image_version or env.get("U8CO_VERSION") or program_version()


def program_version() -> str:
    try:
        return metadata.version("u8co-api")
    except metadata.PackageNotFoundError:
        return "latest"


def parse_listen(text: str, default_port: int = 8080) -> tuple[str, int]:
    """监听地址「IP[:端口]」，IPv6 写 [::1]:8080；省略端口时沿用 default_port。"""
    raw = text.strip()
    try:
        host, port = str(ipaddress.ip_address(raw)), default_port
    except ValueError:
        try:
            parts = urlsplit("//" + raw)
            if parts.path or parts.query or parts.fragment or parts.username is not None:
                raise ValueError
            host = "127.0.0.1" if parts.hostname == "localhost" else str(ipaddress.ip_address(parts.hostname or ""))
            port = default_port if parts.port is None else parts.port
        except ValueError:
            raise SetupError(f"监听地址应写成 IP:端口（如 {DEFAULT_LISTEN}）: {text}") from None
    if not 1 <= port <= 65535:
        raise SetupError(f"端口要在 1 到 65535 之间: {text}")
    return host, port


def pair(text: str, option: str) -> tuple[str, str]:
    """「账套:操作员」。"""
    acc, sep, operator = text.partition(":")
    if not sep or len(acc) != 3 or not acc.isdigit() or not operator:
        raise SetupError(f"{option} 写成 账套:操作员，如 801:op001")
    return acc, operator


def _events(plan: Plan, args: argparse.Namespace, env: dict, found: Layout, asker: Asker) -> None:
    requested = args.events or bool(args.events_operator) or args.events_push_url is not None
    existing = os.path.isfile(found.events_config)
    plan.events_enabled = requested or "events" in env.get("COMPOSE_PROFILES", "").split(",")
    plan.events = plan.events_enabled or existing
    pushing = managed_dir.push_settings(read_bytes(found, found.events_config)) is not None
    if requested:
        plan.push_url = _push_url(args.events_push_url, pushing, asker)
        _operators(plan, args, existing, asker)
    plan.push = plan.events and (pushing or bool(plan.push_url))


def _push_url(named: str | None, pushing: bool, asker: Asker) -> str:
    """这次要写的推送地址；空串为不改（还没用推送的即 Redis）。"""
    if named == "":
        raise SetupError(
            "--events-push-url 不能为空。改回 Redis：events/config.json 的 publisher.kind 改为 redis，"
            f".env 的 COMPOSE_PROFILES 加上 {REDIS_PROFILE}"
        )
    if named is None:
        empty = "保持现有地址" if pushing else "用 Redis"
        named = asker.text(f"事件推送地址（http(s)://…，回车{empty}）")
    if named and not push_url_ok(named):
        raise SetupError("事件推送地址要是带主机名的 http:// 或 https:// 地址，只用 ASCII 字符，不带账号口令和锚点")
    return named


def _operators(plan: Plan, args: argparse.Namespace, existing: bool, asker: Asker) -> None:
    chosen = dict(pair(item, "--events-operator") for item in args.events_operator)
    if not chosen and not existing:
        chosen = _ask_operators(plan.accounts, asker)
    if not chosen and not existing:
        raise SetupError("事件服务要用 U8 操作员读单据：用 --events-operator 账套:操作员 给出")
    if set(chosen) - set(plan.accounts):
        raise SetupError("--events-operator 的账套必须在开放的账套里")
    shared = secret_text(args.events_password_file, "--events-password-file") if args.events_password_file else ""
    for acc, operator in chosen.items():
        prompt = f"账套 {acc} 操作员 {operator} 的口令（事件服务用，存在 events/ 下）"
        plan.operators[acc] = (operator, shared or asker.required(prompt, "--events-password-file", hidden=True))


def _ask_operators(accounts: tuple[str, ...], asker: Asker) -> dict[str, str]:
    answers = {acc: asker.text(f"账套 {acc} 的事件服务操作员编码（回车跳过这个账套）") for acc in accounts}
    return {acc: operator for acc, operator in answers.items() if operator}


def _first_key(plan: Plan, args, found: Layout, asker: Asker) -> tuple[str, tuple[str, ...]] | None:
    if args.no_key or not (plan.fresh or args.key_name):
        return None
    names = [keys_cli.view(row)["name"] for row in load_document(found.keys, create=True)["keys"]]
    if names and not args.key_name:
        return None
    name = args.key_name or asker.text("第一把调用方密钥的名称（- 表示不创建）", "app")
    if name == "-" or name in names:
        return None
    raw = args.key_permissions or (asker.text("密钥权限（read,write,mgmt）", "read") if not args.key_name else "read")
    levels = tuple(item.strip() for item in raw.split(",") if item.strip())
    if not levels or set(levels) - set(LEVELS):
        raise SetupError("密钥权限仅可从 read、write、mgmt 中选择")
    return name, levels


def login_request(args: argparse.Namespace, plan_accounts: tuple[str, ...], asker: Asker | None):
    """登录测试的 (账套, 操作员, 口令)，不做时为 None。asker 给出时（首次配置）问一次要不要测。"""
    if args.login_test:
        acc, operator = pair(args.login_test, "--login-test")
    else:
        operator = asker.text("做一次登录测试？输入操作员编码（回车跳过）") if asker and plan_accounts else ""
        if not operator:
            return None
        acc = plan_accounts[0]
    if args.password_file:
        return acc, operator, secret_text(args.password_file, "--password-file")
    if not (asker or Asker(False)).interactive:
        raise SetupError("登录测试要口令：用 --password-file 给出")
    return acc, operator, Asker(True).hidden(f"账套 {acc} 操作员 {operator} 的口令")
