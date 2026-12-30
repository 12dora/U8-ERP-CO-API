"""命令 u8co-api setup：从授权码、连接文件或桥地址加密钥生成一套部署目录，或用 --check 排查。

退出码：0 成功；1 失败，或配置写好了但检查没通过；2 用法不对。密钥和口令只从文件、标准输入或不回显的提问取得。
"""

from __future__ import annotations

import argparse
import json
import os
import sys

from u8co_api import managed_dir, setup_apply, setup_check
from u8co_api.caller_keys_file import KeyFileError
from u8co_api.connect_file import ConnectFileError
from u8co_api.pairing import PairingError
from u8co_api.setup_ask import Asker
from u8co_api.setup_dir import COMPOSE, NATIVE, Layout, SetupError, layout, read_bytes, read_env
from u8co_api.setup_plan import DEFAULT_LISTEN, Plan, collect, login_request, parse_listen, uses_auth_code

_MOUNT = "/setup"
# api/linux 的脚本调用 setup 时设置：部署目录在宿主机上的路径。
_HOST_DIR = "U8CO_SETUP_HOST_DIR"
_JSON_LEVELS = {setup_check.OK: "ok", setup_check.WARN: "warn", setup_check.FAIL: "fail"}
_OPTIONS = (
    ("--connect", "FILE", "U8 连接服务导出的连接文件（*.u8co-connect）"),
    ("--connect-password-file", "FILE", "连接文件的口令（第一行；- 为标准输入）"),
    ("--auth-code-file", "FILE", "授权码文件（第一行；- 为标准输入）"),
    ("--bridge-url", "URL", "U8 连接服务地址 http://主机:18089/u8co"),
    ("--bridge-secret-file", "FILE", "连接密钥文件（- 为标准输入）"),
    ("--accounts", "801,802", "开放的账套"),
    ("--readonly-accounts", "801", "其中只读的账套，none 为清空"),
    ("--listen", "IP:端口", "接口监听地址，缺省 127.0.0.1:8080"),
    ("--key-name", "名称", "新建一把调用方密钥（同名的已有时不建）"),
    ("--key-permissions", "read", "密钥权限：read,write,mgmt"),
    ("--key-file", "PATH", "将新建的调用方密钥写入该文件（0600），不在终端显示"),
    ("--tls-cert", "FILE", "HTTPS PEM 证书文件（与 --tls-key 同用）"),
    ("--tls-key", "FILE", "HTTPS PEM 私钥文件（与 --tls-cert 同用）"),
    ("--tls-pfx", "FILE", "HTTPS PFX / P12 证书文件"),
    ("--tls-pfx-password-file", "FILE", "PFX 口令文件（- 为标准输入）"),
    ("--tls-self-signed", "NAME[,NAME]", "生成自签名 HTTPS 证书（10 年，EC P-256），逗号分隔主机名或 IP"),
    ("--events-password-file", "FILE", "事件服务操作员的口令"),
    ("--login-test", "801:op001", "做一次登录测试"),
    ("--password-file", "FILE", "登录测试的口令"),
    ("--owner", "账户", "直接部署时文件归这个账户（要用 root 运行）"),
    ("--image-prefix", "ghcr.io/所有者", "镜像仓库前缀；发布的镜像自带，不用给"),
    ("--image-version", "标签", "镜像版本，缺省为本程序版本"),
)
_FLAGS = (
    ("--check", "只检查现有目录，不写任何文件"),
    ("--non-interactive", "不提问；缺少的项报错"),
    ("--delete-connect-file", "导入后删除连接文件"),
    ("--no-key", "不创建调用方密钥"),
    ("--no-tls", "关闭 HTTPS 并清除 .env 中的证书设置"),
    ("--json", "在标准输出末行输出一个 JSON 结果对象（不含密钥）"),
    ("--events", "启用单据事件服务（缺省发到 Redis）"),
    ("--allow-simulated", "开发用：允许连接模拟桥"),
)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="u8co-api setup", description="生成和检查部署目录", allow_abbrev=False)
    parser.add_argument("--dir", default="", help=f"部署目录；容器里缺省 {_MOUNT}")
    parser.add_argument("--runtime", choices=(COMPOSE, NATIVE), help="compose 容器部署，native 直接部署；缺省自动判断")
    parser.add_argument("--events-operator", action="append", default=[], metavar="801:op001", help="事件服务的操作员")
    # 缺省 None：不带值时为空串，在终端询问。
    parser.add_argument("--auth-code", nargs="?", const="", metavar="CODE", help="U8 应用服务器上生成的授权码；不带值时在终端询问")
    for name, metavar, text in _OPTIONS:
        parser.add_argument(name, default="", metavar=metavar, help=text)
    for name, text in _FLAGS:
        parser.add_argument(name, action="store_true", help=text)
    # 缺省 None：要分得清没给和给了空串。
    parser.add_argument("--events-push-url", metavar="URL", help="事件用 HTTP 推送到这个地址，不用 Redis")
    return parser


