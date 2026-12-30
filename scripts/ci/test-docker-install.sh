#!/usr/bin/env bash
# Linux Docker 安装与 u8co 管理命令端到端测试（仅需本机 Docker，镜像构建后不访问外网）。
# 使用独立项目名、动态端口与临时目录，退出时仅清理本测试创建的容器、卷与本地镜像。
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
VER=$(tr -d '[:space:]' < "$ROOT/VERSION")
BAD_VER="${VER}-bad"
PREFIX="local/u8co-e2e-$$"
API_IMG="${PREFIX}/u8-erp-co-api:${VER}"
BAD_IMG="${PREFIX}/u8-erp-co-api:${BAD_VER}"
PAIR_PEER="${U8CO_PAIR_PEER:-$ROOT/api/tests/pair_peer.py}"
PAIR_CODE="7K3M-Q9TX-2B4F-VWHJ"
PAIR_CODE2="9P4W-M2RT-8C6N-KXYZ"
export COMPOSE_PROJECT_NAME="u8co-e2e-$$-$(date +%s)"

WORK=$(mktemp -d)
DIR="$WORK/deploy"
PIDS=()

fail() { printf '测试失败：%s\n' "$*" >&2; exit 1; }
step() { printf '==> %s\n' "$*"; }

cleanup() {
  set +e
  for pid in "${PIDS[@]:-}"; do [[ -n "$pid" ]] && kill "$pid" 2>/dev/null || true; done
  if [[ -f "$WORK/conn-dir/compose.yml" ]]; then
    (cd "$WORK/conn-dir" && COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME}-conn" docker compose down -v --remove-orphans >/dev/null 2>&1) || true
  fi
  if [[ -f "$DIR/compose.yml" ]]; then
    (cd "$DIR" && docker compose down -v --remove-orphans >/dev/null 2>&1) || true
  fi
  if [[ -d "$WORK" ]] && docker image inspect "$API_IMG" >/dev/null 2>&1; then
    docker run --rm --user 0 -v "$WORK:/work" "$API_IMG" sh -c 'rm -rf /work/deploy /work/conn-dir' >/dev/null 2>&1 || true
  fi
  docker image rm -f "$BAD_IMG" "$API_IMG" >/dev/null 2>&1 || true
  rm -rf "$WORK"
}
trap cleanup EXIT INT TERM

pick_py() {
  if command -v uv >/dev/null 2>&1; then PY_CMD=(uv run --frozen --project "$ROOT/api" python)
  else PY_CMD=(python3); fi
}

