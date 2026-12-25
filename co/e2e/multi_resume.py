"""多通道分片回归的续跑（`co.e2e.multi --resume <合并报告目录>`）：核对旧报告，挑出要重跑的用例，沿用其余结果。

沿用的结果与重跑的结果合成一份合并报告，凭据强度与整轮回归相同：桥源码哈希一致、旧提交到 HEAD 的改动不影响该用例、
同一天且 12 小时以内、所在通道核对过还原。任何一项说不清的都重跑或拒绝。规则说明见 co/e2e/README.md「续跑」。
"""

from __future__ import annotations

import re
import subprocess
from collections import Counter
from collections.abc import Callable, Iterable, Mapping
from dataclasses import dataclass
from datetime import datetime, timedelta
from pathlib import Path
from typing import TYPE_CHECKING
from zoneinfo import ZoneInfo

from co.e2e import daytime, shard_assign
from co.e2e.bridge_job import local_hash, repo_root
from co.e2e.case_deps import CASE_DIR, live_index
from co.e2e.casespec.coverage import ALL, matches, normalize_path, rule_for
from co.e2e.kitpack import KIT_ROOTS
from co.e2e.multi_report import LaneResult, clip
from co.e2e.release import kit_dirty, load_gate
from co.e2e.report import git_sha
from co.e2e.run_e2e import changed_paths

if TYPE_CHECKING:
    from co.e2e.multi import Lane, Options

MAX_AGE = timedelta(hours=12)
DIRTY_ROOTS = (*KIT_ROOTS, "co/e2e", "co/client")
REUSED = "REUSED"
_KEEP = ("PASS", "N/A")
_SHA = re.compile(r"[0-9a-f]{40,64}\Z")
_DIR = re.compile(r"multi-(\d{8}-\d{6})(?:-|\Z)")

Cases = dict[str, list[str]]


class ResumeError(ValueError):
    pass


@dataclass(frozen=True)
class Source:
    """旧的合并报告。since 是其中最早一批结果的开跑时间（它本身可能也是续跑出来的）。"""

    name: str
    report: dict
    since: datetime


@dataclass(frozen=True)
class Resume:
    source: Source
    head: str
    bridge_hash: str
    planned: Cases
    run: Cases
    kept: list[LaneResult]
    notes: list[str]


# ---- 旧报告能不能用 ----


def flag_problem(opts: Options) -> str:
    given = {"--dry-run": opts.dry_run, "--compose": opts.compose, "--force-deploy": opts.force_deploy}
    bad = [name for name, on in given.items() if on]
    return "--resume 不能和 " + "、".join(bad) + " 同用" if bad else ""


def since_of(report: dict, name: str) -> datetime:
    """最早一批结果的开跑时间：续跑报告记在 evidence_since，其余按目录名里的本机时间。"""
    text = report.get("evidence_since")
    try:
        if text:
            found = datetime.fromisoformat(str(text))
            if found.tzinfo is None:
                raise ValueError("没有时区")
            return found
        stamp = _DIR.match(name)
        if stamp is None:
            raise ValueError("目录名不是 multi-<时间>-…")
        return datetime.strptime(stamp.group(1), "%Y%m%d-%H%M%S").astimezone()
    except ValueError as exc:
        raise ResumeError(f"看不出旧报告的开跑时间：{exc}") from None


def load_source(folder: Path) -> Source:
    path = folder.expanduser().resolve()
    try:
        report = load_gate(path / "report.json")
    except RuntimeError as exc:
        raise ResumeError(str(exc)) from None
    return Source(path.name, report, since_of(report, path.name))


def shape_problem(report: dict) -> str:
    if report.get("kind") != "multi":
        return "旧报告不是多通道合并报告（co.e2e.multi）"
    if report.get("dry_run") is not False:
        return "旧报告是试运行，没有用例结果"
    if report.get("compose") is not None:
        return "旧报告是组合模式的回归，不能续跑"
    if not all(isinstance(report.get(key), list) for key in ("lanes", "tests")):
        return "旧报告缺少通道或用例列表"
    return ""


def age_problem(since: datetime, now: datetime, zones: Iterable[str]) -> str:
    if since > now:
        return "旧报告的开跑时间晚于现在"
    if now - since > MAX_AGE:
        return f"旧报告的结果超过 {int(MAX_AGE.total_seconds() // 3600)} 小时，请重新整轮回归"
    for zone in zones:
        tz = ZoneInfo(zone)
        if since.astimezone(tz).date() != now.astimezone(tz).date():
            return f"旧报告不是当天的（{zone}），用例按当天日期开单，请重新整轮回归"
    return ""


def is_ancestor(sha: str) -> bool:
    if _SHA.match(sha) is None:
        return False
    cmd = ["git", "-C", str(repo_root()), "merge-base", "--is-ancestor", sha, "HEAD"]
    try:
        return subprocess.run(cmd, check=False, capture_output=True, timeout=15).returncode == 0
    except (OSError, subprocess.TimeoutExpired):
        return False


