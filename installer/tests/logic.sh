#!/usr/bin/env bash
# 在容器里的 Wine 上运行 logic.iss 的测试，不联网。用法：installer/tests/logic.sh
set -euo pipefail

image="amake/innosetup@sha256:8ad16e054eba11a6a1c1e0aed42e566a3b5b062f2210981355a25ea2240d55d6"
installer="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cp -r "$installer" "$work/installer"
printf '# 注释\nU8SERVER=FROMFILE\nKEYNAME = 示例=名称\nPUSHURL=https://receiver.example.com/a?b=c\n' >"$work/answers.txt"
printf '\xef\xbb\xbf{\n "accounts": [\n  {"acc": "801", "password": "口令 1"}\n ]\n}\n' >"$work/push.json"
chmod -R a+rwX "$work"

# shellcheck disable=2016
docker run --rm --network none -e WINEDEBUG=-all -v "$work:/work" --entrypoint sh "$image" -c '
  iscc /Qp "/OZ:\\work" "Z:\\work\\installer\\tests\\logic.iss" &&
  { wine /work/logic-test.exe /VERYSILENT "/OUT=Z:\\work\\result.txt" "/ANSWERS=Z:\\work\\answers.txt" "/PUSHFILE=Z:\\work\\push.json" /U8SERVER=FROMCMD || true; }'
cat "$work/result.txt"
if grep -q '^FAIL' "$work/result.txt"; then exit 1; fi
[[ "$(grep -c '^OK' "$work/result.txt")" -ge 83 ]]
