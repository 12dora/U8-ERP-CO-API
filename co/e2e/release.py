"""正式桥发布：凭多通道门禁报告部署受保护的正式桥。

    python -m co.e2e.release --gate <合并 report.json> [--config <release.json>] [--dry-run]

校验规则只在本模块定义：门禁报告必须是多通道合并报告（kind=multi）、结论 PASS、每条通道
rollback_verified 为 true，且当前桥源码哈希与门禁一致。通过后持正式桥配置的独占通道锁，
在 protect.release_scope() 内先确认远端空闲（无会话标记、看门狗或快照），再上传脚本并在
屏蔽 SIGINT/SIGTERM 下调用 deploy_service，不建快照、不还原、不停其它服务。
本命令刻意忽略配置里的 business_hours：正式发布由人工按发布窗口发起，且不建快照、不占测试账套。
"""

from __future__ import annotations

import argparse
import json
import subprocess
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path
from zoneinfo import ZoneInfo

from co.e2e.bridge_job import SCRIPTS_DIR, deploy_service, local_hash, repo_root, save_log, upload_scripts
from co.e2e.context import Run
from co.e2e.engine import hold_signals, release_signals
from co.e2e.flow import make_remote
from co.e2e.kitpack import KIT_ROOTS
from co.e2e.lanelock import session_lock
from co.e2e.protect import release_config_path, release_scope
from co.e2e.remote import Remote, RemoteError, release_all
from co.e2e.report import git_sha
from co.e2e.safety import unique_report_dir
from co.e2e.settings import ConfigError, E2EConfig, load_lane, use


class ReleaseFailed(RuntimeError):
    """正式桥发布在建目录、上传或部署阶段失败：携带已擦除密钥的消息与日志目录。"""

    def __init__(self, message: str, report_dir: Path) -> None:
        self.message = message
        self.report_dir = report_dir
        super().__init__(f"{message}\n日志目录：{report_dir}\n请立即检查正式桥服务状态")


@dataclass(frozen=True)
class GateCheck:
    lanes: int
    git_sha: str
    head_sha: str
    source_hash: str
    note: str = ""


def load_gate(path: Path) -> dict:
    if not path.is_file():
        raise RuntimeError(f"找不到门禁报告 {path}")
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise RuntimeError(f"读不了门禁报告 {path}：{type(exc).__name__}") from None
    if not isinstance(data, dict):
        raise RuntimeError("门禁报告必须是 JSON 对象")
    return data


def kit_dirty(root: Path | None = None, paths: tuple[str, ...] = KIT_ROOTS) -> bool:
    """检查工作区在给定路径（缺省桥套件）下是否有未提交改动（含未跟踪文件）；git 不可用时保守返回 True。"""
    base = root or repo_root()
    try:
        done = subprocess.run(
            ["git", "-C", str(base), "status", "--porcelain", "-z", "--untracked-files=all", "--", *paths],
            check=False,
            capture_output=True,
            timeout=15,
        )
    except (OSError, subprocess.TimeoutExpired):
        return True
    if done.returncode != 0:
        return True
    return bool(done.stdout.strip(b"\0\r\n "))


def _git_quiet(args: list[str]) -> bool:
    try:
        done = subprocess.run(["git", "-C", str(repo_root()), *args], check=False, capture_output=True, timeout=15)
    except (OSError, subprocess.TimeoutExpired):
        return False
    return done.returncode == 0 and not done.stdout.strip(b"\0\r\n ")


def check_scripts(gate_sha: str) -> None:
    """部署脚本不在桥源码哈希里：要求它们没有未提交改动，且与门禁提交时相同，否则拒绝。"""
    rel = SCRIPTS_DIR.relative_to(repo_root()).as_posix()
    if not _git_quiet(["status", "--porcelain", "--untracked-files=all", "--", rel]):
        raise RuntimeError(f"部署脚本 {rel} 有未提交改动，拒绝发布")
    if not gate_sha or not _git_quiet(["diff", "--name-only", gate_sha, "HEAD", "--", rel]):
        raise RuntimeError(f"部署脚本 {rel} 与门禁提交不一致，拒绝发布")


def _check_lanes(report: dict) -> int:
    lanes = report.get("lanes")
    if not isinstance(lanes, list) or not lanes:
        raise RuntimeError("门禁报告缺少通道列表")
    for row in lanes:
        if not isinstance(row, dict):
            raise RuntimeError("门禁报告通道项格式错误")
        label = str(row.get("lane") or "?")
        if row.get("rollback_verified") is not True:
            raise RuntimeError(f"通道 {label} 的 rollback_verified 不是 true")
    return len(lanes)


def _check_shape(report: dict) -> int:
    if report.get("kind") != "multi":
        raise RuntimeError("门禁报告必须是多通道合并报告（co.e2e.multi）")
    if report.get("overall") != "PASS":
        raise RuntimeError(f"门禁报告结论不是 PASS（当前：{report.get('overall') or '空'}）")
    return _check_lanes(report)


def _resumed_note(report: dict) -> str:
    source = report.get("resumed_from")
    return f"注意：门禁报告是续跑合成的，部分结果沿用自 {source}\n" if source else ""


