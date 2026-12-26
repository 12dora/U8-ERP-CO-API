#!/usr/bin/env bash
# 开发命令入口（Linux、macOS、Git Bash），用法见 ./dev.sh --help 和 docs/development.md。只需要 uv。
set -euo pipefail

ROOT=$(cd "$(dirname "$(readlink -f "${BASH_SOURCE[0]}")")" && pwd)
if ! command -v uv >/dev/null 2>&1; then
  echo "未找到 uv。安装方法：https://docs.astral.sh/uv/getting-started/installation/" >&2
  exit 1
fi
exec uv run --quiet --frozen --project "$ROOT/api" python "$ROOT/scripts/dev/dev.py" "$@"
