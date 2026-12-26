"""命令 u8co-api backup、restore：Linux 部署目录的配置备份和还原，文件格式见 backup_file。

还原后就是备份时的配置：备份里没有的文件删掉、没有的设置去掉；只接受同一种部署方式的备份。

退出码：0 成功；1 失败，或已还原但检查没通过；2 用法不对。口令只从文件或标准输入取得。
"""

from __future__ import annotations

import argparse
import os
import sys
from collections.abc import Callable

from u8co_api import backup_dir, backup_plan, backup_widening, setup_check
from u8co_api.backup_file import MAX_BYTES, Backup, BackupError, check_password, unpack
from u8co_api.setup_ask import secret_text
from u8co_api.setup_cli import report_check, resolve_layout
from u8co_api.setup_dir import COMPOSE, NATIVE, Layout, SetupError


def _parser(command: str, text: str) -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog=f"u8co-api {command}", description=text, allow_abbrev=False)
    parser.add_argument("--dir", default="", help="部署目录；容器里缺省 /setup")
    parser.add_argument("--runtime", choices=(COMPOSE, NATIVE), help="缺省自动判断")
    parser.add_argument("--owner", default="", metavar="账户", help="直接部署时文件归这个账户（要用 root 运行）")
    parser.add_argument("--password-file", required=True, metavar="FILE", help="备份口令（第一行；- 为标准输入）")
    return parser


def _run(body: Callable[[], int]) -> int:
    try:
        return body()
    except (SetupError, BackupError) as exc:
        print(f"错误：{exc}", file=sys.stderr)
        return 1


def backup(argv: list[str]) -> int:
    parser = _parser("backup", "备份部署目录的配置")
    parser.add_argument("--out", required=True, metavar="FILE", help="备份文件（*.u8co-backup）")
    parser.add_argument("--force", action="store_true", help="覆盖已有的文件")
    args = parser.parse_args(argv)
    return _run(lambda: _backup(args))


def _password(args: argparse.Namespace) -> str:
    return secret_text(args.password_file, "--password-file")


def _backup(args: argparse.Namespace) -> int:
    found = resolve_layout(args)
    if os.path.exists(args.out) and not args.force:
        raise BackupError(f"文件已存在，要覆盖请加 --force: {args.out}")
    for warning in backup_dir.save(found, args.out, check_password(_password(args))):
        print(f"警告：{warning}")
    print(f"已写入 {args.out}。里面有全部密钥和口令保护的配置，妥善保存；口令丢失后无法还原。")
    return 0


def restore(argv: list[str]) -> int:
    parser = _parser("restore", "从备份还原部署目录的配置")
    parser.add_argument("--in", dest="source", required=True, metavar="FILE", help="备份文件")
    parser.add_argument("--inspect", action="store_true", help="只列出备份内容和与本机的差异，不改任何东西")
    parser.add_argument("--keep-machine-settings", action="store_true", help="桥地址和监听地址保留本机的")
    parser.add_argument("--confirm-widening", action="store_true", help="确认还原会放宽的限制")
    args = parser.parse_args(argv)
    return _run(lambda: _restore(args))


def _load(path: str, password: str) -> Backup:
    try:
        with open(path, "rb") as handle:
            data = handle.read(MAX_BYTES + 1)
    except OSError as exc:
        raise BackupError(f"备份文件读不到: {path}（{exc.strerror}）") from None
    return unpack(data, password)


def _restore(args: argparse.Namespace) -> int:
    found = resolve_layout(args)
    password = _password(args)
    loaded = _load(args.source, password)
    print(f"备份时间 {loaded.created_at}，计算机 {loaded.computer}（{loaded.platform}）")
    for part in loaded.parts:
        print(f"部分 {part.name} {part.version}：{'、'.join(entry.path for entry in part.files)}")
    plan = backup_plan.make(loaded, found, args.keep_machine_settings)
    _show(plan, args.keep_machine_settings)
    wider = backup_widening.for_linux(found, plan.files)
    for item in wider:
        print(f"[放宽] {item}")
    if args.inspect:
        return 0
    # 空目录上还原没有可比较的现有限制。
    if wider and not args.confirm_widening and os.path.exists(found.env):
        raise BackupError("还原会放宽上面列出的限制，什么都没改；核对后加 --confirm-widening")
    return _apply(found, plan, password)


def _show(plan: backup_plan.Plan, keep: bool) -> None:
    for name, saved, present in plan.differences:
        print(f"与本机不同 {name}：备份 {saved or '（未设置）'}，本机 {present}{'（保留本机的）' if keep else ''}")
    for note in plan.notes:
        print(note)
    for rel in plan.removed:
        print(f"备份里没有、还原时删除：{rel}")


def _apply(found: Layout, plan: backup_plan.Plan, password: str) -> int:
    saved = backup_dir.save_present(found, password)
    if saved:
        print(f"现有配置已备份到 {saved}（口令相同）")
    changed = backup_dir.apply(found, plan.files, plan.settings, plan.removed)
    print("已还原: " + "、".join(changed) if changed else "没有改动")
    failed = report_check(setup_check.run(found))
    if found.runtime == COMPOSE:
        print("启动服务：在部署目录里执行 docker compose up -d --force-recreate")
    else:
        print("重启接口服务后生效。")
    if failed:
        print("配置已还原，但检查没有全部通过；要回到原来的配置，还原上面那份备份。")
    return failed