alloc_ports() {
  mapfile -t PORTS < <(python3 -c '
import socket
socks = [socket.socket() for _ in range(6)]
for s in socks: s.bind(("127.0.0.1", 0))
for s in socks: print(s.getsockname()[1]); s.close()
')
  PAIR_PORT=${PORTS[0]}
  FRONT_PORT=${PORTS[1]}
  API_PORT=${PORTS[2]}
  ALT_PORT=${PORTS[3]}
  BUSY_PORT=${PORTS[4]}
  API_PORT2=${PORTS[5]}
}

check_shell_syntax() {
  step "检查 POSIX sh 语法（sh / dash / busybox）"
  for s in "$ROOT/api/linux/install.sh" "$ROOT/api/linux/u8co"; do
    sh -n "$s"
    if command -v dash >/dev/null 2>&1; then dash -n "$s"; fi
    if command -v busybox >/dev/null 2>&1; then busybox sh -n "$s"; fi
  done
}

build_images() {
  step "构建本地 API 镜像与健康检查失败镜像"
  docker build --load -f "$ROOT/api/Dockerfile" \
    --build-arg "VERSION=$VER" --build-arg "IMAGE_PREFIX=$PREFIX" \
    -t "$API_IMG" "$ROOT/api" >/dev/null
  local cid
  cid=$(docker create "$API_IMG")
  docker commit --change 'HEALTHCHECK --interval=2s --timeout=2s --start-period=1s --retries=2 CMD ["false"]' \
    "$cid" "$BAD_IMG" >/dev/null
  docker rm -f "$cid" >/dev/null
}

start_pair_peer() {
  local code=$1
  PYTHONPATH="$ROOT/api" "${PY_CMD[@]}" "$PAIR_PEER" \
    --port "$PAIR_PORT" --code "$code" \
    --bridge-url "http://${HOST_GW}:${FRONT_PORT}/u8co" \
    --secret-file "$WORK/bridge.secret" --accounts 801,802 --once >"$WORK/pair.log" 2>&1 &
  PIDS+=($!)
  for _ in $(seq 1 20); do
    python3 -c "import socket; s=socket.create_connection(('127.0.0.1', $PAIR_PORT), 0.2); s.close()" 2>/dev/null && return 0
    sleep 0.2
  done
  cat "$WORK/pair.log" >&2 || true; fail "配对测试服务未就绪"
}

start_peers() {
  [[ -f "$PAIR_PEER" ]] || fail "未找到配对测试服务：$PAIR_PEER"
  HOST_GW=$(docker network inspect bridge --format '{{(index .IPAM.Config 0).Gateway}}')
  [[ -n "$HOST_GW" ]] || fail "未能获取 Docker 默认网桥网关地址"
  python3 -c 'import secrets; print(secrets.token_hex(32))' > "$WORK/bridge.secret"
  chmod 0600 "$WORK/bridge.secret"
  step "启动测试桥与配对服务（$HOST_GW:$FRONT_PORT）"
  start_pair_peer "$PAIR_CODE"
  PYTHONPATH="$ROOT/api" "${PY_CMD[@]}" - "$HOST_GW" "$FRONT_PORT" "$PAIR_PORT" "$WORK/bridge.secret" >"$WORK/mux.log" 2>&1 <<'PY' &
import email.utils, hmac, http.client, json, pathlib, sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from u8co_api.co_crypto import SignedRequest, derive_keys, sign

host, fport, pport, sec_path = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), pathlib.Path(sys.argv[4])
class Mux(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def _send(self, code, data, ctype="application/json; charset=utf-8"):
        self.send_response(code); self.send_header("Content-Type", ctype); self.send_header("Content-Length", str(len(data)))
        self.end_headers(); self.wfile.write(data)
    def _proxy_pair(self):
        body = self.rfile.read(int(self.headers.get("Content-Length") or "0"))
        hdrs = {k: v for k, v in self.headers.items() if k.lower() not in ("host", "connection")}
        conn = http.client.HTTPConnection("127.0.0.1", pport, timeout=30)
        try:
            conn.request(self.command, self.path, body=body, headers=hdrs)
            resp = conn.getresponse(); data = resp.read()
            self._send(resp.status, data, resp.getheader("Content-Type") or "application/json")
        finally: conn.close()
    def do_GET(self):
        if self.path == "/u8co/v1/health": self._send(200, b'{"ok":true,"version":"1"}')
        else: self._send(404, b'{"ok":false}')
    def do_POST(self):
        if self.path.startswith("/u8co-pair/"): return self._proxy_pair()
        raw = self.rfile.read(int(self.headers.get("Content-Length") or "0"))
        sec = sec_path.read_text(encoding="ascii").strip()
        req = SignedRequest("POST", self.path, raw, self.headers.get("X-U8co-Ts", ""), self.headers.get("X-U8co-Nonce", ""))
        if not hmac.compare_digest(sign(derive_keys(sec)[0], req), self.headers.get("X-U8co-Sig", "")):
            return self._send(401, b'{"ok":false,"code":"unauthorized","message":"bad sig"}')
        doc = json.loads(raw or b"{}")
        if self.path == "/u8co/v1/meta/accounts":
            rows = [{"acc": a, "name": f"A{a}", "read_only": False} for a in doc.get("accounts", []) if a in ("801", "802")]
            return self._send(200, json.dumps({"ok": True, "accounts": rows}).encode())
        if self.path == "/u8co/v1/login-check":
            ok = doc.get("acc") == "801" and doc.get("operator") == "op001" and bool(doc.get("password") or doc.get("password_enc"))
            return self._send(200 if ok else 422, json.dumps({"ok": ok, "message": "" if ok else "bad"}).encode())
        self._send(200, b'{"ok":true}')
ThreadingHTTPServer((host, fport), Mux).serve_forever()
PY
  PIDS+=($!)
  for _ in $(seq 1 30); do
    curl -fsS --noproxy '*' "http://${HOST_GW}:${FRONT_PORT}/u8co/v1/health" >/dev/null 2>&1 && return 0
    sleep 0.2
  done
  cat "$WORK/mux.log" >&2 || true; fail "测试桥未就绪"
}

assert_json_fail() {
  local rc=$1 exp=$2 file=$3
  [[ "$rc" -eq "$exp" ]] || fail "期望退出码 $exp，实际 $rc（$(cat "$file")）"
  python3 -c 'import json,sys; d=json.loads(sys.stdin.read().splitlines()[-1]); assert d["ok"] is False' < "$file" \
    || fail "失败时未输出有效 JSON：$(cat "$file")"
}

test_error_paths() {
  step "验证缺少 Docker、拒绝非法选项、端口占用与失败 JSON"
  mkdir -p "$WORK/nodocker-bin"
  for bin in sh dash awk sed grep tr cat uname id mkdir rm mktemp dirname basename chmod cp mv env; do
    p=$(command -v "$bin" 2>/dev/null || true); [[ -n "$p" ]] && ln -sf "$p" "$WORK/nodocker-bin/$bin"
  done
  local rc=0
  PATH="$WORK/nodocker-bin" sh "$ROOT/api/linux/install.sh" --json \
    --dir "$WORK/no-docker" --image-prefix "$PREFIX" --version "$VER" \
    --pair "192.0.2.10:18089" --pair-code "$PAIR_CODE" >"$WORK/e3.json" 2>/dev/null || rc=$?
  assert_json_fail "$rc" 3 "$WORK/e3.json"

  for bad_args in "--no-such-option" "--allow-simulated" "--connect a --connect b"; do
    rc=0
    sh "$ROOT/api/linux/install.sh" --json --dir "$WORK/bad" --image-prefix "$PREFIX" --version "$VER" $bad_args >"$WORK/e2.json" 2>/dev/null || rc=$?
    assert_json_fail "$rc" 2 "$WORK/e2.json"
  done

  # 错误配对码返回 1 且输出 JSON。
  rc=0
  sh "$ROOT/api/linux/install.sh" --json --dir "$WORK/bad-code" --image-prefix "$PREFIX" --version "$VER" \
    --pair "${HOST_GW}:${FRONT_PORT}" --pair-code "AAAA-BBBB-CCCC-DDDD" --listen "127.0.0.1:${ALT_PORT}" >"$WORK/e1.json" 2>/dev/null || rc=$?
  assert_json_fail "$rc" 1 "$WORK/e1.json"

  # 端口冲突：同地址拒绝，不同地址（127.0.0.2）不误报。
  python3 -c "import socket,time; s=socket.socket(); s.setsockopt(socket.SOL_SOCKET,socket.SO_REUSEADDR,1); s.bind(('127.0.0.1',$BUSY_PORT)); s.listen(1); time.sleep(60)" &
  local bpid=$!; PIDS+=($!); sleep 0.3
  rc=0
  sh "$ROOT/api/linux/install.sh" --json --dir "$WORK/busy" --image-prefix "$PREFIX" --version "$VER" \
    --pair "${HOST_GW}:${FRONT_PORT}" --pair-code "$PAIR_CODE" --listen "127.0.0.1:${BUSY_PORT}" >"$WORK/busy.json" 2>/dev/null || rc=$?
  assert_json_fail "$rc" 1 "$WORK/busy.json"
  kill "$bpid" 2>/dev/null || true
}

test_pair_and_connect_install() {
  step "验证配对安装、app.key 权限与 --connect 不删原文件"
  # 在 127.0.0.2:$API_PORT 启动占位监听，验证 127.0.0.1:$API_PORT 不被误报占用。
  python3 -c "import socket,time; s=socket.socket(); s.setsockopt(socket.SOL_SOCKET,socket.SO_REUSEADDR,1); s.bind(('127.0.0.2',$API_PORT)); s.listen(1); time.sleep(60)" &
  local opid=$!; PIDS+=($!); sleep 0.2
  sh "$ROOT/api/linux/install.sh" --dir "$DIR" --image-prefix "$PREFIX" --version "$VER" \
    --pair "${HOST_GW}:${FRONT_PORT}" --pair-code "$PAIR_CODE" --listen "127.0.0.1:${API_PORT}" >"$WORK/install.log" 2>&1
  kill "$opid" 2>/dev/null || true
  [[ -x "$DIR/u8co" && -f "$DIR/app.key" ]] || fail "未生成 u8co 或 app.key"
  [[ "$(stat -c '%a' "$DIR/app.key")" == "600" ]] || fail "app.key 权限非 600"
  local key; key=$(tr -d '[:space:]' < "$DIR/app.key")
  [[ -n "$key" ]] && ! grep -Fq "$key" "$WORK/install.log" || fail "密钥为空或泄露至输出"
  curl -fsS --noproxy '*' "http://127.0.0.1:${API_PORT}/healthz" \
    | python3 -c 'import json,sys; d=json.load(sys.stdin); assert d["ok"] and d["configured"]'

  # --connect 文件安装：原文件保留。
  PYTHONPATH="$ROOT/api" "${PY_CMD[@]}" - "$WORK/site.u8co-connect" "http://${HOST_GW}:${FRONT_PORT}/u8co" "$WORK/bridge.secret" <<'PY'
import pathlib, sys
from u8co_api import connect_file as cf
cf.write(sys.argv[1], cf.Connection(sys.argv[2], pathlib.Path(sys.argv[3]).read_text().strip(), ("801",), ()))
PY
  COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME}-conn" sh "$ROOT/api/linux/install.sh" --json \
    --dir "$WORK/conn-dir" --image-prefix "$PREFIX" --version "$VER" \
    --connect "$WORK/site.u8co-connect" --listen "127.0.0.1:${ALT_PORT}" >"$WORK/conn.json" 2>/dev/null
  [[ -f "$WORK/site.u8co-connect" ]] || fail "--connect 删除了调用方原文件"
  python3 -c 'import json,sys; d=json.loads(sys.stdin.read().splitlines()[-1]); assert d["ok"] is True' < "$WORK/conn.json"
  (cd "$WORK/conn-dir" && COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME}-conn" docker compose down -v --remove-orphans >/dev/null 2>&1) || true
}

