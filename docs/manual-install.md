# 手动安装

本文说明不使用安装程序和 Linux 安装脚本时的部署方式，适用于源码部署或自行维护服务定义。常规部署使用 [Windows 安装程序](windows.md)或 [Linux 部署](linux.md)。环境要求见[部署](getting-started.md#requirements)。

## 安装桥 {#bridge}

下文 `<root>` 为 U8 连接服务（桥）的运行目录，缺省 `%ProgramData%\U8Co\u8co`。全部配置项见[配置参考](configuration.md)「桥（Windows）」。

### 编译

将仓库根目录的 `VERSION` 和 `co/` 目录按原结构复制到服务器，在 `co/bridge/` 中执行（支持 64 位 Windows PowerShell 5.1 与 PowerShell 7）：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
.\out\u8co-bridge.exe --selftest
.\out\u8co-bridge.exe --probe-host
.\out\u8co-bridge.exe --check-signatures
```

- `build.ps1` 使用 x86 目标与 UTF-8 编码编译，将 `VERSION` 写入文件版本，并复制 `u8co-bridge.exe.config` 至 `out\`；缺少该配置不可用于 U8 调用。
- `--selftest` 核对协议测试向量和内部模块自检，退出码 0 为通过、1 为失败，不连接 U8（[测试](testing.md)「桥的自检」）。U8 不在 `C:\U8SOFT` 时加 `--u8-home <目录>`。
- `--probe-host` 检查系统、.NET Framework、PowerShell、U8 目录、`U8FAGHttpPool` 服务、COM 签名与端口。`u8_app_service` 告警仅影响总账、应收应付、存货核算凭证保存与月末结账。
- `--check-signatures` 核对本机 U8 组件注册和方法签名（见[签名自检](#签名自检)），无需配置文件。

### 安装

以管理员身份运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 `
  -U8Server 198.51.100.10 -AllowedClients 192.0.2.20 -AllowedAccounts 801
```

参数见[配置参考](configuration.md)「安装脚本参数」，配置样例见 `co/bridge/config.example.json`。脚本可重复执行，自动完成：

1. 核对目录安全条件并创建 `<root>`（去掉继承，仅授予 SYSTEM 和 Administrators 完全控制，所有者设为 Administrators）。
2. 校验同名服务可执行路径，停止运行中的服务并复制 `u8co-bridge.exe` 与 `u8co-bridge.exe.config` 至 `<root>\bin\`。
3. 不存在时写入 `config.json` 与 32 字节随机 `secret.hex`；已有文件不覆盖。
4. 运行 `u8co-bridge.exe --check-config`，未通过时不启动服务。
5. 注册 `netsh http add urlacl`（SDDL `D:(A;;GX;;;SY)`，仅允许 SYSTEM 监听）。
6. 创建 TCP 防火墙入站规则（名称同服务名，分组 `U8Co`，远程地址取自 `allowedClients`，忽略回环地址；无非回环地址时不开端口）。
7. 登记服务（LocalSystem、自动启动、失败后 60 秒重启、每日重置计数），启动并执行健康检查。
8. 执行 `--check-signatures` 并打印摘要（不通过不视为安装失败）。

安装、卸载、服务启动与 `--check-config` 均执行以下安全检查，任一项不满足即中止：

| 检查项 | 要求与说明 |
| --- | --- |
| `<root>` 上级目录 | 从盘符根到直接上级均不得为重解析点；所有者须为 SYSTEM、Administrators 或 TrustedInstaller；除上述三者与 CREATOR OWNER 外，其他账户不得具备删除、删除子项、修改权限或更改所有者权限（允许在上级新建） |
| 新建上级目录 | 首次安装新建的上级目录（如 `%ProgramData%\U8Co`）同步收紧 ACL，所有者须为上述三者或当前管理员 |
| `<root>` 已有对象 | 所有者须为 SYSTEM 或 Administrators；卸载报错时按提示使用 `icacls` 修正 |
| 自定义 `-Root` | 非系统盘新建目录通常继承 Authenticated Users「修改」权限，须预先去掉继承，仅保留 SYSTEM、Administrators 完全控制与 Users 读取 |
| `u8Home` 保护 | 拒绝写入 `u8Home` 下任何路径；U8 位于非系统盘时整块磁盘拒绝写入。已有 `config.json` 时以其中的 `u8Home` 为准，命令行值不一致即中止 |
| 同名服务 | 已存在时可执行文件须为 `<root>\bin\u8co-bridge.exe`，否则不停止、不修改、不删除 |
| 同名防火墙规则 | 分组非 `U8Co` 时中止；无分组规则仅在同名服务确认为本桥时重建，否则须手动 `Remove-NetFirewallRule -Name <服务名>` 后重新运行 |

日志写入脚本目录的 `results\u8co-install-*.log`，屏幕先打印回滚步骤，不输出密钥。`allowedAccounts` 为空时仅告警，服务启动但拒绝所有账套。

### 分发密钥

将 `<root>\secret.hex` 提供给 API 服务（存为 `U8CO_BRIDGE_SECRET_FILE` 指向的文件）或运维客户端（[Python 客户端](client.md)）。切勿写入命令行、仓库、镜像或日志。

### 验证

在 API 服务主机（IP 须在 `allowedClients` 中）的仓库根目录执行（见[Python 客户端](client.md#安装与凭据)）：

```bash
CLI="uv run --no-project --python 3.12 --with cryptography python -m co.client.u8co_client"
export U8CO_SECRET_FILE=~/.config/u8co/bridge-secret.hex   # 0600 或 0400
$CLI health --base-url http://192.0.2.10:18089/u8co
$CLI login-check --base-url http://192.0.2.10:18089/u8co --acc 801 --year 2026 --operator op001 --date 2026-01-15
```

口令按终端提示输入。`login-check` 会实际登录 U8 并在 `UFSystem` 留下记录。

排障时可先停止服务，再于服务器前台运行（使用当前管理员身份，仍需 urlacl、配置与密钥）：

```powershell
& "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe" --console
```

首次安装建议服务与前台各做一次 `login-check`：仅服务方式失败通常说明 LocalSystem 无法创建某 U8 组件，详见 503 `com_unavailable` 的 `message` 与 `<root>\unhandled.log`。

### 签名自检

U8 升级或打补丁后，COM 方法名、参数个数或按引用方式可能变化。签名自检为只读检查（不创建对象、不登录 U8、不需 `config.json` 或停服务），可提前发现不匹配：

```powershell
& "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe" --check-signatures
& "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe" --check-signatures --strict   # 存在不通过时退出码 2
```

程序从注册表读取各 ProgID 的类型库并与内置期望表（`co/bridge/src/SigTable.cs`）比对，输出单行 ASCII JSON，包含 `summary`（`ok` 或 `mismatch:<n>`）、`counts` 与按功能分组的 `features`（含 `title`、`status`、`routes` 及不通过项详情）。

| 状态 | 含义 |
| --- | --- |
| `ok` | 成员存在，参数个数与按引用方式一致 |
| `mismatch` | 成员缺失、调用方式不符、参数个数越界，或桥按引用传递而类型库为按值 |
| `missing` | ProgID 未注册、无登记服务器或组件文件不存在 |
| `unknown` | 无类型库（如 .NET 组件，仅确认注册）或读取失败 |

类型库按引用而桥按值传递不视为问题。已知运行时行为与类型库声明存在差异的接口（采购 `Delete`、`GetDefaultVTID`，调拨 `Verify` 第 9 参数，销售 `VerifyVouch`、`BodyCheck`）仅在 `note` 中提示。

服务启动后在后台执行一次自检，结果写入审计日志 `"event":"signature_check"`（至多 30 条不通过项）、`GET health` 的 `signatures` 字段及签名 `meta` 的 `features.signatures`。加载 U8 .NET 程序集时按固定顺序搜索 `u8Home` 下的 `U8M`、`Interop`、`EAI` 等目录，并在审计日志记录 `"event":"assembly_loaded"`（`name`、`path`、`version`、`file_version`）。

### 幂等台账库

带幂等键的写请求在台账库（缺省 `U8CoLedger`，与账套库同实例）记录状态，三选一：

- 缺省：首次使用时自动建库建表；U8 登录连接无 `CREATE DATABASE` 权限时由 DBA 预先建库。
- 使用 `sql.json`：由 DBA 执行 `u8co-bridge.exe --database script` 生成的脚本（见 [sql.json](configuration.md#sql-json)）。
- 停用台账：在 `config.json` 中设 `"idemLedger": ""` 并重启服务。

台账库不可用时，带幂等键的写请求返回 503 `ledger_unavailable` 且不执行，其他请求不受影响。

## 安装 API 服务 {#api}

API 服务（`api/u8co_api/`）发布 `/v1/co/*` 与 OpenAPI，校验调用方密钥或 OIDC 令牌并签名转发至桥。它不连接 U8 数据库，仅需访问桥端口（使用 OIDC 时另需访问身份提供方 JWKS）。全部环境变量见[配置参考](configuration.md)「API 服务」。

### 部署位置

```
调用方 --HTTPS--> 反向代理（TLS） --HTTP--> u8co-api:8080 --HTTP，签名--> 桥 :18089
                                              |
                                              +--HTTPS--> 身份提供方（仅 OIDC：JWKS / discovery）
```

- 缺省使用 HTTP。对外提供服务须设置 `U8CO_TLS_CERT_FILE`、`U8CO_TLS_KEY_FILE` 启用 HTTPS（[配置参考](configuration.md#https)），或置于终止 TLS 的反向代理之后。
- API 服务主机的 IP（经过 NAT 时为桥看到的源地址）须列入桥的 `allowedClients`。
- 单个容器仅运行一个 uvicorn worker，避免进程内限流各自计数。

### 准备

1. U8 连接服务已安装并通过健康检查，连接密钥已保存为文件（[分发密钥](#分发密钥)）。
2. 已选定认证方式（[调用方认证](authentication.md)）与开放账套（先仅开放测试账套）。

仓库样例：`api/.env.example`（环境变量）、`api/trust.example.json`（OIDC 信任）、`api/compose.example.yml`（Compose）、`api/Dockerfile` 与 `api/.dockerignore`（构建上下文为 `api/`）。

### 运行

**直接运行：**

```bash
cd api
uv sync --frozen
export U8CO_BRIDGE_URL=http://192.0.2.10:18089/u8co
export U8CO_BRIDGE_SECRET_FILE=/etc/u8co/bridge.secret   # 0400 或 0600，仅运行用户可读
export U8CO_ACCOUNTS=801
export U8CO_KEYS_FILE=/etc/u8co/keys/u8co-keys.json      # 目录须存在且运行用户可写
uv run u8co-api keys create --name key-a --accounts 801 --read
uv run u8co-api
```

`u8co-api` 按 `U8CO_API_HOST`、`U8CO_API_PORT`（缺省 `0.0.0.0:8080`）启动 uvicorn。仅使用 HTTP 时也可执行 `uvicorn --factory u8co_api.main:create_app --host 0.0.0.0 --port 8080 --timeout-graceful-shutdown 100 --no-proxy-headers`（启用调用方密钥时须加 `--no-proxy-headers`，见[来源地址](authentication.md#caller-ip)；该方式不读取 `U8CO_TLS_*`）。

**Docker Compose：** 常规部署见 [Linux 部署](linux.md)，自行维护 Compose 文件见[使用 Compose 样例](#compose)。

**按账套分流到多个桥（可选）：** 使用 `U8CO_BRIDGE_ROUTES_FILE` 将指定账套路由至其他桥实例，其余账套仍走 `U8CO_BRIDGE_URL`：

```bash
mkdir -p secrets config
printf '%s' '<分流桥的 64 位小写十六进制密钥>' > secrets/bridge-802.secret
sudo chown 10001 secrets/bridge-802.secret && sudo chmod 0400 secrets/bridge-802.secret
cat > config/u8co-bridge-routes.json <<'EOF'
{"routes": [{"accounts": ["802"], "url": "http://192.0.2.11:18100/u8co", "secret_file": "/run/secrets/u8co_bridge_secret_802"}]}
EOF
```

在 Compose 中挂载分流文件与密钥（见 `compose.example.yml` 注释），并在 `.env` 的 `U8CO_ACCOUNTS` 加入 `802`。路由账套须同时在 `U8CO_ACCOUNTS`、令牌账套声明（如有）与对应桥的 `allowedAccounts` 中；格式与校验见[配置参考](configuration.md)「按账套分流的桥」。启动后通过 `/v1/co/health` 检查 `routes` 各桥状态。

**停机与超时：** 停机时等待在途请求完成（uvicorn `--timeout-graceful-shutdown 100`、Compose `stop_grace_period: 100s`），足以覆盖普通请求（桥等待 75 秒）。强行终止可能导致在途写请求结果未知。长时操作（`ia/post`、`ia/period_end`、`module=ia` 的 `openings/post`，以及 `module=ia` 或 `through=true` 的 `periods/close`）桥端等待 `iaCommandSeconds + 60` 秒（缺省 960 秒），API 端等待 `U8CO_BRIDGE_LONG_TIMEOUT`（缺省 1000 秒）；如需停机等待此类请求，须将 `U8CO_SHUTDOWN_GRACE`（缺省 100 秒）与 `stop_grace_period` 均调至不小于 `U8CO_BRIDGE_LONG_TIMEOUT`，反向代理读超时亦须大于该值。

**启动检查：** 环境变量格式错误、密钥/信任/分流文件无效或 `U8CO_READONLY_ACCOUNTS` 不在 `U8CO_ACCOUNTS` 中时进程启动失败。桥地址或密钥文件缺失、无效、权限过宽，或超时/并发/限流非整数时进程照常启动，但 `/healthz` 返回 `"configured": false`、`/v1/co/*` 返回 503 `unavailable`，日志列出异常变量名。

### 使用连接文件 {#connect-file}

两台计算机安装时无法直接通信，或需预先准备安装资料时，使用连接文件（`*.u8co-connect`，含桥地址、连接密钥与账套名单）代替授权码：

1. 在 U8 应用服务器上通过管理工具「账套与访问」单击「导出连接文件」，或以管理员身份运行：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass `
     -File "$env:ProgramFiles\U8-ERP-CO-API\api\windows\export-connection.ps1" `
     -ClientAddress 192.0.2.20 -AskPassword -OutFile site.u8co-connect
   ```

   `-ClientAddress` 为目标计算机 IP，同时加入允许访问名单；`-AskPassword` 设置文件口令。
2. 经安全渠道将文件和 `install.sh`（[Linux 部署](linux.md#install)第 1 步）复制到目标计算机，口令另行传递。
3. 在 Linux 主机上安装，按提示输入口令：

   ```bash
   sudo sh install.sh --connect site.u8co-connect
   ```

4. 删除双方的连接文件。

### 使用 systemd {#systemd}

需要 [uv](https://docs.astral.sh/uv/) 和本仓库的 `api/` 目录（下例位于 `/opt/u8co/api`）：

```bash
sudo useradd --system --no-create-home --shell /usr/sbin/nologin u8co
cd /opt/u8co/api
sudo UV_PYTHON_INSTALL_DIR=/opt/u8co/python uv sync --frozen --no-dev --no-editable
sudo .venv/bin/u8co-api setup --dir /etc/u8co --owner u8co --connect ~/site.u8co-connect
```

`/etc/systemd/system/u8co-api.service`：

```ini
[Unit]
Description=U8 CO API
Wants=network-online.target
After=network-online.target

[Service]
User=u8co
EnvironmentFile=/etc/u8co/.env
ExecStart=/opt/u8co/api/.venv/bin/u8co-api
Restart=on-failure
RestartSec=5
TimeoutStopSec=110
NoNewPrivileges=true
ProtectSystem=strict
ProtectHome=true
PrivateTmp=true
ReadWritePaths=/etc/u8co/keys /etc/u8co/data

[Install]
WantedBy=multi-user.target
```

```bash
sudo systemctl daemon-reload && sudo systemctl enable --now u8co-api
sudo -u u8co /opt/u8co/api/.venv/bin/u8co-api keys list --file /etc/u8co/keys/u8co-keys.json
sudo -u u8co /opt/u8co/api/.venv/bin/u8co-api setup --dir /etc/u8co --check
```

服务进程不可写 `config/`。修改写入策略须以服务账户在服务外执行，放宽项须附 `--confirm`：

```bash
sudo -u u8co /opt/u8co/api/.venv/bin/u8co-api policy set --file /etc/u8co/config/write-policy.json < new.json
```

### 使用 Compose 样例 {#compose}

不使用 `setup`、自行维护 Compose 文件时，从 `api/compose.example.yml` 和 `api/.env.example` 开始：

```bash
cd api
cp compose.example.yml compose.yml
cp .env.example .env                       # 按实际环境修改
mkdir -p secrets keys
printf '%s' '<64 位小写十六进制>' > secrets/bridge.secret
sudo chown 10001 secrets/bridge.secret && sudo chmod 0400 secrets/bridge.secret
sudo chown 10001 keys && sudo chmod 0700 keys
docker compose run --rm u8co-api u8co-api keys create --name key-a --accounts 801 --read
docker compose up -d
```

- 样例缺省拉取已发布镜像（`.env` 中以 `U8CO_IMAGE_OWNER` 指定所有者）；源码构建改为 `build: .` 并执行 `docker compose up -d --build`。
- 容器以 uid 10001 运行，普通密钥文件权限须不宽于 `0600`（否则按未配置处理，`/v1/co/*` 返回 503）；挂载于 `/run/secrets/` 的 Docker/Kubernetes Secret 不检查权限。
- 样例缺省仅绑定本机、根文件系统只读、移除全部 capability，并内置健康检查（`python -m u8co_api.healthcheck`）。
- 构建需代理时使用 Docker 代理设置或临时 `--build-arg HTTP_PROXY=…`，切勿写入 Dockerfile、镜像、Compose 文件、`.env` 或仓库。

### Windows 服务方式 {#api-windows}

API 服务可作为 Windows 服务运行，无需 Docker 或另装 Python。需要 64 位 Windows Server 2012 R2 / Windows 8.1 及以上、Windows PowerShell 5.1（2012 R2 与 8.1 须先装 WMF 5.1）。

1. 在联网的 Windows 10 1803 / Server 2019 及以上计算机（需 `uv` 和 Windows SDK）生成离线包，将 `co/` 和 `api/windows/`（含 `out\payload`）按原结构复制到目标计算机；使用发布页 `u8co-api-windows` 压缩包时解压后直接进入第 2 步：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\api\windows\build-payload.ps1
   ```

2. 以管理员身份安装。桥位于本机时自动读取桥地址、连接密钥与账套名单（桥的 `allowedClients` 须含 `127.0.0.1`）：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\api\windows\install-api.ps1 -KeyName app-a -KeyAccounts 801
   ```

   桥位于其他计算机时指定地址与密钥文件：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\api\windows\install-api.ps1 `
     -BridgeUrl http://192.0.2.10:18089/u8co -BridgeSecretFile D:\transfer\secret.hex -AllowedAccounts 801
   ```

缺省仅监听 `127.0.0.1:18090`。对外服务须指定 HTTPS 证书、`-ListenAddress 0.0.0.0` 和 `-AllowedClients`。参数、目录与其他脚本见[配置参考](configuration.md)「Windows 服务方式」。

### 事件推送服务（Windows） {#events-windows}

使用程序目录 `api\windows` 中的脚本在 Windows 上安装和维护事件推送服务（与 API 服务共用离线包），须以管理员身份在 64 位 PowerShell 中运行；附加 `-Json` 时最后一行输出 JSON。服务布局与状态地址见 [Windows 安装与运维](windows.md#layout)，事件格式与配置见[单据事件](events.md)。

安装前准备 UTF-8 编码的 JSON 设置文件，安装后删除：

```json
{
  "push_url": "https://receiver.example.com/u8co-events",
  "accounts": [
    {"acc": "801", "operator": "op001", "password": "<口令>"}
  ]
}
```

操作员使用仅具查询权限的 U8 账号；每个账套还可指定 `year`、`sources`、`types`、`archives`（见[单据事件的配置](events.md#5-配置)）。已有签名密钥时填写 `push_secret`，留空则自动生成并保存至 `config\push.secret`（完成时仅显示一次，不写入日志）。

```powershell
.\install-events.ps1 -SettingsFile C:\Temp\events.json                          # U8 连接服务在本机
.\install-events.ps1 -SettingsFile C:\Temp\events.json -BridgeUrl http://192.0.2.10:18089/u8co -BridgeSecretFile C:\Temp\secret.hex
```

| 脚本 | 作用 |
| --- | --- |
| `install-events.ps1` | 安装或更新。已有 `config.json` 时沿用全部设置，忽略 `-HealthPort` 等设置参数（`-HealthPort` 仅首次安装生效）；`-ValidateOnly` 仅核对 |
| `set-events.ps1` | 修改设置并重启服务：`-PushUrl`、`-SettingsFile`（已有账套更新，新增账套追加）、`-NewPushSecret`（更换签名密钥）、`-RemoveAccounts 802`（停止推送该账套，未送达事件保留于状态库）、`-HealthPort`（修改状态端口） |
| `uninstall-events.ps1` | 删除服务与程序，保留设置、状态库（`data\state.sqlite3`）和日志 |

- U8 连接服务位于本机且未允许 `127.0.0.1` 时安装中止；附加 `-AllowLocalClient` 确认后自动加入允许名单并重启 U8 连接服务。位于其他计算机时，须先将本机 IP 加入其允许名单。
- 推送地址含令牌时须写入文件的 `push_url`，切勿通过 `-PushUrl` 命令行参数传递。从标准输入读取设置文件时写作 `-SettingsFile:-`（无空格）。
- 账套订阅了会计科目或汇率档案时，`set-events.ps1` 不接受新的 `year`，须先执行[换年度重置](events.md#6-运维)。
- 更新或修改设置失败时自动恢复原程序与设置。安装、更新、还原和卸载均不改动状态库；删除状态库后未送达事件及停机期间变更不再补发（[状态库丢失](events.md#状态库丢失)）。
- 改用 Redis 等其他配置时直接编辑 `config\config.json` 并重启服务；脚本仅维护其负责的配置项。

## 升级与卸载 {#upgrade}

### 升级桥

1. 取得新版本并执行 `build.ps1` 与 `--selftest`；U8 升级或打补丁后先执行 `--check-signatures`。
2. 备份 `<root>\bin\u8co-bridge.exe` 与 `u8co-bridge.exe.config`（如复制为 `.prev`）。
3. 以相同的 `-Root` 和 `-ServiceName` 重新运行 `install.ps1`。脚本停止服务、替换程序、核对配置、启动并执行健康检查，`config.json`、`secret.hex`、`sql.json` 与日志保持不变。
4. 查看[变更日志](../CHANGELOG.md)核对新增配置键。已有安装中缺失 `writePermission` 等效于 `off`，新安装缺省为 `enforce`；建议先设为 `log`，按[配置参考](configuration.md#write-permission)补齐权限后再改为 `enforce`。
5. 核对非 `U8Co` 分组的旧防火墙入站规则（`Get-NetFirewallRule -Direction Inbound | Where-Object { $_.Group -ne 'U8Co' }`），确认无用后使用 `Remove-NetFirewallRule -Name '<规则名>'` 清理。

健康检查失败时停止服务并还原两份 `.prev` 文件后重启。停机最多等待约 90 秒（`OnStop` 等待工作线程 65 秒，超时记入 `unhandled.log` 后自终止，见[架构](architecture.md)「超时和看门狗」）。若服务已停止而文件仍被占用，用 `Get-CimInstance Win32_Process` 按精确 `ExecutablePath`（`<root>\bin\u8co-bridge.exe`）定位进程号终止，切勿按进程名结束。

### 升级 API 服务

Docker 方式更新镜像标签；源码部署拉取新版本后重建镜像或执行 `uv sync --frozen` 并重启。Windows 服务方式使用新离线包重新运行 `install-api.ps1`，健康检查失败时自动恢复原程序与设置。启动后确认 `/healthz` 的 `configured` 为 `true` 且 `/v1/co/health` 各桥均为 `ok`。

### 卸载桥

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1
```

`-Root` 与 `-ServiceName` 须与安装时一致。脚本执行与安装相同的目录与服务安全检查，停止并删除服务、`bin\` 下程序与配置、urlacl 及 `U8Co` 分组的同名防火墙规则，日志写入 `results\u8co-uninstall-*.log`。`config.json`、`secret.hex`、`sql.json` 与审计日志保留。

确认不再使用且日志已转存后，可手工删除运行目录（仅删除解析后仍指向原目录的路径）：

```powershell
$expected = Join-Path $env:ProgramData 'U8Co\u8co'
$root = [System.IO.Path]::GetFullPath($expected)
if ($root -ne $expected) { throw '拒绝删除' }
Remove-Item -LiteralPath $root -Recurse -Force
```

卸载不冲销 U8 业务数据，已审核、新增或删除的单据须在 U8 客户端中处理。
