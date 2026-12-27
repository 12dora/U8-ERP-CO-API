#!/usr/bin/env bash
# 代码异味门禁：Ruff（Python）、文件与函数长度、PowerShell AST、C#（lizard）、SQL（ScriptDom 解析并对照库结构快照），
# 以及版本号与第三方组件声明的一致性。
# 任一失败则以非 0 退出。没有基线，超限就是失败。仓库带有霰弹工具（api/tools/quality_gates）时另查跨文件重复。
# 已有 uv 缓存、pwsh 和 ScriptDom 时不再访问网络。
set -euo pipefail

SOURCE=$(readlink -f "${BASH_SOURCE[0]}")
ROOT=$(cd "$(dirname "$SOURCE")/.." && pwd)
cd "$ROOT"

RUFF_VERSION=0.16.9
LIZARD_VERSION=1.17.13
CHANGED=0

usage() {
  cat <<'EOF'
用法: scripts/check-quality.sh [--changed]

  检查 Python 异味（Ruff）、文件 / 函数长度、PowerShell 的解析和圈复杂度，
  co/**/*.cs、api/windows/src/*.cs 的文件行数和 lizard 函数度量，以及源码里 SQL 的语法、对象、列和危险写法；
  仓库带有霰弹工具时另查生产 Python 的跨文件重复；核对版本号和第三方组件声明。
  --changed    只检查相对 HEAD 有改动的文件（含未跟踪文件）
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --changed) CHANGED=1 ;;
    -h|--help) usage; exit 0 ;;
    *)
      echo "未知参数: $1" >&2
      usage >&2
      exit 2
      ;;
  esac
  shift
done

# 可选的本仓库钩子：存在时在当前 shell 中读入（可用 CHANGED；需要改在别处执行时由钩子 exec）。
if [[ -f "$ROOT/internal/check-quality-hook.sh" ]]; then
  . "$ROOT/internal/check-quality-hook.sh"
fi

if ! command -v python3 >/dev/null 2>&1 || ! python3 -c 'import sys' >/dev/null 2>&1; then
  cat >&2 <<'EOF'
未找到可用的 python3。
体积门禁是标准库脚本，需要 python3 能执行。
EOF
  exit 1
fi

if ! command -v uvx >/dev/null 2>&1; then
  cat >&2 <<EOF
未找到 uvx。
Python 异味检查固定使用 uvx ruff@${RUFF_VERSION}。
C# 函数度量固定使用 uvx --from lizard==${LIZARD_VERSION} lizard。
两者都不装进本仓库。
请安装 uv（https://docs.astral.sh/uv/），装好后 PATH 里会有 uvx。
EOF
  exit 1
fi

declare -a CHANGED_FILES=()
if [[ "$CHANGED" -eq 1 ]]; then
  if ! git rev-parse --is-inside-work-tree >/dev/null 2>&1; then
    echo "--changed 需要在 git 工作区里运行" >&2
    exit 2
  fi
  while IFS= read -r -d '' file; do
    [[ -n "$file" ]] && CHANGED_FILES+=("$file")
  done < <(git diff -z --name-only --diff-filter=ACMR HEAD; git ls-files -z --others --exclude-standard)
fi

# 原样引入的第三方工具（api/tools/testmap 选测、api/tools/quality_gates 霰弹门禁）：与上游保持一致，不按本仓库规则检查。
# ruff.toml 的 exclude 和 scripts/quality/sizes.py 的 VENDORED 是同一份清单；--changed 把文件逐个传给 ruff，
# exclude 对显式传入的路径不生效，所以这里也要滤掉。
is_vendored() {
  [[ "$1" == api/tools/testmap/* || "$1" == api/tools/quality_gates/* ]]
}

# 与 ruff.toml 的 include 一致：api/、co/、events/、mcp/ 下的 Python，以及 scripts/ 里的泄露扫描、文档站点、SQL 门禁脚本和测试。
is_app_py() {
  [[ "$1" == *.py ]] || return 1
  is_vendored "$1" && return 1
  [[ "$1" == api/* || "$1" == co/* || "$1" == events/* || "$1" == mcp/* ]] && return 0
  [[ "$1" == scripts/scan-public.py || "$1" == scripts/docs/*.py || "$1" == scripts/tests/* \
    || "$1" == scripts/compat_cs.py || "$1" == scripts/dev/*.py || "$1" == scripts/quality/sql/*.py \
    || "$1" == scripts/quality/check_version.py || "$1" == scripts/quality/check_msg_decision.py \
    || "$1" == scripts/quality/notices*.py ]]
}

# 与 cs_metrics.py 一致：co/ 下的 C#（co/bridge 等）、API 的 Windows 宿主程序和 SQL 门禁自己的 C#。各项检查都按目录遍历，缺少的目录直接跳过。
is_co_cs() {
  [[ "$1" == co/*.cs || "$1" == api/windows/src/*.cs || "$1" == scripts/quality/sql/*.cs ]]
}

# SQL 段会受影响的文件：带 SQL 的源码、门禁本身和库结构快照。
is_sql_source() {
  [[ "$1" == co/* || "$1" == api/* || "$1" == events/* || "$1" == mcp/* ]] && [[ "$1" == *.cs || "$1" == *.py || "$1" == *.sql ]] && return 0
  [[ "$1" == *.sql || "$1" == scripts/compat* || "$1" == scripts/quality/sql/* || "$1" == internal/sql-schema/* ]]
}

# 霰弹门禁的扫描范围（与 scripts/quality/shotgun.json 的 scan_roots 一致；测试目录不参与）。
is_shotgun_py() {
  [[ "$1" == shotgun-owners.json ]] && return 0
  [[ "$1" == *.py ]] || return 1
  [[ "$1" == */tests/* ]] && return 1
  [[ "$1" == api/u8co_api/* || "$1" == co/client/* || "$1" == mcp/u8co_mcp/* || "$1" == events/u8co_events/* ]]
}

py_version=$(python3 -c 'import sys; print("%d.%d.%d" % sys.version_info[:3])')
echo "python3 ${py_version}"
echo "ruff ${RUFF_VERSION}（uvx ruff@${RUFF_VERSION}）"
echo "lizard ${LIZARD_VERSION}（uvx --from lizard==${LIZARD_VERSION} lizard）"

declare -a RUFF_TARGETS=()
declare -a SIZE_ARGS=()
declare -a PS_FILES=()
declare -a CS_FILES=()
SHOTGUN_CHANGED=0
SQL_CHANGED=0
if [[ "$CHANGED" -eq 1 ]]; then
  SIZE_ARGS=(--subset)
  for file in "${CHANGED_FILES[@]}"; do
    SIZE_ARGS+=("$file")
    if is_app_py "$file"; then
      RUFF_TARGETS+=("$file")
    fi
    if [[ "$file" == *.ps1 ]]; then
      PS_FILES+=("$file")
    fi
    if is_co_cs "$file"; then
      CS_FILES+=("$file")
    fi
    if is_sql_source "$file"; then
      SQL_CHANGED=1
    fi
    if is_shotgun_py "$file"; then
      SHOTGUN_CHANGED=1
    fi
  done
fi

ruff_status=0
size_status=0
ps_status=0
cs_status=0
sql_status=0
shotgun_status=0

format_ruff() {
  # python3 - 用标准输入读脚本。JSON 必须走参数文件，不能再走管道。
  python3 - "$ROOT" "$1" <<'PY'
import json, re, sys
from pathlib import Path

root = Path(sys.argv[1])
limits = {"C901": 10, "PLR0912": 12, "PLR0913": 5, "PLR0915": 50}
metric_re = re.compile(r"\((\d+)\s*>")
name_re = re.compile(r"`([^`]+)`")
raw = Path(sys.argv[2]).read_text(encoding="utf-8")
try:
    diags = json.loads(raw or "[]")
except json.JSONDecodeError:
    sys.stderr.write(raw)
    raise SystemExit(1)
rows = []
for diag in diags:
    code = diag.get("code")
    if code not in limits:
        continue
    matched = metric_re.search(diag.get("message") or "")
    metric = matched.group(1) if matched else "?"
    path = Path(diag.get("filename") or "")
    if path.is_absolute():
        try:
            path = path.resolve().relative_to(root)
        except ValueError:
            pass
    line = diag.get("location", {}).get("row", 1)
    named = name_re.search(diag.get("message") or "")
    suffix = f" name={named.group(1)}" if named else ""
    rows.append(f"{path.as_posix()}:{line} {code} metric={metric} limit={limits[code]}{suffix}")
if rows:
    print("\n".join(rows))
    print(f"ruff FAIL {len(rows)}")
    raise SystemExit(1)
print("ruff OK")
PY
}

run_ruff() {
  local -a cmd=(uvx "ruff@${RUFF_VERSION}" check --config "$ROOT/ruff.toml" --output-format json --no-cache)
  if [[ "$CHANGED" -eq 1 ]]; then
    if [[ ${#RUFF_TARGETS[@]} -eq 0 ]]; then
      echo "ruff SKIP 没有 Python 改动"
      return 0
    fi
    cmd+=("${RUFF_TARGETS[@]}")
  else
    cmd+=(.)
  fi
  local out err rc
  err=$(mktemp)
  set +e
  out=$("${cmd[@]}" 2>"$err")
  rc=$?
  set -e
  if [[ "$rc" -gt 1 ]]; then
    cat "$err" >&2
    rm -f "$err"
    echo "Ruff 运行失败（退出码 ${rc}）。需要能执行 uvx ruff@${RUFF_VERSION}。" >&2
    return 1
  fi
  if [[ -s "$err" ]]; then
    cat "$err" >&2
  fi
  rm -f "$err"
  local json
  json=$(mktemp)
  printf '%s' "$out" > "$json"
  set +e
  format_ruff "$json"
  rc=$?
  set -e
  rm -f "$json"
  return "$rc"
}

echo "======== Ruff ========"
if run_ruff; then
  ruff_status=0
else
  ruff_status=$?
fi

echo "======== 体积 ========"
if python3 "$ROOT/scripts/quality/sizes.py" "${SIZE_ARGS[@]}"; then
  size_status=0
else
  size_status=$?
fi

echo "======== PowerShell ========"
run_ps() {
  if [[ "$CHANGED" -eq 1 && ${#PS_FILES[@]} -eq 0 ]]; then
    echo "ps SKIP 没有 ps1 改动"
    return 0
  fi
  if [[ "$CHANGED" -eq 1 ]]; then
    bash "$ROOT/scripts/quality/pwsh.sh" --smell -- "${PS_FILES[@]}"
    return $?
  fi
  bash "$ROOT/scripts/quality/pwsh.sh" --smell
}

if run_ps; then
  ps_status=0
else
  ps_status=$?
fi

echo "======== C# ========"
run_cs() {
  if [[ "$CHANGED" -eq 1 && ${#CS_FILES[@]} -eq 0 ]]; then
    echo "cs SKIP 没有 C# 改动"
    return 0
  fi
  if [[ "$CHANGED" -eq 1 ]]; then
    python3 "$ROOT/scripts/quality/cs_metrics.py" --subset -- "${CS_FILES[@]}"
    return $?
  fi
  python3 "$ROOT/scripts/quality/cs_metrics.py"
}

run_cs || cs_status=$?

echo "======== SQL ========"
run_sql() {
  if [[ "$CHANGED" -eq 1 && "$SQL_CHANGED" -eq 0 ]]; then
    echo "sql SKIP 没有带 SQL 的改动"
    return 0
  fi
  # 别名、临时表和常量会跨文件引用，所以有改动就查全部。
  local status=0
  python3 "$ROOT/scripts/quality/sql/check_sql.py" || status=1
  # 表名不在字符串常量里的拼接处：新出现的要评审（与 co/bridge/res/compat-refs.txt 的覆盖有关）。
  (cd "$ROOT" && python3 -m unittest -q scripts.tests.test_gen_compat_refs.ConcatSitesTest) || status=1
  return "$status"
}

run_sql || sql_status=$?

echo "======== 霰弹 ========"
run_shotgun() {
  if [[ "$CHANGED" -eq 1 && "$SHOTGUN_CHANGED" -eq 0 ]]; then
    echo "shotgun SKIP 没有生产 Python 改动"
    return 0
  fi
  if [[ ! -d "$ROOT/api/tools/quality_gates" ]]; then
    echo "shotgun SKIP 没有 api/tools/quality_gates（公开仓库不含该工具）"
    return 0
  fi
  # 跨文件比较，必须扫全部生产文件（逐文件特征有缓存，热启动不到 1 秒）。
  # 存量清理后收紧基线：同一命令末尾加 --update。确属有意重复，在该行或上一行写「霰弹豁免：理由」。
  PYTHONPATH="$ROOT/api" python3 -m tools.quality_gates.runner --repo "$ROOT" \
    --config "$ROOT/scripts/quality/shotgun.json" --only-shotgun
}

run_shotgun || shotgun_status=$?

echo "======== 消息判定 ========"
msg_status=0
if [[ "$CHANGED" -eq 1 ]]; then
  python3 -B "$ROOT/scripts/quality/check_msg_decision.py" --subset "${CHANGED_FILES[@]}" || msg_status=$?
else
  python3 -B "$ROOT/scripts/quality/check_msg_decision.py" || msg_status=$?
fi

echo "======== 版本与声明 ========"
# 版本号以仓库根的 VERSION 为准，第三方组件声明与锁文件一致；与改动范围无关，每次都查。
release_status=0
python3 -B "$ROOT/scripts/quality/check_version.py" || release_status=1
python3 -B "$ROOT/scripts/quality/notices.py" --check || release_status=1

label() {
  if [[ "$1" -eq 0 ]]; then
    echo "通过"
  else
    echo "失败"
  fi
}

echo "======== 汇总 ========"
echo "Ruff        $(label "$ruff_status")"
echo "体积        $(label "$size_status")"
echo "PowerShell  $(label "$ps_status")"
echo "C#          $(label "$cs_status")"
echo "SQL         $(label "$sql_status")"
echo "霰弹        $(label "$shotgun_status")"
echo "消息判定    $(label "$msg_status")"
echo "版本与声明  $(label "$release_status")"
if [[ "$ruff_status" -eq 0 && "$size_status" -eq 0 && "$ps_status" -eq 0 && "$cs_status" -eq 0 && "$sql_status" -eq 0 && "$shotgun_status" -eq 0 \
  && "$msg_status" -eq 0 && "$release_status" -eq 0 ]]; then
  echo "通过"
  exit 0
fi
echo "未通过"
exit 1
