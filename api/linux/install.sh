#!/bin/sh
# U8 CO API Linux 安装与升级脚本（POSIX sh，支持离线镜像包）。
# 发布流水线替换 @VERSION@ 与 @IMAGE_PREFIX@；未替换时须通过选项传入。
set -eu

VERSION="@VERSION@" IMAGE_PREFIX="@IMAGE_PREFIX@" DIR="/opt/u8co"
IMAGES_FILE="" PAIR_ADDR="" PAIR_CODE="" CONNECT_SRC="" LISTEN_ARG=""
ARCH="" API_IMAGE="" TMP_DIR="" SETUP_JSON=""
JSON_OUT=0 PREFIX_GIVEN=0 EXISTING=0 AUTO_KEY_FILE=0

usage() {
  cat <<'EOF'
用法：install.sh [选项]
  --dir DIR            部署目录（缺省 /opt/u8co）
  --image-prefix P     镜像仓库前缀（发布脚本已内置）
  --version V          镜像版本（发布脚本已内置）
  --images FILE        离线镜像包（未指定时自动查找当前目录）
  --pair HOST[:PORT]   U8 连接服务地址（缺省端口 18089）
  --pair-code CODE     配对码（XXXX-XXXX-XXXX-XXXX）
  --connect FILE       连接文件（*.u8co-connect，不删除原文件）
  --listen IP[:PORT]   API 服务监听地址（缺省 127.0.0.1:8080）
  --json | --help      JSON 输出最终结果 / 显示本说明
EOF
}

emit_err_json() {
  [ "$JSON_OUT" -eq 1 ] || return 0
  printf '{"ok":false,"error":{"message":"%s"}}\n' "$(printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' | tr '\n' ' ')"
}

info() { if [ "$JSON_OUT" -eq 1 ]; then printf '%s\n' "$*" >&2; else printf '%s\n' "$*"; fi; }
die() { printf '错误：%s\n' "$*" >&2; emit_err_json "$*"; exit 1; }
die_usage() { printf '错误：%s\n' "$*" >&2; emit_err_json "$*"; exit 2; }
cleanup() { _r=$?; [ -n "$TMP_DIR" ] && rm -rf "$TMP_DIR" 2>/dev/null || true; return "$_r"; }
on_signal() { printf '已中断：重新执行安装命令即可继续；提示配对已结束时，请重新生成安装命令。\n' >&2; emit_err_json "操作已中断，请重新执行安装命令"; exit 130; }

ensure_tmp() {
  [ -n "$TMP_DIR" ] && return 0
  TMP_DIR=$(mktemp -d) || die "无法创建临时目录"
  chmod 0700 "$TMP_DIR" || die "无法设置临时目录权限"
}

print_docker_install() {
  _id=""
  [ -r /etc/os-release ] && _id=$(awk -F= '$1=="ID"{gsub(/["'\'']/,"",$2);print tolower($2);exit}' /etc/os-release)
  printf '错误：未检测到可用的 Docker 或 Docker Compose（须 2.20.2 及以上版本）。\n本脚本不自动安装 Docker，请按以下方式安装后重试：\n' >&2
  case "$_id" in
    ubuntu)
      printf '  sudo apt-get update && sudo apt-get install -y docker.io docker-compose-v2\n  sudo systemctl enable --now docker\n' >&2 ;;
    rhel|centos|rocky|almalinux)
      printf '  sudo dnf install -y dnf-plugins-core\n  sudo dnf config-manager --add-repo https://download.docker.com/linux/centos/docker-ce.repo\n  sudo dnf install -y docker-ce docker-ce-cli containerd.io docker-compose-plugin\n  sudo systemctl enable --now docker\n' >&2 ;;
    *)
      printf '  安装说明：https://docs.docker.com/engine/install/\n  也可安装发行版自带的 Docker 软件包（须附带 Compose 2.20.2 及以上版本）。\n' >&2 ;;
  esac
  emit_err_json "未检测到可用的 Docker 或 Docker Compose（须 2.20.2 及以上版本）"
  exit 3
}

