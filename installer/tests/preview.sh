#!/usr/bin/env bash
# 生成安装程序各页面的图片：在容器里的 Wine 上运行预览版安装程序（示例数据，不调用脚本，不联网）。
# 需要本机有 Xvfb 和文泉驿正黑字体；图片中的字体与 Windows 上不同，只用来核对布局。
# 用法：installer/tests/preview.sh 输出目录 [缩放百分比 ...]    缺省 100 150
set -euo pipefail

image="amake/innosetup@sha256:8ad16e054eba11a6a1c1e0aed42e566a3b5b062f2210981355a25ea2240d55d6"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
font="${PREVIEW_FONT:-/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc}"
out="$(mkdir -p "$1" && cd "$1" && pwd)"
shift
scales=("${@:-100}")
[[ $# -gt 0 ]] || scales=(100 150)
display=":${PREVIEW_DISPLAY:-97}"
work="$(mktemp -d)"
box="u8co-preview-$$"

cleanup() {
  docker rm -f "$box" >/dev/null 2>&1 || true
  [[ -n "${xvfb:-}" ]] && kill "$xvfb" 2>/dev/null
  rm -rf "$work"
}
trap cleanup EXIT

"$here/compile.sh" "$work/bin" /DPreview
mkdir -p "$work/fb"
reset_data() {
  rm -rf "$work/preview"
  mkdir -p "$work/preview/bridge-root" "$work/preview/api/config" "$work/preview/api/app" "$work/preview/events/app" "$work/preview/events/config"
  cp "$here"/samples/*.json "$work/preview/"
  cp "$here/samples/probe-host-u8folder-checked.json" "$work/preview/probe-host-problems.json"
  cp "$here/samples/probe-host-u8folder.json" "$work/preview/probe-host-edited.json"
  cp "$here/samples/probe-host-u8folder-checked.json" "$work/preview/probe-host-edited-checked.json"
  touch "$work/preview/example.pfx" "$work/preview/example.u8co-connect"
  chmod -R a+rwX "$work/preview"
}
# 模拟已经安装过：安装程序据此判断沿用现有设置。
mark_installed() {
  printf '{"allowedClients":["127.0.0.1"]}' >"$work/preview/bridge-root/config.json"
  touch "$work/preview/api/config/api.env" "$work/preview/api/app/u8co-api-service.exe"
  touch "$work/preview/events/config/config.json" "$work/preview/events/app/u8co-events-service.exe"
}
chmod -R a+rwX "$work"
Xvfb "$display" -screen 0 1400x1000x24 -fbdir "$work/fb" -ac -nolisten tcp >/dev/null 2>&1 &
xvfb=$!

start_box() {
  docker rm -f "$box" >/dev/null 2>&1 || true
  reset_data
  docker run -d --name "$box" --network none -e DISPLAY="$display" -e WINEDEBUG=-all -e LANG=C.UTF-8 \
    -v /tmp/.X11-unix:/tmp/.X11-unix -v "$work/bin:/bin-setup:ro" -v "$work/preview:/preview" \
    -v "$font:/font.ttc:ro" --entrypoint sleep "$image" 3600 >/dev/null
  # shellcheck disable=2016
  docker exec "$box" sh -c '
    cp /font.ttc "$HOME/.wine/drive_c/windows/Fonts/wqy.ttc"
    for name in "Microsoft YaHei UI" "Segoe UI" "Tahoma" "MS Shell Dlg 2"; do
      wine reg add "HKCU\\Software\\Wine\\Fonts\\Replacements" /v "$name" /d "WenQuanYi Zen Hei" /f
    done
    wine reg add "HKCU\\Control Panel\\Desktop" /v LogPixels /t REG_DWORD /d '"$(($1 * 96 / 100))"' /f' >/dev/null 2>&1
}

# 每页一张图，直到程序结束。
capture() {
  local name="$1" count=0 idle=0 page="" last=""
  while [[ "$(docker top "$box")" == *"$2"* ]]; do
    if [[ ! -s "$work/preview/page.txt" ]]; then
      idle=$((idle + 1))
      ((idle < 200)) || { echo "$name：没有等到下一页" >&2; docker exec "$box" wineserver -k || true; return; }
      sleep 0.2
      continue
    fi
    idle=0
    page="$(cat "$work/preview/page.txt")"
    # 同一页再次出现，说明这一页没有通过检查。
    [[ "$page" != "$last" ]] || { echo "$name：停在第 $count 张" >&2; docker exec "$box" wineserver -k || true; rm -f "$work/preview/page.txt"; return; }
    last="$page"
    count=$((count + 1))
    sleep 0.3
    python3 "$here/xwd2png.py" "$work/fb/Xvfb_screen0" "$out/$name-$(printf %02d "$count")-$page.png"
    rm -f "$work/preview/page.txt"
    [[ "$page" != uninstall ]] || { docker exec "$box" wineserver -k || true; return; }
    sleep 0.5
  done
}

scene() {
  local scale="$1" name="$2"
  shift 2
  docker exec -d "$box" wine /bin-setup/U8-ERP-CO-API-setup-0.0.1.exe '/PREVIEWDIR=Z:\preview' "/SCENE=$name" \
    '/BRIDGEROOT=Z:\preview\bridge-root' '/APIROOT=Z:\preview\api' '/EVENTSROOT=Z:\preview\events' "$@"
  sleep 3
  capture "$name-$scale" 'U8-ERP-CO-API-setup'
}

for scale in "${scales[@]}"; do
  start_box "$scale"
  scene "$scale" full /COMPONENTS=bridge,api,events,manager /PUSHURL=https://receiver.example.com/u8co-events /ACCOUNTS=801,802 /WRITABLEACCOUNTS=802 /APICLIENTS=192.0.2.10 '/PFX=Z:\preview\example.pfx' /KEYNAME=app-a
  mark_installed
  scene "$scale" update
  docker exec -d "$box" sh -c 'wine "$HOME/.wine/drive_c/Program Files/U8-ERP-CO-API/unins000.exe" "/PREVIEWDIR=Z:\preview"'
  sleep 3
  capture "uninstall-$scale" 'unins000'
  start_box "$scale"
  scene "$scale" bridge /COMPONENTS=bridge,manager /ACCOUNTS=801 /BRIDGECLIENTS=192.0.2.20
  start_box "$scale"
  scene "$scale" remote /COMPONENTS=api,manager '/CONNECTFILE=Z:\preview\example.u8co-connect' /KEYNAME=app-a
  # 只装事件推送服务；账套多于一页显示的行数。
  start_box "$scale"
  scene "$scale" events /COMPONENTS=events,manager '/PUSHURL=https://receiver.example.com/u8co-events?key=example' /EVENTSPORT=8091 \
    /ACCOUNTS=801,802,803,998,999 /BRIDGEURL=http://192.0.2.10:18089/u8co '/BRIDGEKEYFILE=Z:\preview\example.pfx'
  start_box "$scale"
  scene "$scale" failed /ACCOUNTS=801 /KEYNAME=app-a
  start_box "$scale"
  scene "$scale" old
  start_box "$scale"
  scene "$scale" unsupported
  # 没有找到 U8：指定目录后检查，一次认出、一次认不出。
  start_box "$scale"
  scene "$scale" u8folder /ACCOUNTS=801 /KEYNAME=app-a '/CHECKFOLDER=D:\U8SOFT'
  start_box "$scale"
  scene "$scale" badfolder /COMPONENTS=api,manager /BRIDGEURL=http://192.0.2.10:18089/u8co '/BRIDGEKEYFILE=Z:\preview\example.pfx' /KEYNAME=app-a \
    '/CHECKFOLDER=D:\Backup\U8SOFT'
  # 检查通过后又改了目录：结果作废。
  start_box "$scale"
  scene "$scale" edited /ACCOUNTS=801 /BRIDGEURL=http://192.0.2.10:18089/u8co '/BRIDGEKEYFILE=Z:\preview\example.pfx' /KEYNAME=app-a \
    '/CHECKFOLDER=D:\U8SOFT' '/EDITFOLDER=D:\Other'
  start_box "$scale"
  scene "$scale" problems /DIALOG=problems
  start_box "$scale"
  scene "$scale" license /DIALOG=license
  start_box "$scale"
  scene "$scale" password /DIALOG=password
done
ls "$out" | wc -l
