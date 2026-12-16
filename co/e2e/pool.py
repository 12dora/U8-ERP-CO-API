"""调试通道池：按类挑选空闲通道并执行 session open，不排队、不等待。

    python -m co.e2e.pool list
    eval "$(python -m co.e2e.pool open --class main [--minutes N])"

站点配置文件：环境变量 U8CO_E2E_POOL，缺省 ~/.config/u8co/pool.json（样例见 co/e2e/pool.example.json）。
关闭会话照旧在导出环境后执行 python -m co.e2e.session close。除各通道 report.dir 下的 pool.lock 外不建租约文件。
锁探测统一使用 LOCK_SH|LOCK_NB，避免干扰同通道并行的共享命令（call / sql / audit）；
pool open 只对 pool.lock 加非阻塞独占锁（LOCK_EX|LOCK_NB），子进程工作目录固定为仓库根。
"""

from __future__ import annotations

import argparse
import fcntl
import json
import os
import subprocess
import sys
from pathlib import Path

from co.e2e import daytime
from co.e2e.kitpack import repo_root
from co.e2e.lanelock import lock_path_in
from co.e2e.markers import linux_marker_path_in
from co.e2e.session_ops import EXIT_REFUSED
from co.e2e.settings import ConfigError, E2EConfig, lane_assign, lane_env, lane_export, load_lane

ENV_POOL = "U8CO_E2E_POOL"
DEFAULT_POOL = "~/.config/u8co/pool.json"
EXIT_NO_IDLE = 3
POOL_LOCK = "pool.lock"


def pool_path() -> Path:
    return Path(os.environ.get(ENV_POOL) or DEFAULT_POOL).expanduser()


