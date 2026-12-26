"""开发命令：dev.sh 和 dev.ps1 都只转到这里。在 api/ 的虚拟环境里运行。"""

from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
from collections.abc import Callable
from pathlib import Path

from running import DEFAULT_BRIDGE_PORT, DEFAULT_PORT, DevError, run

ROOT = Path(__file__).resolve().parents[2]
_PROJECT = ("uv", "run", "--frozen", "pytest", "-q")
_PLAIN = ("uv", "run", "--no-project", "--python", "3.12", "--with", "cryptography", "--with", "pytest")
_PLAIN += ("--with", "pytest-xdist", "python", "-m", "pytest", "-q")
# 测试套件：目录前缀 → (运行目录, 命令, 不给路径时跑的目录)。
SUITES: dict[str, tuple[str, tuple[str, ...], tuple[str, ...]]] = {
    "api": ("api", _PROJECT, ("api/tests",)),
    "events": ("events", _PROJECT, ("events/tests",)),
    "co": (".", _PLAIN, ("co/client/tests", "co/simbridge/tests", "co/e2e/tests", "co/probe/tests")),
    "mcp": (".", _PLAIN, ("mcp/tests",)),
    "scripts": (".", _PLAIN, ("scripts/tests",)),
}


def main(argv: list[str] | None = None) -> int:
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(errors="backslashreplace")
    args, extra = _parser().parse_known_args(argv)
    if extra and args.command not in ("check", "bridge", "build-bridge"):
        _parser().error(f"不认识的参数：{' '.join(extra)}")
    commands: dict[str, Callable[[], int]] = {
        "run": lambda: run(ROOT, args),
        "test": lambda: test(args.paths),
        "check": lambda: _bash("scripts/check-quality.sh", *extra),
        "docs": lambda: _bash("scripts/docs/build-api-site.sh", "dist/api-site"),
        "bridge": lambda: _dev_ps1("bridge", *extra),
        "build-bridge": lambda: _dev_ps1("build-bridge", *extra),
    }
    try:
        return commands[args.command]()
    except DevError as exc:
        print(exc, file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="dev", description="U8 CO 开发命令，说明见 docs/development.md")
    commands = parser.add_subparsers(dest="command", required=True, metavar="命令")
    start = commands.add_parser("run", help="启动 API（改代码后自动重新加载）和模拟桥，打印地址和密钥")
    start.add_argument("--port", type=int, default=DEFAULT_PORT, help=f"API 端口，缺省 {DEFAULT_PORT}")
    start.add_argument("--bridge", metavar="连接文件", help="改连测试系统的真实桥，不启动模拟桥")
    start.add_argument(
        "--bridge-port", type=int, default=DEFAULT_BRIDGE_PORT, help=f"模拟桥端口，缺省 {DEFAULT_BRIDGE_PORT}"
    )
    tests = commands.add_parser("test", help="运行离线测试；可给出仓库内的测试文件或目录")
    tests.add_argument("paths", nargs="*", metavar="路径")
    commands.add_parser("check", help="代码质量门禁；后面的参数原样传给 scripts/check-quality.sh")
    commands.add_parser("docs", help="生成文档站点到 dist/api-site")
    commands.add_parser("build-bridge", help="编译桥并自检（仅 Windows）")
    commands.add_parser("bridge", help="桥的测试实例 up | status | logs | down（仅 Windows，管理员）")
    return parser


def test(paths: list[str]) -> int:
    """每个套件跑一次，全部跑完再返回；任何一个失败即失败。"""
    failed = [suite for suite, wanted in _plan(paths).items() if _run_suite(suite, wanted, bool(paths)) != 0]
    if failed:
        print(f"未通过：{'、'.join(failed)}", file=sys.stderr)
    return 1 if failed else 0


def _plan(paths: list[str]) -> dict[str, list[str]]:
    if not paths:
        return {suite: list(spec[2]) for suite, spec in SUITES.items()}
    plan: dict[str, list[str]] = {}
    for raw in paths:
        name, mark, node = raw.partition("::")
        path = _locate(name)
        suite = path.parts[0] if path.parts else ""
        if suite not in SUITES:
            raise DevError(f"{raw} 不属于任何测试套件：{'、'.join(SUITES)}")
        plan.setdefault(suite, []).append(path.as_posix() + mark + node)
    return plan


def _locate(name: str) -> Path:
    """路径先按当前目录解析，再按仓库根目录、api 目录解析；返回相对仓库根目录的路径。"""
    for base in (Path.cwd(), ROOT, ROOT / "api"):
        path = (base / name).resolve()
        if path.exists() and path.is_relative_to(ROOT):
            return path.relative_to(ROOT)
    raise DevError(f"仓库里没有 {name}")


def _run_suite(suite: str, wanted: list[str], chosen: bool) -> int:
    folder, command, _ = SUITES[suite]
    prefix = "" if folder == "." else folder + "/"
    targets = [item.removeprefix(prefix) for item in wanted]
    parallel = [] if chosen or suite == "events" else ["-n", "auto"]
    env = {**os.environ, "PYTHONUTF8": "1"}
    if suite == "mcp":
        env["PYTHONPATH"] = str(ROOT / "mcp")
    print(f"== {suite}", flush=True)
    return subprocess.run([*command, *parallel, *targets], cwd=ROOT / folder, env=_outside(env), check=False).returncode


def _dev_ps1(*args: str) -> int:
    """桥的两个子命令在 dev.ps1 里实现（不依赖 uv，U8 服务器上直接可用），这里只转过去。"""
    if sys.platform != "win32":
        raise DevError("桥只能在 Windows 上编译和运行；其他系统可以推送后由 CI 编译（docs/development.md）")
    shell = shutil.which("powershell") or shutil.which("pwsh")
    if shell is None:
        raise DevError("找不到 PowerShell")
    command = [shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(ROOT / "dev.ps1"), *args]
    # 从 PowerShell 7 带来的 PSModulePath 会让 Windows PowerShell 装不上自带模块。
    env = {key: value for key, value in _outside(os.environ).items() if key.upper() != "PSMODULEPATH"}
    return subprocess.run(command, cwd=ROOT, env=env, check=False).returncode


def _bash(script: str, *args: str) -> int:
    return subprocess.run([_find_bash(), script, *args], cwd=ROOT, env=_outside(os.environ), check=False).returncode


def _find_bash() -> str:
    found = shutil.which("bash")
    if sys.platform == "win32":
        # PATH 里的 bash 可能是 WSL 的，看不到 Windows 上的 uv；用 Git 自带的。
        git = shutil.which("git")
        found = str(Path(git).resolve().parents[1] / "bin" / "bash.exe") if git else None
    if found is None or not Path(found).exists():
        raise DevError("需要 bash（Windows 上由 Git for Windows 提供）")
    return found


def _outside(env) -> dict[str, str]:
    """去掉本进程的虚拟环境，子命令用各自的环境。"""
    return {key: value for key, value in env.items() if key != "VIRTUAL_ENV"}


if __name__ == "__main__":
    sys.exit(main())
