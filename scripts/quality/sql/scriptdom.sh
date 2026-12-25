#!/usr/bin/env bash
# 准备 SQL 门禁的解析器：微软的 T-SQL 解析库 ScriptDom（MIT 许可），固定版本，按 sha256 核对，缓存在 ~/.cache/u8co。
# 标准输出两行：pwsh 的路径、ScriptDom 的 dll 路径。
set -euo pipefail

ROOT=$(cd "$(dirname "$(readlink -f "${BASH_SOURCE[0]}")")/../../.." && pwd)
VERSION=170.128.0
SHA256=badf72d57cc72c518d27170cc78e983b7bce2dfe32ec32674616aae36656e7ec
NAME=microsoft.sqlserver.transactsql.scriptdom
URL="https://api.nuget.org/v3-flatcontainer/${NAME}/${VERSION}/${NAME}.${VERSION}.nupkg"
DEST="${XDG_CACHE_HOME:-$HOME/.cache}/u8co/scriptdom-${VERSION}"
DLL="$DEST/Microsoft.SqlServer.TransactSql.ScriptDom.dll"

download() {
  local tmp
  tmp=$(mktemp -d)
  echo "正在下载 ScriptDom ${VERSION} 到 ${DEST}" >&2
  if ! curl -fsSL --retry 3 --retry-delay 2 -o "$tmp/package.zip" "$URL"; then
    rm -rf "$tmp"
    echo "下载 ScriptDom 失败：${URL}（curl 使用环境里的 https_proxy / HTTPS_PROXY）" >&2
    exit 1
  fi
  if ! echo "${SHA256}  $tmp/package.zip" | sha256sum -c - >/dev/null; then
    rm -rf "$tmp"
    echo "ScriptDom 的 sha256 与脚本中固定的值不一致，已删除，不会使用。" >&2
    exit 1
  fi
  mkdir -p "$DEST"
  python3 - "$tmp/package.zip" "$tmp/lib.dll" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1]) as pack, open(sys.argv[2], "wb") as out:
    out.write(pack.read("lib/net8.0/Microsoft.SqlServer.TransactSql.ScriptDom.dll"))
PY
  mv "$tmp/lib.dll" "$DLL"
  rm -rf "$tmp"
}

PWSH=$(bash "$ROOT/scripts/quality/pwsh.sh" --locate)
[[ -f "$DLL" ]] || download
printf '%s\n%s\n' "$PWSH" "$DLL"