test_u8co_commands() {
  step "验证 u8co 全量命令、参数暂存、--help 保护与选项拒绝"
  "$DIR/u8co" help >/dev/null
  "$DIR/u8co" status >/dev/null
  "$DIR/u8co" status --json | python3 -c 'import json,sys; d=json.load(sys.stdin); assert d["ok"] and d["configured"]'
  "$DIR/u8co" test >/dev/null
  "$DIR/u8co" check --json | python3 -c 'import json,sys; d=json.load(sys.stdin); assert d["ok"]'
  printf 'pass-ok\n' > "$WORK/op.pw"; chmod 0600 "$WORK/op.pw"
  "$DIR/u8co" check --login-test 801:op001 --password-file="$WORK/op.pw" >"$WORK/chk1.log" 2>&1 || { cat "$WORK/chk1.log" >&2; fail "check --password-file=FILE 失败"; }
  printf 'pass-ok\n' | "$DIR/u8co" check --login-test 801:op001 --password-file=- >"$WORK/chk2.log" 2>&1 || { cat "$WORK/chk2.log" >&2; fail "check --password-file=- 失败"; }
  "$DIR/u8co" keys list | grep -q 'app' || fail "keys list 缺少 app"
  "$DIR/u8co" logs --tail 5 >/dev/null

  # --help 不执行；无参数命令拒绝多余参数；open 冲突与非法 key-file 被拒绝。
  "$DIR/u8co" uninstall --help >/dev/null
  "$DIR/u8co" status --json | python3 -c 'import json,sys; assert json.load(sys.stdin)["ok"]'
  local rc
  for bad in "uninstall --x" "start --x" "stop --x" "restart --x" "open --cert a --key b --self-signed" "setup --key-file /tmp/x.key"; do
    rc=0; "$DIR/u8co" $bad >/dev/null 2>&1 || rc=$?
    [[ "$rc" -eq 2 ]] || fail "u8co $bad 期望退出码 2，实际 $rc"
  done
  "$DIR/u8co" setup --non-interactive --key-name second --key-file second.key >/dev/null
  "$DIR/u8co" setup --non-interactive --key-name third --key-file third.key --json \
    | python3 -c 'import json,sys; d=json.load(sys.stdin); assert d["ok"] and d["key_file"]==sys.argv[1], d' "$(realpath "$DIR/third.key")"
  rc=0; "$DIR/u8co" setup --dir /tmp/x --json >"$WORK/bad.json" 2>/dev/null || rc=$?
  [[ "$rc" -eq 2 ]] || fail "u8co setup --dir 期望退出码 2，实际 $rc"
  python3 -c 'import json,sys; assert json.load(sys.stdin)["ok"] is False' < "$WORK/bad.json"
  [[ -f "$DIR/second.key" && "$(stat -c '%a' "$DIR/second.key")" == "600" ]] || fail "setup --key-file 未写入部署目录"

  step "验证 open / close（保持端口）、backup / restore 与停机时占端口检测"
  "$DIR/u8co" open --self-signed >/dev/null
  grep -q "^U8CO_PUBLISH=0.0.0.0:${API_PORT}$" "$DIR/.env" || fail "open 未保持原端口"
  curl -kfsS --noproxy '*' "https://127.0.0.1:${API_PORT}/healthz" >/dev/null
  "$DIR/u8co" close >/dev/null
  grep -q "^U8CO_PUBLISH=127.0.0.1:${API_PORT}$" "$DIR/.env" || fail "close 未保持原端口"

  printf 'test-backup-password-001\n' > "$WORK/backup.pw"; chmod 0600 "$WORK/backup.pw"
  "$DIR/u8co" backup "$WORK/site.u8co-backup" --password-file "$WORK/backup.pw" >/dev/null
  "$DIR/u8co" setup --non-interactive --readonly-accounts 801 >/dev/null
  grep -q '^U8CO_READONLY_ACCOUNTS=801$' "$DIR/.env" || fail "setup 未修改只读账套"
  "$DIR/u8co" restore "$WORK/site.u8co-backup" --password-file "$WORK/backup.pw" --inspect >/dev/null
  "$DIR/u8co" restore "$WORK/site.u8co-backup" --password-file "$WORK/backup.pw" --confirm-widening >/dev/null
  ! grep -q '^U8CO_READONLY_ACCOUNTS=801$' "$DIR/.env" || fail "restore 未还原只读账套"
  [[ -z "$(cd "$DIR" && docker compose exec -T u8co-api printenv U8CO_READONLY_ACCOUNTS 2>/dev/null || true)" ]] || fail "restore 后运行容器未生效"

  "$DIR/u8co" restart >/dev/null
  "$DIR/u8co" stop >/dev/null
  # 停机后另一程序占用同一端口返回 200，status --json 仍须报 not_running。
  python3 -c "
from http.server import BaseHTTPRequestHandler, HTTPServer
class H(BaseHTTPRequestHandler):
    def log_message(self,*a): pass
    def do_GET(self): self.send_response(200); self.end_headers(); self.wfile.write(b'{\"ok\":true}')
HTTPServer(('127.0.0.1', $API_PORT), H).serve_forever()
" &
  local spid=$!; PIDS+=($!); sleep 0.3
  rc=0; "$DIR/u8co" status --json >"$WORK/stopped.json" || rc=$?
  kill "$spid" 2>/dev/null || true; wait "$spid" 2>/dev/null || true
  [[ "$rc" -eq 1 ]] || fail "停机时 status 期望退出码 1，实际 $rc"
  python3 -c 'import json,sys; d=json.load(sys.stdin); assert d["ok"] is False and d["error"]["code"]=="not_running"' < "$WORK/stopped.json"
  "$DIR/u8co" start >/dev/null
}