check_env() {
  command -v docker >/dev/null 2>&1 || print_docker_install
  _ver=$(docker compose version --short 2>/dev/null || true)
  printf '%s\n' "${_ver#v}" | awk -F'[.+-]' '{ok=(NF>=2&&$1~/^[0-9]+$/&&$2~/^[0-9]+$/&&($1+0>2||($1+0==2&&($2+0>20||($2+0==20&&($3+0)>=2)))))} END{exit !ok}' || print_docker_install
  docker info >/dev/null 2>&1 || die "无法连接 Docker 守护进程，请确认 Docker 服务已启动且当前账户具备访问权限"
  case "$(uname -m)" in
    x86_64|amd64) ARCH="amd64" ;;
    aarch64|arm64) ARCH="arm64" ;;
    *) die "不支持的系统架构：$(uname -m)（仅支持 amd64 与 arm64）" ;;
  esac
}

check_port_free() {
  _spec=${LISTEN_ARG:-127.0.0.1:8080}
  case "$_spec" in
    \[*\]:*) _h=${_spec#\[}; _h=${_h%%\]:*}; _p=${_spec##*:} ;;
    \[*\]) _h=${_spec#\[}; _h=${_h%\]}; _p=8080 ;;
    *:*:*) _h=$_spec; _p=8080 ;;
    *:*) _h=${_spec%:*}; _p=${_spec##*:} ;;
    *) _h=$_spec; _p=8080 ;;
  esac
  [ "$_h" = "localhost" ] && _h="127.0.0.1"
  case "$_p" in ""|*[!0-9]*) return 0 ;; esac
  if command -v ss >/dev/null 2>&1; then _lines=$(ss -H -ltn "sport = :$_p" 2>/dev/null || true)
  elif command -v netstat >/dev/null 2>&1; then _lines=$(netstat -ltn 2>/dev/null | awk '$1=="tcp"||$1=="tcp6"' || true)
  else return 0; fi
  [ -n "$_lines" ] || return 0
  if printf '%s\n' "$_lines" | awk -v rh="$_h" -v rp="$_p" '{
      idx=match($4,/:[0-9]+$/); if(!idx||substr($4,idx+1)!=rp) next
      h=substr($4,1,idx-1); gsub(/^\[|\]$/,"",h); sub(/%.*$/,"",h); sub(/^::ffff:/,"",h)
      if(h==rh||h=="*"||h=="::"||rh=="::"||(h=="0.0.0.0"&&!index(rh,":"))||(rh=="0.0.0.0"&&!index(h,":"))){hit=1;exit 0}
    } END{exit(hit?0:1)}'; then
    die "监听地址 ${_h}:${_p} 已被占用，请释放该端口或通过 --listen 指定其他地址与端口"
  fi
}

prepare_dir() {
  [ -d "$DIR" ] || mkdir -p "$DIR" 2>/dev/null || die "无法创建部署目录 $DIR：请使用 sudo 运行，或通过 --dir 指定可写目录"
  DIR=$(cd "$DIR" && pwd -P) || die "无法访问部署目录：$DIR"
  [ -w "$DIR" ] || die "部署目录不可写：$DIR，请检查目录权限或使用 sudo 运行"
  if command -v getenforce >/dev/null 2>&1 && [ "$(getenforce 2>/dev/null || true)" = "Enforcing" ] && command -v chcon >/dev/null 2>&1; then
    chcon -Rt container_file_t "$DIR" || die "SELinux 标签设置失败：$DIR"
  fi
}

ensure_api_image() {
  [ -z "$IMAGES_FILE" ] && [ -f "./u8-erp-co-images-${VERSION}-linux-${ARCH}.tar.gz" ] && IMAGES_FILE="./u8-erp-co-images-${VERSION}-linux-${ARCH}.tar.gz"
  if [ -n "$IMAGES_FILE" ]; then
    [ -f "$IMAGES_FILE" ] || die "未找到离线镜像包：$IMAGES_FILE"
    info "正在导入离线镜像包：$IMAGES_FILE"
    docker load -i "$IMAGES_FILE" >&2 || die "离线镜像包导入失败：$IMAGES_FILE"
  fi
  if ! docker image inspect "$API_IMAGE" >/dev/null 2>&1; then
    info "正在拉取镜像：$API_IMAGE"
    docker pull "$API_IMAGE" >&2 || die "镜像拉取失败：$API_IMAGE"
  fi
  ensure_tmp
  docker run --rm "$API_IMAGE" cat /app/linux/u8co > "$TMP_DIR/new.u8co" || die "未能从镜像提取 u8co 命令：$API_IMAGE"
  [ -s "$TMP_DIR/new.u8co" ] || die "镜像中的 u8co 命令为空：$API_IMAGE"
  chmod 0755 "$TMP_DIR/new.u8co" || die "无法设置 u8co 权限"
}

