#!/usr/bin/env bash
# 在 Linux 上核对安装程序能否编译。用占位文件代替各程序，不联网，不产生可用的安装包。
# 用法：installer/tests/compile.sh [输出目录] [追加的 ISCC 参数 ...]
set -euo pipefail

image="amake/innosetup@sha256:8ad16e054eba11a6a1c1e0aed42e566a3b5b062f2210981355a25ea2240d55d6"
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
out="${1:-$work/out}"
[[ $# -gt 0 ]] && shift
mkdir -p "$out"

stub() {
  mkdir -p "$(dirname "$work/kit/$1")"
  printf 'stub\n' >"$work/kit/$1"
}
for name in co/bridge/out/u8co-bridge.exe co/bridge/out/u8co-bridge.exe.config co/InstallCommon.ps1 co/bridge/install.ps1 \
  api/windows/install-api.ps1 api/windows/ConnectionFile.ps1 api/windows/out/payload/SHA256SUMS \
  manager/u8co-manager.exe installer/remove-data.ps1 installer/read-connection.ps1 installer/check-logins.ps1 NOTICE.txt THIRD-PARTY-NOTICES.txt; do
  stub "$name"
done
cp "$repo/LICENSE" "$work/kit/LICENSE.txt"
cp -r "$repo/installer" "$work/installer"
rm -rf "$work/installer/out"
chmod -R a+rwX "$work" "$out"

args=(/Qp /DAppVersion=0.0.1 '/DKitDir=Z:\work\kit' '/DOutputDir=Z:\out' "$@")
docker run --rm --network none -v "$work:/work" -v "$out:/out" "$image" "${args[@]}" 'Z:\work\installer\setup.iss' 2>&1 |
  grep -vE '^[0-9a-f]+:(fixme|err):'
exit "${PIPESTATUS[0]}"
