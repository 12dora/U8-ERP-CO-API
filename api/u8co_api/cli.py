"""命令 u8co-api：不带参数启动服务，带子命令时转给对应模块。新增子命令只在 COMMANDS 里加一行。"""

from __future__ import annotations

import sys
from importlib import import_module

# 子命令 -> （模块:函数，说明）。按此顺序显示。
COMMANDS = {
    "setup": ("setup_cli:main", "生成和检查部署目录"),
    "status": ("status_cli:main", "查看服务运行状态"),
    "keys": ("keys_cli:main", "管理调用方密钥"),
    "oidc": ("oidc_cli:main", "管理 OIDC 信任项"),
    "tls": ("tls_import:main", "导入 HTTPS 证书"),
    "policy": ("write_policy_cli:main", "管理写入策略"),
    "stats": ("stats_cli:main", "查看本机的调用记录"),
    "accounts": ("accounts_cli:main", "查询已配置账套的名称"),
    "backup": ("backup_cli:backup", "备份部署目录的配置"),
    "restore": ("backup_cli:restore", "从备份还原配置"),
    "restore-review": ("backup_widening:main", "比较两份配置的权限放宽项（供还原脚本使用）"),
}
USAGE = "\n".join(
    (
        "用法：",
        "  u8co-api              启动服务（配置见环境变量）",
        *(f"  {f'u8co-api {name} ...':<22}{note}，用法见 u8co-api {name} --help" for name, (_module, note) in COMMANDS.items()),
    )
)


def main(argv: list[str] | None = None) -> int:
    args = sys.argv[1:] if argv is None else argv
    _tolerant_output()
    if not args:
        from u8co_api.main import main as serve

        serve()
        return 0
    if args[0] in COMMANDS:
        # 用到时才导入：启动服务和其他子命令不付这份开销。
        module, function = COMMANDS[args[0]][0].split(":")
        return getattr(import_module(f"u8co_api.{module}"), function)(args[1:])
    if args[0] in ("-h", "--help"):
        print(USAGE)
        return 0
    print(USAGE, file=sys.stderr)
    return 2


def _tolerant_output() -> None:
    # 终端编码显示不了的字符（如 Windows 上的非中文代码页）转义输出，不因此报错退出。
    for stream in (sys.stdout, sys.stderr):
        reconfigure = getattr(stream, "reconfigure", None)
        if reconfigure is not None:
            reconfigure(errors="backslashreplace")