ensure_compose_images() {
  for _im in $(cd "$DIR" && docker compose config --images 2>/dev/null || true); do
    docker image inspect "$_im" >/dev/null 2>&1 && continue
    info "正在拉取镜像：$_im"
    docker pull "$_im" >&2 || return 1
  done
}

place_u8co() {
  _tmp="$DIR/.u8co.tmp.$$"
  if ! cp "$TMP_DIR/new.u8co" "$_tmp" || ! chmod 0755 "$_tmp" || ! mv "$_tmp" "$DIR/u8co"; then rm -f "$_tmp"; return 1; fi
  if [ -d /usr/local/bin ] && [ -w /usr/local/bin ]; then ln -sf "$DIR/u8co" /usr/local/bin/u8co || true
  else info "未创建 /usr/local/bin/u8co 链接（无写权限）：可直接执行 $DIR/u8co，或执行 sudo ln -sf $DIR/u8co /usr/local/bin/u8co"
  fi
}

put_back() {
  _new="$DIR/.restore.$$"
  if ! cp -p "$1" "$_new" || ! mv "$_new" "$2"; then rm -f "$_new"; return 1; fi
}

# 启动后除健康检查外，还要求配置有效：配置无效时 /healthz 仍返回 200。
start_and_verify() {
  compose_up "$@" || return 1
  (cd "$DIR" && docker compose exec -T u8co-api u8co-api status >/dev/null)
}

compose_up() {
  _to="${U8CO_WAIT_TIMEOUT:-90}"
  if [ "$JSON_OUT" -eq 1 ]; then (cd "$DIR" && docker compose --progress quiet up -d --wait --wait-timeout "$_to" "$@" >&2)
  else (cd "$DIR" && docker compose --progress quiet up -d --wait --wait-timeout "$_to" "$@")
  fi
}

emit_setup_json() {
  [ "$JSON_OUT" -eq 1 ] && [ -f "$SETUP_JSON" ] || return 1
  _line=$(tail -n 1 "$SETUP_JSON")
  case "$_line" in \{*\}) printf '%s\n' "$_line"; return 0 ;; esac
  return 1
}

run_setup() {
  ensure_tmp; _mode=""
  [ "$JSON_OUT" -eq 0 ] && [ -t 0 ] && [ -t 1 ] && _mode="-it"
  _rc=0; set +e
  if [ "$JSON_OUT" -eq 1 ]; then
    SETUP_JSON="$TMP_DIR/setup.json"
    docker run --rm --user 0 -e "U8CO_SETUP_HOST_DIR=$DIR" -v "$DIR:/setup" "$API_IMAGE" setup --json "$@" > "$SETUP_JSON"
  else
    docker run --rm $_mode --user 0 -e "U8CO_SETUP_HOST_DIR=$DIR" -v "$DIR:/setup" "$API_IMAGE" setup "$@"
  fi
  _rc=$?; set -e; return "$_rc"
}

run_source_setup() {
  _cname=""
  set -- --image-prefix "$IMAGE_PREFIX" --image-version "$VERSION"
  if [ -n "$PAIR_ADDR" ]; then
    set -- "$@" --pair "$PAIR_ADDR" --pair-code "$PAIR_CODE"
  elif [ -n "$CONNECT_SRC" ]; then
    [ -f "$CONNECT_SRC" ] || die "未找到连接文件：$CONNECT_SRC"
    _cname=".u8co-connect-$$.tmp"
    (umask 077; cp "$CONNECT_SRC" "$DIR/$_cname") || die "无法复制连接文件至部署目录"
    chmod 0600 "$DIR/$_cname" || { rm -f "$DIR/$_cname"; die "无法设置连接文件权限"; }
    set -- "$@" --connect "$_cname" --delete-connect-file
  fi
  [ -n "$LISTEN_ARG" ] && set -- "$@" --listen "$LISTEN_ARG"
  if [ "$EXISTING" -eq 0 ] && { [ ! -t 1 ] || [ "$JSON_OUT" -eq 1 ]; }; then
    AUTO_KEY_FILE=1
    set -- "$@" --key-file /setup/app.key
  fi
  _rc=0; run_setup "$@" || _rc=$?
  [ -n "$_cname" ] && rm -f "$DIR/$_cname" 2>/dev/null || true
  return "$_rc"
}