def load_pool(path: Path | None = None) -> dict[str, list[Path]]:
    target = path if path is not None else pool_path()
    if not target.is_file():
        raise ConfigError(f"找不到通道池配置 {target}。按 co/e2e/pool.example.json 写一份，或用 {ENV_POOL} 指定")
    try:
        raw = json.loads(target.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise ConfigError(f"读不了通道池配置 {target}：{type(exc).__name__}") from None
    if not isinstance(raw, dict) or not isinstance(raw.get("classes"), dict):
        raise ConfigError("通道池配置必须包含 classes 对象")
    return _parse_classes(raw["classes"])


def _parse_classes(raw: dict) -> dict[str, list[Path]]:
    out: dict[str, list[Path]] = {}
    for name, items in raw.items():
        if not isinstance(name, str) or not name.strip():
            raise ConfigError("通道类名必须是非空字符串")
        if not isinstance(items, list) or not items:
            raise ConfigError(f"通道类 {name} 必须是非空路径列表")
        paths: list[Path] = []
        for entry in items:
            if not isinstance(entry, str) or not entry.strip():
                raise ConfigError(f"通道类 {name} 含非法路径")
            paths.append(Path(entry.strip()).expanduser().resolve())
        out[name] = paths
    return out


def _is_locked(path: Path) -> bool:
    """用共享非阻塞锁探测是否存在独占持锁者，不阻塞并行的 call/sql/audit。"""
    if not path.is_file():
        return False
    try:
        fd = os.open(path, os.O_RDONLY)
    except FileNotFoundError:
        return False
    try:
        fcntl.flock(fd, fcntl.LOCK_SH | fcntl.LOCK_NB)
    except BlockingIOError:
        return True
    else:
        fcntl.flock(fd, fcntl.LOCK_UN)
        return False
    finally:
        os.close(fd)


def lane_state(cfg: E2EConfig) -> str:
    """只看本机状态（不连 SSH）：busy（独占锁被占）/ session（有 session.json）/ unusable / idle。"""
    root = Path(cfg.report_dir)
    try:
        if _is_locked(root / POOL_LOCK) or _is_locked(lock_path_in(root)):
            return "busy"
    except OSError:
        return "unusable"
    if linux_marker_path_in(root).is_file():
        return "session"
    return "idle"


def list_lanes(classes: dict[str, list[Path]]) -> list[str]:
    lines: list[str] = []
    for cls_name, paths in classes.items():
        lines.append(f"[{cls_name}]")
        for path in paths:
            try:
                cfg = load_lane(path)
                lines.append(f"  {cfg.account}  {lane_state(cfg):<8}  {path}")
            except ConfigError:
                lines.append(f"  -    invalid   {path}")
    return lines


def _try_pool_lock(report_dir: Path) -> int | None:
    report_dir.mkdir(parents=True, exist_ok=True)
    fd = os.open(report_dir / POOL_LOCK, os.O_RDWR | os.O_CREAT, 0o600)
    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        os.close(fd)
        return None
    except OSError:
        os.close(fd)
        raise
    return fd


def _open_command(minutes: int | None, allow_daytime: bool) -> list[str]:
    cmd = [sys.executable, "-m", "co.e2e.session", "open"]
    if minutes is not None:
        cmd.extend(["--watchdog-min", str(minutes)])
    if allow_daytime:
        cmd.append(daytime.FLAG)
    return cmd


def _run_open(cmd: list[str], env: dict[str, str]) -> int:
    root = repo_root()
    try:
        sys.stderr.fileno()
        direct = True
    except (AttributeError, OSError):
        direct = False
    if direct:
        done = subprocess.run(
            cmd, cwd=root, env=env, stdin=subprocess.DEVNULL, stdout=sys.stderr, stderr=sys.stderr, check=False
        )
        return done.returncode
    done = subprocess.run(
        cmd,
        cwd=root,
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        check=False,
    )
    if isinstance(done.stdout, str) and done.stdout:
        sys.stderr.write(done.stdout)
    return done.returncode


def _open_locked_lane(path: Path, root: Path, label: str, cmd: list[str]) -> tuple[str, str, str]:
    if linux_marker_path_in(root).is_file():
        return label, "session", "skip"
    try:
        if _is_locked(lock_path_in(root)):
            return label, "busy", "skip"
    except OSError:
        return label, "unusable", "skip"
    code = _run_open(cmd, lane_env(path))
    if code == 0:
        print(lane_export(path), flush=True)
        return label, "opened", "ok"
    if code == EXIT_REFUSED:
        return label, "refused", "skip"
    return label, f"退出码 {code}", "stop"


def _try_open_lane(path: Path, cmd: list[str]) -> tuple[str, str, str]:
    """尝试占锁并打开单条通道。返回 (通道标签, 状态, 动作: ok/skip/stop)。"""
    try:
        cfg = load_lane(path)
    except ConfigError:
        return path.stem, "invalid", "skip"
    label = cfg.account
    root = Path(cfg.report_dir)
    try:
        fd = _try_pool_lock(root)
    except OSError:
        return label, "unusable", "skip"
    if fd is None:
        return label, "busy", "skip"
    try:
        return _open_locked_lane(path, root, label, cmd)
    finally:
        os.close(fd)


def open_from_pool(
    classes: dict[str, list[Path]],
    cls_name: str,
    minutes: int | None = None,
    allow_daytime: bool = False,
) -> int:
    if cls_name not in classes:
        known = ", ".join(sorted(classes))
        print(f"未知通道类 {cls_name}（可选：{known}）", file=sys.stderr)
        return 1
    cmd = _open_command(minutes, allow_daytime)
    states: list[tuple[str, str]] = []
    for path in classes[cls_name]:
        label, state, outcome = _try_open_lane(path, cmd)
        if outcome == "ok":
            return 0
        if outcome == "stop":
            check_cmd = f"{lane_assign(path)} python -m co.e2e.session status"
            print(
                f"通道 {label} 打开失败（{state}），已停止尝试后续通道；请执行 {check_cmd}",
                file=sys.stderr,
            )
            return 1
        states.append((label, state))
    summary = ", ".join(f"{label}: {state}" for label, state in states)
    print(f"类 {cls_name} 没有空闲通道：{summary}", file=sys.stderr)
    return EXIT_NO_IDLE


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="通道池：查看各通道状态，或按类打开一条空闲通道的调试会话。")
    sub = parser.add_subparsers(dest="cmd", required=True)
    sub.add_parser("list", help="按类列出各通道的账套与本机状态（不连 SSH）")
    opened = sub.add_parser("open", help="按顺序挑一条空闲通道执行 session open，成功时向 stdout 输出 export 语句")
    opened.add_argument("--class", dest="cls", required=True, help="通道类名称（见 pool.json）")
    opened.add_argument("--minutes", type=int, default=None, help="看门狗分钟数，透传给 session open --watchdog-min")
    opened.add_argument(daytime.FLAG, action="store_true", help="业务时间内也允许打开（透传给 session open）")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    try:
        classes = load_pool()
        if args.cmd == "list":
            print("\n".join(list_lanes(classes)))
            return 0
        return open_from_pool(classes, args.cls, args.minutes, args.allow_daytime)
    except (ConfigError, RuntimeError, OSError) as exc:
        print(str(exc)[:300], file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