def build_problem(report: dict, bridge_hash: str) -> str:
    if not bridge_hash or report.get("bridge_source_hash") != bridge_hash:
        return "当前桥源码哈希与旧报告不一致，请重新整轮回归"
    if not is_ancestor(str(report.get("git_sha") or "")):
        return "旧报告的 git_sha 为空或不是当前 HEAD 的祖先提交"
    if kit_dirty(paths=DIRTY_ROOTS):
        return "桥套件、co/e2e 或 co/client 有未提交改动，请先提交"
    return ""


# ---- 改动影响哪些用例 ----


def _harmless(path: str) -> bool:
    # 测试、文档和分片表不影响单条用例的结果；分片表的变化由逐通道的计划体现。
    return path == "co/e2e/shards.json" or path.endswith(".md") or path.startswith(("co/e2e/tests/", "co/client/tests/"))


def targets_of(path: str) -> tuple[str, ...]:
    """casespec 以外的改动文件影响的用例前缀。co/ 下没有对到具体用例的文件（含规则写明「不跑」的）一律影响全部。"""
    text = normalize_path(path)
    if _harmless(text):
        return ()
    hit = rule_for(text)
    found = hit[1] if hit else ()
    return ALL if not found and text.startswith("co/") else found


def _cases_of(path: str, catalog: tuple[str, ...]) -> set[str] | None:
    """一个改动文件影响的用例；None 表示影响全部。casespec 下的模块按代码里的依赖算（case_deps），推导不出来就算全部。"""
    text = normalize_path(path)
    if text.startswith(CASE_DIR) and not _harmless(text):
        try:
            return live_index().cases_of(text)
        except RuntimeError:
            return None
    targets = targets_of(path)
    if targets == ALL:
        return None
    return {name for name in catalog if any(matches(name, item) for item in targets)}


def affected(paths: Iterable[str], catalog: Iterable[str]) -> tuple[set[str], list[str]]:
    """（受影响的用例，影响全部用例的文件）。"""
    names = tuple(catalog)
    hits = {path: _cases_of(path, names) for path in paths}
    whole = [path for path, found in hits.items() if found is None]
    if whole:
        return set(names), whole
    return {name for found in hits.values() for name in found or ()} & set(names), []


# ---- 哪些结果可以沿用 ----


def _run_problem(row: dict, read: Callable[[str], dict | None]) -> str:
    """通道没有 PASS 时，只有失败全部来自用例才能沿用其余结果；看通道自己的报告有没有用例以外的失败原因。"""
    if row.get("reused_from") or (row.get("exit_code") == 0 and row.get("overall") == "PASS"):
        return ""
    if row.get("exit_code") != 1 or row.get("overall") != "FAIL":
        return f"通道没有正常跑完（退出码 {row.get('exit_code')}，判定 {row.get('overall') or '空'}）"
    own = read(str(row.get("report") or ""))
    if own is None:
        return "读不到通道自己的报告，不能确认失败只来自用例"
    if own.get("reasons") != []:
        return "通道有用例以外的失败原因"
    return ""


def lane_problem(rows: list[dict], account: str, read: Callable[[str], dict | None]) -> str:
    """这条通道的旧结果为什么一条都不能沿用；可以沿用时返回空串。"""
    if not rows:
        return "旧报告里没有这条通道"
    if any(row.get("account") != account for row in rows):
        return "账套与旧报告不同"
    if any(row.get("rollback_verified") is not True for row in rows):
        return "旧报告的 rollback_verified 不是 true"
    return next((text for text in (_run_problem(row, read) for row in rows) if text), "")


def good_tests(report: dict, label: str) -> dict[str, dict]:
    """旧报告里这条通道恰好一行且为 PASS 或 N/A 的用例。"""
    rows = [item for item in report["tests"] if isinstance(item, dict) and item.get("lane") == label and item.get("case")]
    seen = Counter(item["case"] for item in rows)
    return {item["case"]: item for item in rows if seen[item["case"]] == 1 and item.get("status") in _KEEP}


def split_lane(names: list[str], usable: set[str], always: set[str]) -> tuple[list[str], list[str]]:
    """（要跑的，沿用的）。有要跑的就带上 always（第 0 波，以及对账套里全部单据操作的末尾用例）；没有则这条通道不启动。"""
    if usable.issuperset(names):
        return [], list(names)
    run = [name for name in names if name in always or name not in usable]
    return run, [name for name in names if name not in run]


def lane_rows(report: dict, label: str) -> list[dict]:
    return [row for row in report["lanes"] if isinstance(row, dict) and row.get("lane") == label]