def verify_gate(report: dict, current_hash: str, head_sha: str, dirty: bool) -> GateCheck:
    lane_count = _check_shape(report)
    gate_hash = str(report.get("bridge_source_hash") or "").strip()
    if not gate_hash:
        raise RuntimeError("门禁报告缺少 bridge_source_hash")
    if not current_hash:
        raise RuntimeError("无法计算当前桥源码哈希")
    if gate_hash != current_hash:
        raise RuntimeError(
            f"当前桥源码哈希与门禁报告不一致（门禁 {gate_hash[:12]}，当前 {current_hash[:12]}）"
        )
    gate_sha = str(report.get("git_sha") or "").strip()
    note = _resumed_note(report)
    if gate_sha != head_sha:
        if dirty:
            raise RuntimeError("门禁 git_sha 与当前 HEAD 不同，且桥套件文件有未提交改动")
        note += (
            f"注意：当前 HEAD（{head_sha[:7] or '无'}）与门禁提交（{gate_sha[:7] or '无'}）不同，"
            "桥源码哈希一致且套件工作区干净，允许继续"
        )
    return GateCheck(lane_count, gate_sha, head_sha, gate_hash, note.strip())


def _stamp(cfg: E2EConfig) -> str:
    return datetime.now(ZoneInfo(cfg.timezone)).strftime("%Y%m%d-%H%M%S")


def _first_line(text: str) -> str:
    for line in text.splitlines():
        clean = line.strip()
        if clean:
            return clean
    return ""


def _assert_remote_idle(ctx: Run) -> None:
    idle = ctx.remote.assert_idle()
    save_log(ctx, "assert-idle.log", idle.out)
    ctx.add_step("assert-idle", idle.code == 0)
    if idle.code != 0:
        detail = _first_line(ctx.scrub(idle.out)) or "服务器存在会话标记、看门狗或快照"
        raise RuntimeError(f"远端不空闲，拒绝发布：{detail}")


def _deploy_in_scope(ctx: Run, expect_hash: str) -> bool:
    # 哈希不符时在接触远端之前拒绝；deploy_service 里另有打包前后的核对。
    if not expect_hash or local_hash() != expect_hash:
        raise RuntimeError("工作区的桥源码与门禁报告不一致，拒绝部署")
    _assert_remote_idle(ctx)
    try:
        ensured = ctx.remote.ensure_dirs()
        save_log(ctx, "ensure-dirs.log", ensured.out)
        ctx.add_step("ensure-dirs", ensured.code == 0)
        if ensured.code != 0:
            raise RuntimeError("ensure-dirs 失败")
        upload_scripts(ctx)
        held = hold_signals(ctx)
        try:
            return deploy_service(ctx, expect_hash=expect_hash)
        finally:
            release_signals(held)
    except Exception as exc:
        raise ReleaseFailed(ctx.scrub(str(exc))[:300], ctx.report_dir) from None


def deploy_release(cfg: E2EConfig, expect_hash: str, remote: Remote | None = None) -> bool:
    """在独占锁与 release_scope 内检查空闲、上传脚本并部署正式桥；返回 True 表示正式桥已是该构建而跳过部署。"""
    use(cfg)
    try:
        with session_lock(True), release_scope():
            report_dir = unique_report_dir(Path(cfg.report_dir), _stamp(cfg) + "-release")
            ctx = Run(False, report_dir, remote or make_remote())
            return _deploy_in_scope(ctx, expect_hash)
    finally:
        if remote is None:
            release_all()
        use(None)


def run_release(
    gate_path: Path,
    config_path: Path | None = None,
    dry_run: bool = False,
    remote: Remote | None = None,
) -> int:
    report = load_gate(gate_path)
    gate_sha = str(report.get("git_sha") or "").strip()
    head_sha = git_sha()
    print(f"门禁 git：{gate_sha or '无'}；当前 HEAD：{head_sha or '无'}")
    dirty = kit_dirty() if gate_sha != head_sha else False
    check = verify_gate(report, local_hash(), head_sha, dirty)
    check_scripts(gate_sha)
    cfg = load_lane(config_path if config_path is not None else release_config_path())
    sha7 = check.git_sha[:7] if check.git_sha else "无"
    print(f"门禁报告 PASS（{check.lanes} 条通道，git {sha7}）")
    if check.note:
        print(check.note)
    if dry_run:
        print(
            f"试运行（未接触远端）：目标 {cfg.host} 服务 {cfg.service_name}"
            f"（端口 {cfg.bridge_port}，目录 {cfg.bridge_root}，哈希 {check.source_hash[:12]}）"
        )
        return 0
    skipped = deploy_release(cfg, check.source_hash, remote)
    print("release ok（正式桥已是该构建，跳过部署）" if skipped else "release ok")
    return 0


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="凭多通道门禁报告部署受保护的正式桥。")
    parser.add_argument("--gate", required=True, metavar="文件", help="多通道合并门禁报告 report.json")
    parser.add_argument("--config", default="", metavar="文件", help="正式桥配置 JSON（缺省读 U8CO_RELEASE_CONFIG 或 ~/.config/u8co/release.json）")
    parser.add_argument("--dry-run", action="store_true", help="只做门禁与配置核对，打印目标信息，不接触远端")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    gate_path = Path(args.gate).expanduser()
    cfg_path = Path(args.config).expanduser() if args.config else None
    try:
        return run_release(gate_path, cfg_path, args.dry_run)
    except KeyboardInterrupt:
        print("收到中断")
        return 1
    except ReleaseFailed as exc:
        print(exc)
        return 1
    except (ConfigError, RuntimeError, RemoteError, OSError) as exc:
        print(str(exc)[:300])
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