test_upgrade_repair_and_uninstall() {
  step "验证升级保持设置与前缀、失败回退、已有目录重新配对与 uninstall"
  printf 'U8CO_EXTRA_KEEP=ok-123\n' >> "$DIR/.env"
  printf 'services:\n  u8co-api:\n    mem_limit: 256m\n' > "$DIR/compose.override.yml"
  cp "$DIR/.env" "$WORK/env.before"
  # 升级时不传 --image-prefix，沿用已有前缀。
  sh "$ROOT/api/linux/install.sh" --dir "$DIR" --version "$VER" >/dev/null
  diff -u "$WORK/env.before" "$DIR/.env" || fail "重复升级改变了已有 .env"

  local urc=0
  sh "$ROOT/api/linux/install.sh" --dir "$DIR" --version "$BAD_VER" >"$WORK/up.log" 2>&1 || urc=$?
  [[ "$urc" -eq 1 ]] || fail "失败升级期望退出码 1，实际 $urc"
  grep -q "^U8CO_VERSION=${VER}$" "$DIR/.env" || fail "回退未恢复 U8CO_VERSION"
  "$DIR/u8co" status --json | python3 -c 'import json,sys; assert json.load(sys.stdin)["ok"]'

  # 配置无效（/healthz 仍返回 200）时按失败处理并恢复。
  cp "$DIR/.env" "$WORK/env.good"; printf 'U8CO_BRIDGE_TIMEOUT=60\n' >> "$DIR/.env"
  urc=0; sh "$ROOT/api/linux/install.sh" --dir "$DIR" --version "$VER" >"$WORK/cfg.log" 2>&1 || urc=$?
  [[ "$urc" -eq 1 ]] || { cat "$WORK/cfg.log" >&2; fail "配置无效时期望退出码 1，实际 $urc"; }
  cat "$WORK/env.good" > "$DIR/.env"
  # 只改监听端口。
  sh "$ROOT/api/linux/install.sh" --dir "$DIR" --version "$VER" --listen "127.0.0.1:${API_PORT2}" >/dev/null
  curl -fsS --noproxy '*' "http://127.0.0.1:${API_PORT2}/healthz" >/dev/null || fail "--listen 未生效"

  # 更换连接密钥并在已有目录上重新配对：其余设置不变，容器重建后检查通过。
  python3 -c 'import secrets; print(secrets.token_hex(32))' > "$WORK/bridge.secret"
  local new_sec; new_sec=$(tr -d '[:space:]' < "$WORK/bridge.secret")
  start_pair_peer "$PAIR_CODE2"
  sh "$ROOT/api/linux/install.sh" --dir "$DIR" --version "$VER" \
    --pair "${HOST_GW}:${FRONT_PORT}" --pair-code "$PAIR_CODE2" >/dev/null
  grep -q '^U8CO_EXTRA_KEEP=ok-123$' "$DIR/.env" || fail "重新配对丢失了自定义环境变量"
  grep -q 'mem_limit: 256m' "$DIR/compose.override.yml" || fail "重新配对修改了 compose.override.yml"
  [[ "$(cd "$DIR" && docker compose exec -T u8co-api cat /run/secrets/u8co_bridge_secret | tr -d '[:space:]')" == "$new_sec" ]] || fail "重新配对未更新连接密钥"
  "$DIR/u8co" check >/dev/null

  "$DIR/u8co" uninstall >/dev/null
  [[ -f "$DIR/.env" ]] || fail "uninstall 删除了部署目录文件"
}

main() {
  pick_py
  alloc_ports
  check_shell_syntax
  build_images
  start_peers
  test_error_paths
  test_pair_and_connect_install
  test_u8co_commands
  test_upgrade_repair_and_uninstall
  printf '端到端测试全部通过。\n'
}

main "$@"