prompt_missing_source() {
  _tty=0
  [ -t 1 ] && [ "$JSON_OUT" -eq 0 ] && ( : </dev/tty >/dev/null ) 2>/dev/null && _tty=1
  if [ -n "$PAIR_ADDR" ] && [ -z "$PAIR_CODE" ]; then
    [ "$_tty" -eq 1 ] || die_usage "缺少 --pair-code 参数"
    printf '配对码（XXXX-XXXX-XXXX-XXXX）：' >/dev/tty
    IFS= read -r PAIR_CODE </dev/tty || die_usage "输入已结束"
    [ -n "$PAIR_CODE" ] || die_usage "配对码不能为空"
    return 0
  fi
  [ "$EXISTING" -eq 0 ] && [ -z "$PAIR_ADDR" ] && [ -z "$CONNECT_SRC" ] || return 0
  for _cf in "$DIR"/*.u8co-connect; do [ -f "$_cf" ] && return 0; done
  [ "$_tty" -eq 1 ] || die_usage "缺少连接参数：请提供 --pair <地址> --pair-code <配对码> 或 --connect <连接文件>"
  printf 'U8 连接服务地址（如 192.0.2.10:18089）：' >/dev/tty
  IFS= read -r PAIR_ADDR </dev/tty || die_usage "输入已结束"
  printf '配对码（XXXX-XXXX-XXXX-XXXX）：' >/dev/tty
  IFS= read -r PAIR_CODE </dev/tty || die_usage "输入已结束"
  [ -n "$PAIR_ADDR" ] && [ -n "$PAIR_CODE" ] || die_usage "U8 连接服务地址与配对码均不能为空"
}

rollback_upgrade() {
  printf '错误：%s；正在回退原版本\n' "$1" >&2
  put_back "$DIR/.env.previous" "$DIR/.env" || die "无法还原 .env，原内容保存在 $DIR/.env.previous"
  if [ -f "$TMP_DIR/old.u8co" ]; then put_back "$TMP_DIR/old.u8co" "$DIR/u8co" || die "无法还原 u8co"; fi
  compose_up --force-recreate || die "回退启动失败，请检查 $DIR/.env 与服务日志"
  die "新版本未通过健康检查，已回退原版本"
}

# 升级或修复：只更新版本（和 --listen），失败时恢复原版本。
upgrade_existing() {
  cp -p "$DIR/.env" "$DIR/.env.previous" || die "无法备份现有 .env"
  if [ -f "$DIR/u8co" ]; then cp -p "$DIR/u8co" "$TMP_DIR/old.u8co" || die "无法备份现有 u8co"; fi
  set -- --non-interactive --image-prefix "$IMAGE_PREFIX" --image-version "$VERSION"
  [ -n "$LISTEN_ARG" ] && set -- "$@" --listen "$LISTEN_ARG"
  _rc=0; run_setup "$@" || _rc=$?
  if [ "$_rc" -ne 0 ]; then
    put_back "$DIR/.env.previous" "$DIR/.env" || die "无法还原 .env，原内容保存在 $DIR/.env.previous"
    setup_failed "$_rc"
  fi
  info "正在更新并启动服务"
  if ! place_u8co || ! ensure_compose_images || ! start_and_verify --force-recreate; then
    rollback_upgrade "新版本启动或健康检查未通过"
  fi
}

setup_failed() {
  if [ "$JSON_OUT" -eq 1 ]; then emit_setup_json || emit_err_json "设置未完成或检查未通过"; fi
  exit "$1"
}

# 新部署，或在已有部署上重新配对。连接设置已更换，失败时不恢复旧设置。
install_with_source() {
  _rc=0; run_source_setup || _rc=$?
  [ "$_rc" -eq 0 ] || setup_failed "$_rc"
  place_u8co || die "无法写入 $DIR/u8co"
  ensure_compose_images || die "拉取部署所需镜像失败"
  info "正在启动服务"
  start_and_verify --force-recreate || die "设置已保存，但服务未能正常启动，请执行 $DIR/u8co logs 查看日志"
}

parse_args() {
  while [ $# -gt 0 ]; do
    case "$1" in
      --dir|--image-prefix|--version|--images|--pair|--pair-code|--connect|--listen)
        [ $# -ge 2 ] || die_usage "缺少 $1 参数值"; _opt=$1; _val=$2; shift 2 ;;
      --dir=*|--image-prefix=*|--version=*|--images=*|--pair=*|--pair-code=*|--connect=*|--listen=*)
        _opt=${1%%=*}; _val=${1#*=}; shift ;;
      --json) JSON_OUT=1; shift; continue ;;
      -h|--help) usage; exit 0 ;;
      *) die_usage "不支持的选项：$1（其他设置请在安装后使用 u8co setup 调整）" ;;
    esac
    case "$_opt" in
      --dir) DIR=$_val ;; --image-prefix) IMAGE_PREFIX=$_val; PREFIX_GIVEN=1 ;;
      --version) VERSION=$_val ;; --images) IMAGES_FILE=$_val ;;
      --pair) PAIR_ADDR=$_val ;; --pair-code) PAIR_CODE=$_val ;;
      --connect) [ -z "$CONNECT_SRC" ] || die_usage "不能重复指定 --connect"; CONNECT_SRC=$_val ;;
      --listen) LISTEN_ARG=$_val ;;
    esac
  done
}

main() {
  trap cleanup EXIT; trap on_signal INT TERM
  for _x in "$@"; do if [ "$_x" = "--json" ]; then JSON_OUT=1; fi; done
  parse_args "$@"
  [ -n "$PAIR_ADDR" ] && [ -n "$CONNECT_SRC" ] && die_usage "--pair 与 --connect 不能同时使用"
  [ -n "$PAIR_CODE" ] && [ -z "$PAIR_ADDR" ] && die_usage "--pair-code 须与 --pair 配合使用"
  case "$VERSION" in ""|@*@) die_usage "未指定版本：请使用 --version 指定镜像版本" ;; esac
  [ -f "$DIR/.env" ] && EXISTING=1
  check_env
  if [ "$EXISTING" -eq 1 ] && [ "$PREFIX_GIVEN" -eq 0 ]; then
    _cur=$(cd "$DIR" && docker compose config --images 2>/dev/null | grep -E '(^|/)u8-erp-co-api:' | head -n 1 || true)
    case "$_cur" in
      */u8-erp-co-api:*) IMAGE_PREFIX=${_cur%/u8-erp-co-api:*} ;;
      *) die_usage "无法读取现有部署的镜像仓库前缀，请使用 --image-prefix 指定" ;;
    esac
  fi
  case "$IMAGE_PREFIX" in ""|@*@) die_usage "未指定镜像仓库前缀：请使用 --image-prefix 指定" ;; esac
  IMAGE_PREFIX=${IMAGE_PREFIX%/}; API_IMAGE="${IMAGE_PREFIX}/u8-erp-co-api:${VERSION}"
  prompt_missing_source
  [ "$EXISTING" -eq 0 ] && check_port_free
  prepare_dir; ensure_api_image
  if [ "$EXISTING" -eq 1 ] && [ -z "$PAIR_ADDR" ] && [ -z "$CONNECT_SRC" ]; then upgrade_existing; else install_with_source; fi
  rm -f "$DIR/.env.previous"
  if [ "$JSON_OUT" -eq 1 ]; then emit_setup_json || die "未能读取安装结果"; return 0; fi
  info "部署完成。"
  (cd "$DIR" && docker compose exec -T u8co-api u8co-api status) || true
  if [ -n "$CONNECT_SRC" ]; then info "连接文件含连接密钥，请手动删除：$CONNECT_SRC"; fi
  if [ "$AUTO_KEY_FILE" -eq 1 ] && [ -f "$DIR/app.key" ]; then info "调用方密钥已写入：$DIR/app.key（权限 0600）"; fi
  info "后续管理命令：$DIR/u8co status | check | open | upgrade | help"
}

main "$@"