def detect_runtime() -> str:
    # 发布的镜像里程序固定装在这里。别的容器（开发容器、带 systemd 的容器）里是直接部署。
    return COMPOSE if sys.prefix == "/app/.venv" else NATIVE


def resolve_layout(args: argparse.Namespace) -> Layout:
    """--dir、--runtime、--owner → 部署目录。backup、restore 也用。"""
    runtime = args.runtime or detect_runtime()
    root = args.dir
    if not root:
        if runtime != COMPOSE:
            raise SetupError("用 --dir 指定部署目录")
        if not os.path.isdir(_MOUNT):
            raise SetupError(f'请将部署目录挂载至 {_MOUNT}（docker run -v "$PWD/u8co:{_MOUNT}"）')
        root = _MOUNT
    return layout(root, runtime, args.owner)


def main(argv: list[str]) -> int:
    args = build_parser().parse_args(argv)
    try:
        found = resolve_layout(args)
        return _check(args, found) if args.check else _setup(args, found)
    except (SetupError, ConnectFileError, KeyFileError, PairingError) as exc:
        if args.json:
            _emit_json(False, "", None, (), [setup_check.Item(setup_check.FAIL, str(exc))])
        print(f"错误：{exc}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        print("\n已取消", file=sys.stderr)
        return 1


def _check_conflicts(args: argparse.Namespace) -> None:
    write_opts = (
        uses_auth_code(args),
        args.key_file,
        args.tls_cert,
        args.tls_key,
        args.tls_pfx,
        args.tls_pfx_password_file,
        args.tls_self_signed,
        args.no_tls,
    )
    if any(write_opts):
        raise SetupError("--check 为只读检查，不能与授权码、密钥文件或 HTTPS 变更参数同时使用")


def _has_failed(items: list[setup_check.Item]) -> int:
    return 1 if any(item.level == setup_check.FAIL for item in items) else 0


def _check(args: argparse.Namespace, found: Layout) -> int:
    _check_conflicts(args)
    asker = Asker(not args.non_interactive and not args.json and sys.stdin.isatty())
    env = read_env(found)
    accounts = tuple(filter(None, env.get("U8CO_ACCOUNTS", "").split(",")))
    login = login_request(args, accounts, asker if asker.interactive else None) if args.login_test else None
    items = setup_check.run(found, login, args.allow_simulated)
    listen = _env_listen(found, env)
    if listen is not None:
        items += _plaintext_warning(listen[0], listen[1])
    if args.json:
        failed = _has_failed(items)
        _emit_json(not failed, _listen_url(listen), None, accounts, items)
        return failed
    return report_check(items)


def _setup(args: argparse.Namespace, found: Layout) -> int:
    # 问完问题才发现写不了就白问了。
    if os.path.isdir(found.root) and not os.access(found.root, os.W_OK):
        raise SetupError(f"目录写不进去: {found.root}。用 docker 运行时加 --user 0")
    asker = Asker(not args.non_interactive and not args.json and sys.stdin.isatty())
    plan = collect(args, found, asker)
    if not args.allow_simulated:
        setup_check.require_real_bridges(found, plan.bridge_url, plan.accounts)
    wanted = args.login_test or (plan.fresh and asker.interactive and not uses_auth_code(args))
    login = login_request(args, plan.accounts, asker if asker.interactive else None) if wanted else None
    changed, token = setup_apply.apply(plan, found)
    written_key_file = _host_path(found, plan.key_file) if (token and plan.key_file) else None
    if not args.json:
        print("已写入: " + "、".join(changed) if changed else "没有改动")
    extra = _connect_file_done(args, plan, asker) + _plan_notes(plan)
    items = [*setup_check.run(found, login, args.allow_simulated), *extra]
    failed = _has_failed(items)
    if args.json:
        _emit_json(not failed, _plan_url(plan), written_key_file, plan.accounts, items)
        return failed
    report_check(items)
    _summary(plan, found, token, written_key_file)
    if failed and uses_auth_code(args):
        print("设置已保存，授权码已使用。修正后重新执行时无需授权码；更换连接时使用新的授权码。")
    elif failed:
        print("配置已写入，但检查未全部通过；修正后请运行 setup --check 复查。")
    return failed


def _host_path(found: Layout, path: str) -> str:
    """部署目录里的文件换成宿主机上的路径，供使用者查找。"""
    host, prefix = os.environ.get(_HOST_DIR, ""), found.root.rstrip(os.sep) + os.sep
    return os.path.join(host, path.removeprefix(prefix)) if host and path.startswith(prefix) else path


def _connect_file_done(args: argparse.Namespace, plan: Plan, asker: Asker) -> list[setup_check.Item]:
    if not plan.connect_path:
        return []
    if args.delete_connect_file or asker.yes("删除连接文件（内含连接密钥）？", True):
        try:
            os.unlink(plan.connect_path)
            return [setup_check.Item(setup_check.OK, "连接文件已删除；请同步删除 Windows 上导出的副本")]
        except OSError as exc:
            return [
                setup_check.Item(
                    setup_check.WARN,
                    f"未能删除连接文件 {plan.connect_path}（{exc.strerror or exc}），内含连接密钥，请手工删除",
                )
            ]
    return [
        setup_check.Item(
            setup_check.WARN,
            f"连接文件内含连接密钥，用完后删除：{os.path.basename(plan.connect_path)}",
        )
    ]


def _plaintext_warning(https: bool, host: str) -> list[setup_check.Item]:
    if https or host in ("127.0.0.1", "::1"):
        return []
    return [
        setup_check.Item(
            setup_check.WARN,
            "对外监听明文 HTTP，口令将在网络中明文传输；请配置 HTTPS 或反向代理后再供其他计算机访问",
        )
    ]


def _plan_notes(plan: Plan) -> list[setup_check.Item]:
    items = _plaintext_warning(plan.https, plan.host)
    if plan.unenabled_accounts:
        names = "、".join(plan.unenabled_accounts)
        items.append(
            setup_check.Item(
                setup_check.OK,
                f"U8 连接服务另提供账套 {names}，当前未启用；如需启用，请使用 --accounts 指定",
            )
        )
    return items


def report_check(items: list) -> int:
    for item in items:
        print(f"[{item.level}] {item.text}")
    return 1 if any(item.level == setup_check.FAIL for item in items) else 0


def _emit_json(ok: bool, url: str, key_file: str | None, accounts: tuple[str, ...], items: list) -> None:
    payload = {
        "ok": ok,
        "url": url,
        "key_file": key_file,
        "accounts": list(accounts),
        "checks": [{"level": _JSON_LEVELS[item.level], "text": item.text} for item in items],
    }
    print(json.dumps(payload, ensure_ascii=False))


def _format_url(scheme: str, host: str, port: int) -> str:
    shown = f"[{host}]" if ":" in host else host
    return f"{scheme}://{shown}:{port}"


def _plan_url(plan: Plan) -> str:
    return _format_url("https" if plan.https else "http", plan.host, plan.port)


def _listen_url(listen: tuple[bool, str, int] | None) -> str:
    return _format_url("https" if listen[0] else "http", listen[1], listen[2]) if listen else ""


def _env_listen(found: Layout, env: dict[str, str]) -> tuple[bool, str, int] | None:
    if not env:
        return None
    https = bool(env.get(managed_dir.TLS_CERT_SETTING, "").strip())
    if found.runtime == COMPOSE:
        raw = env.get("U8CO_PUBLISH", "") or DEFAULT_LISTEN
    else:
        host = env.get("U8CO_API_HOST", "127.0.0.1")
        port = env.get("U8CO_API_PORT", "8080")
        raw = f"[{host}]:{port}" if ":" in host else f"{host}:{port}"
    try:
        parsed_host, parsed_port = parse_listen(raw)
    except SetupError:
        return None
    return https, parsed_host, parsed_port


def _summary(plan: Plan, found: Layout, token: str, key_file: str | None = None) -> None:
    if token and not key_file:
        print(f"\n调用方密钥（只显示这一次，请求头 Authorization: Bearer …）:\n  {token}")
    if plan.push:
        _push_secret_note(found)
    # 安装脚本自己启动服务并显示地址和密钥文件，不需要下面的说明。
    if os.environ.get(_HOST_DIR):
        return
    open_to_all = plan.host in ("0.0.0.0", "::")
    host = "<本机地址>" if open_to_all else (f"[{plan.host}]" if ":" in plan.host else plan.host)
    scheme = "https" if plan.https else "http"
    print(f"\n接口地址: {scheme}://{host}:{plan.port}")
    if key_file:
        print(f"调用方密钥已写入: {key_file}")
    if found.runtime == COMPOSE:
        print("启动服务：在部署目录里执行 docker compose up -d")
    else:
        print(f"启动服务: set -a; . '{found.env}'; set +a; u8co-api")
    probe_host = "127.0.0.1" if open_to_all else host
    curl_flag = "-sk" if plan.https else "-s"
    print(f"启动后检查: curl {curl_flag} {scheme}://{probe_host}:{plan.port}/healthz")


def _push_secret_note(found: Layout) -> None:
    push = managed_dir.push_settings(read_bytes(found, found.events_config)) or {}
    rel = managed_dir.relative(found, str(push.get("secret_file") or ""))
    if rel:
        print(f"事件推送的验签密钥在部署目录的 {rel}：接收方用它核对签名，按口令保管。")
