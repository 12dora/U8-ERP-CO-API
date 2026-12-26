"""命令 u8co-api setup：从连接文件或桥地址加密钥生成一套部署目录，或用 --check 排查。

退出码：0 成功；1 失败，或配置写好了但检查没通过；2 用法不对。密钥和口令只从文件、标准输入或不回显的提问取得。
"""

from __future__ import annotations

import argparse
import os
import sys

from u8co_api import managed_dir, setup_apply, setup_check
from u8co_api.caller_keys_file import KeyFileError
from u8co_api.connect_file import ConnectFileError
from u8co_api.setup_ask import Asker
from u8co_api.setup_dir import COMPOSE, NATIVE, Layout, SetupError, layout, read_bytes, read_env
from u8co_api.setup_plan import Plan, collect, login_request

_MOUNT = "/setup"
_OPTIONS = (
    ("--connect", "FILE", "桥导出的连接文件（*.u8co-connect）"),
    ("--connect-password-file", "FILE", "连接文件的口令（第一行；- 为标准输入）"),
    ("--bridge-url", "URL", "桥地址 http://主机:18089/u8co"),
    ("--bridge-secret-file", "FILE", "桥的共享密钥文件（- 为标准输入）"),
    ("--accounts", "801,802", "开放的账套"),
    ("--readonly-accounts", "801", "其中只读的账套，none 为清空"),
    ("--listen", "IP:端口", "接口监听地址，缺省 127.0.0.1:8080"),
    ("--key-name", "名称", "新建一把调用方密钥（同名的已有时不建）"),
    ("--key-permissions", "read", "密钥权限：read,write,mgmt"),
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
    ("--events", "启用单据事件服务（缺省发到 Redis）"),
    ("--allow-simulated", "开发用：允许桥地址指向模拟桥"),
)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="u8co-api setup", description="生成和检查部署目录", allow_abbrev=False)
    parser.add_argument("--dir", default="", help=f"部署目录；容器里缺省 {_MOUNT}")
    parser.add_argument("--runtime", choices=(COMPOSE, NATIVE), help="compose 容器部署，native 直接部署；缺省自动判断")
    parser.add_argument("--events-operator", action="append", default=[], metavar="801:op001", help="事件服务的操作员")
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
    except (SetupError, ConnectFileError, KeyFileError) as exc:
        print(f"错误：{exc}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        print("\n已取消", file=sys.stderr)
        return 1


def _check(args: argparse.Namespace, found: Layout) -> int:
    asker = Asker(not args.non_interactive and sys.stdin.isatty())
    accounts = tuple(item for item in read_env(found).get("U8CO_ACCOUNTS", "").split(",") if item)
    login = login_request(args, accounts, None) if not asker.interactive else None
    if args.login_test and login is None:
        login = login_request(args, accounts, asker)
    return report_check(setup_check.run(found, login, args.allow_simulated))


def _setup(args: argparse.Namespace, found: Layout) -> int:
    # 问完问题才发现写不了就白问了。
    if os.path.isdir(found.root) and not os.access(found.root, os.W_OK):
        raise SetupError(f"目录写不进去: {found.root}。用 docker 运行时加 --user 0")
    asker = Asker(not args.non_interactive and sys.stdin.isatty())
    plan = collect(args, found, asker)
    if not args.allow_simulated:
        setup_check.require_real_bridges(found, plan.bridge_url, plan.accounts)
    wanted = args.login_test or (plan.fresh and asker.interactive)
    login = login_request(args, plan.accounts, asker if asker.interactive else None) if wanted else None
    changed, token = setup_apply.apply(plan, found)
    print("已写入: " + "、".join(changed) if changed else "没有改动")
    _connect_file_done(args, plan, asker)
    failed = report_check(setup_check.run(found, login, args.allow_simulated))
    _summary(plan, found, token)
    if failed:
        print("配置已写入，但检查未全部通过；修正后请运行 setup --check 复查。")
    return failed


def _connect_file_done(args: argparse.Namespace, plan: Plan, asker: Asker) -> None:
    if not plan.connect_path:
        return
    if args.delete_connect_file or asker.yes("删除连接文件（内含共享密钥）？", True):
        try:
            os.unlink(plan.connect_path)
            print("连接文件已删除；请同步删除 Windows 上导出的副本。")
            return
        except OSError as exc:
            print(f"无法删除连接文件（{exc.strerror}）")
    print(f"连接文件里有共享密钥，用完后删除: {os.path.basename(plan.connect_path)}")


def report_check(items: list) -> int:
    for item in items:
        print(f"[{item.level}] {item.text}")
    return 1 if any(item.level == setup_check.FAIL for item in items) else 0


def _summary(plan: Plan, found: Layout, token: str) -> None:
    open_to_all = plan.host in ("0.0.0.0", "::")
    host = "<本机地址>" if open_to_all else (f"[{plan.host}]" if ":" in plan.host else plan.host)
    print(f"\n接口地址: http://{host}:{plan.port}")
    if plan.host not in ("127.0.0.1", "::1"):
        print("注意：对外监听的是明文 HTTP，口令会在网络上明文传输；配 HTTPS 或反向代理后再给其他计算机用。")
    if token:
        print(f"调用方密钥（只显示这一次，请求头 Authorization: Bearer …）:\n  {token}")
    if plan.push:
        _push_secret_note(found)
    if found.runtime == COMPOSE:
        print("启动服务：在部署目录里执行 docker compose up -d")
    else:
        print(f"启动服务: set -a; . '{found.env}'; set +a; u8co-api")
    probe_host = "127.0.0.1" if open_to_all else host
    print(f"启动后检查: curl -s http://{probe_host}:{plan.port}/healthz")


def _push_secret_note(found: Layout) -> None:
    push = managed_dir.push_settings(read_bytes(found, found.events_config)) or {}
    rel = managed_dir.relative(found, str(push.get("secret_file") or ""))
    if rel:
        print(f"事件推送的验签密钥在部署目录的 {rel}：接收方用它核对签名，按口令保管。")