def kept_lane(source: Source, label: str, cases: list[str]) -> LaneResult:
    rows = lane_rows(source.report, label)
    tests = good_tests(source.report, label)
    body = {
        "overall": REUSED, "rollback_verified": all(row.get("rollback_verified") is True for row in rows),
        "tests": [dict(tests[name], reused=True) for name in cases],
    }
    names = "、".join(str(row.get("report") or "") for row in rows)
    return LaneResult(label, str(rows[0].get("account") or ""), None, body, None, names, len(cases), reused_from=source.name)


def _lane_reader(lane: Lane) -> Callable[[str], dict | None]:
    def read(name: str) -> dict | None:
        if not name or Path(name).name != name:
            return None
        try:
            return load_gate(lane.report_root / name / "report.json")
        except RuntimeError:
            return None

    return read


def _pick(source: Source, lanes: list[Lane], planned: Cases, changed: set[str], always: set[str]) -> tuple[Cases, list[LaneResult], list[str]]:
    run: Cases = {}
    kept: list[LaneResult] = []
    notes: list[str] = []
    for lane in lanes:
        label = lane.label
        problem = lane_problem(lane_rows(source.report, label), lane.cfg.account, _lane_reader(lane))
        usable = set() if problem else set(good_tests(source.report, label)) - changed
        run[label], keep = split_lane(planned[label], usable, always)
        if keep:
            kept.append(kept_lane(source, label, keep))
        notes.append(f"[{label}] 沿用 {len(keep)} 条，重跑 {len(run[label])} 条" + (f"（{problem}）" if problem else ""))
    return run, kept, notes


def prepare(folder: Path, lanes: list[Lane], planned: Cases, catalog: tuple[str, ...], tail: Iterable[str] = ()) -> Resume:
    """tail：分片表里各通道末尾的独占用例（记账、结账等）。核对旧报告并分出要重跑的用例。不满足条件抛 ResumeError，此时什么都没有启动。"""
    source = load_source(folder)
    head, bridge_hash = git_sha(), local_hash()
    zones = dict.fromkeys(lane.cfg.timezone for lane in lanes)
    problem = (
        shape_problem(source.report)
        or age_problem(source.since, daytime.current_time(), zones)
        or build_problem(source.report, bridge_hash)
    )
    if problem:
        raise ResumeError(problem)
    try:
        changed, whole = affected(changed_paths(source.report["git_sha"]), catalog)
    except RuntimeError as exc:
        raise ResumeError(str(exc)) from None
    run, kept, notes = _pick(source, lanes, planned, changed, {*shard_assign.wave0_of(list(catalog)), *tail})
    if whole:
        notes.insert(0, "下列改动影响全部用例，全部重跑：" + clip(whole))
    elif changed:
        notes.insert(0, f"改动影响 {len(changed)} 条用例")
    return Resume(source, head, bridge_hash, planned, run, kept, notes)


# ---- 合并之后 ----


def missing_pairs(planned: Mapping[str, list[str]], tests: list[dict]) -> list[str]:
    done = {(item.get("lane"), item.get("case")) for item in tests}
    return [f"{label}/{name}" for label, names in planned.items() for name in names if (label, name) not in done]


def _turned_na(resume: Resume, tests: list[dict]) -> list[str]:
    old = {(item.get("lane"), item.get("case")): item.get("status") for item in resume.source.report["tests"] if isinstance(item, dict)}
    rows = [(item.get("lane"), item.get("case")) for item in tests if not item.get("reused") and item.get("status") == "N/A"]
    return [f"{label}/{case}" for label, case in rows if old.get((label, case), "N/A") not in _KEEP]


def finish(report: dict, resume: Resume) -> dict:
    """在合并报告上补续跑的核对和来源字段。重跑通道的构建不是 HEAD 时不写 git_sha，这份报告不能再续跑或发布。"""
    ran = any(resume.run.values())
    same = not ran or (report["git_sha"], report["bridge_source_hash"]) == (resume.head, resume.bridge_hash)
    reasons = list(report["reasons"])
    if not same:
        reasons.append("重跑通道的构建与续跑开始时的提交不一致")
    missing = missing_pairs(resume.planned, report["tests"])
    if missing:
        reasons.append("缺通道用例结果：" + clip(missing))
    turned = _turned_na(resume, report["tests"])
    if turned:
        # 单独跑时可能缺前面用例留下的数据，跳过不能证明上次的失败已解决。
        reasons.append("上次失败、重跑后为 N/A，请整轮回归：" + clip(turned))
    out = dict(report, reasons=reasons, overall="FAIL" if reasons else "PASS")
    out.update(git_sha=resume.head if same else "", bridge_source_hash=resume.bridge_hash if same else "")
    out["resumed_from"] = resume.source.name
    if resume.kept:
        out["evidence_since"] = resume.source.since.isoformat()
    return out
