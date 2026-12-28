# 用脚本安装

用仓库或发布包里的脚本安装桥和 API 服务，适用于从源码部署、自动化部署和需要逐项控制的场合。一般部署用 [Windows 安装程序](windows.md) 或 [Docker](linux.md)，它们使用同一套脚本和设置。环境要求见 [部署](getting-started.md#requirements)。

## 安装桥 {#bridge}

下文 `<root>` 是桥的运行目录，缺省 `%ProgramData%\U8Co\u8co`。全部配置项见 [配置参考](configuration.md)「桥（Windows）」。

### 编译

将仓库根目录的 `VERSION` 和整个 `co/` 目录（至少 `co/*.ps1` 与 `co/bridge/`）按原目录结构复制到服务器，在 `co/bridge/` 目录中执行。脚本在 64 位 Windows PowerShell 5.1 和 PowerShell 7 上均可运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
.\out\u8co-bridge.exe --selftest
.\out\u8co-bridge.exe --probe-host
.\out\u8co-bridge.exe --check-signatures
```

- `build.ps1` 打印实际执行的 `csc.exe` 命令：平台 x86，源文件 UTF-8（`/codepage:65001`），存在编译错误即失败，警告不视为错误。成功后将同目录的 `u8co-bridge.exe.config` 复制至 `out\`。
  缺少这份配置的程序不要用于 U8 调用。
  产品版本号取自仓库根的 `VERSION`，写进程序的文件版本和健康检查的 `release`。
- `--selftest` 核对协议测试向量并运行桥内部各模块的自检，退出码 0 为通过、1 为失败；不连 U8，不读密钥（[测试](testing.md)「桥的自检」）。
  U8 不在 `C:\U8SOFT` 时加 `--u8-home <U8 安装目录>`，自检会顺带核对该目录下的 EAI 字段对照表；没有 U8 的机器上这几项跳过。
- `--probe-host` 检查本机操作系统、.NET Framework、PowerShell、U8 安装目录、本机 U8 应用服务（`U8FAGHttpPool`）、COM 签名与端口；`u8_app_service` 未运行或未安装时为 `warn`，影响总账、应收应付、存货核算凭证的保存与月末结账，不影响读取和其余业务单据。
- `--check-signatures` 核对本机 U8 组件的注册和方法签名（[签名自检](#签名自检)），无需配置文件。安装前先执行一次，确认 U8 组件已注册且与桥的调用方式一致。

### 安装

以管理员运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 `
  -U8Server 198.51.100.10 -AllowedClients 192.0.2.20 -AllowedAccounts 801
```

参数见 [配置参考](configuration.md)「安装脚本参数」。脚本可重复执行，依次完成：

1. 核对 `<root>` 的每一级上级目录（从盘符根到直接上级），不满足时脚本停止，服务启动和 `--check-config` 同样拒绝：
   - 不能是重解析点；所有者必须是 SYSTEM、Administrators 或 TrustedInstaller。
   - 除这三者和 CREATOR OWNER 外，任何账户都不能删除、改名（删除子项）、改权限或改所有者。
   - 允许其他账户在上级中新建（盘符根和 `%ProgramData%` 缺省即如此）。

   然后创建 `<root>` 并收紧 ACL：去掉继承，只给 SYSTEM 和 Administrators 完全控制，所有者设为 Administrators。
   - 本次新建的上级目录（如首次安装时的 `%ProgramData%\U8Co`）同样处理。
   - 新建上级目录的所有者只能是上述三者或当前管理员账号，否则视为被他人抢先创建，脚本停止。
   - 完成后再核对一遍上级目录和 `<root>` 中已有对象的所有者。
2. 同名服务已存在时，其可执行文件必须正是 `<root>\bin\u8co-bridge.exe`，否则脚本停止，不停、不改、不删其他服务。
   服务在运行时先停止，再将 `out\u8co-bridge.exe` 和 `out\u8co-bridge.exe.config` 复制至 `<root>\bin\`。
3. 没有 `config.json` 时按参数写入；已有文件不覆盖。
4. 没有 `secret.hex` 时生成 32 字节随机密钥；已有文件不改内容。
5. 执行 `u8co-bridge.exe --check-config`，失败则不启动服务。
6. `netsh http add urlacl`，SDDL `D:(A;;GX;;;SY)`，只允许 SYSTEM 监听该前缀。
7. 创建防火墙入站规则（规则名与服务名相同，分组 `U8Co`）：TCP，端口取自 `listenPrefix`，远程地址取自 `allowedClients`（回环地址不写进规则）。`allowedClients` 为空或只有回环地址时不开端口。有防火墙配置文件处于关闭状态时给出警告。
8. 登记服务（LocalSystem，自动启动），失败后 60 秒重启、一天重置计数；然后启动并做健康检查。
9. 执行 `u8co-bridge.exe --check-signatures`，打印摘要和不通过的功能。不通过不算安装失败。

使用自定义 `-Root`（例如 `D:\Apps\U8Co\u8co`）时，事先建好上级目录并收紧权限。
在系统盘以外新建的目录通常从盘符根继承了 Authenticated Users 的「修改」权限，会被第 1 步拒绝：去掉继承，只保留 SYSTEM、Administrators 完全控制和 Users 读取。

防火墙：同名规则的分组非 `U8Co` 时脚本中止且不修改；无分组的同名规则仅在同名服务确认为本桥时删除重建；同名服务不存在（例如已被手工删除）时脚本中止，此时文件和配置已写妥，确认该规则无用后执行 `Remove-NetFirewallRule -Name <服务名>` 再重新运行。

日志写在脚本目录的 `results\u8co-install-*.log`，屏幕上先打印回滚步骤。脚本不打印密钥。账套白名单为空时给出警告：服务能启动，但所有账套都被拒绝。

脚本拒绝写入 `u8Home` 之下的路径；U8 安装于非系统盘时，整块磁盘均拒绝写入。

已有 `config.json` 时先读取它（读取前同样核对上级目录和 `<root>` 中对象的所有者），按其中的 `u8Home` 保护，不必再给 `-U8Home`；给出的值与之不一致时脚本停止。

配置样例见 `co/bridge/config.example.json`。

### 分发密钥

将 `<root>\secret.hex` 中的内容提供给 API 服务（存为密钥文件，由 `U8CO_BRIDGE_SECRET_FILE` 指向）或运维主机上的客户端（[Python 客户端](client.md)）。切勿写入命令行、仓库、镜像或日志。

### 验证

在 API 服务主机上（其 IP 须在 `allowedClients` 中；需要本仓库的检出，在仓库根目录执行，见 [Python 客户端](client.md#安装与凭据)）：

```bash
CLI="uv run --no-project --python 3.12 --with cryptography python -m co.client.u8co_client"
export U8CO_SECRET_FILE=~/.config/u8co/bridge-secret.hex   # 0600 或 0400
$CLI health --base-url http://192.0.2.10:18089/u8co
$CLI login-check --base-url http://192.0.2.10:18089/u8co --acc 801 --year 2026 --operator op001 --date 2026-01-15
```

口令在终端提示时输入。`login-check` 会真正登录 U8，`UFSystem` 中会留下登录记录。

排障时可以不经服务，在服务器上前台运行：

```powershell
& "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe" --console
```

前台运行同样需要 urlacl、配置和密钥，并须先停止服务（同一端口只能有一个进程监听）。前台运行使用当前管理员身份，服务使用 LocalSystem。

首次安装后两种方式各做一次 `login-check`：只有服务方式失败时，多半是 LocalSystem 无法创建某个 U8 组件，503 `com_unavailable` 的 `message` 和 `<root>\unhandled.log` 会给出原因。

### 签名自检

桥以晚绑定调用 U8 的 COM 组件。更换 U8 版本或安装补丁后，方法可能改名，参数个数或按引用方式可能变化，此类问题通常在调用时才会报错。签名自检可提前发现这些问题：

```powershell
& "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe" --check-signatures
& "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe" --check-signatures --strict   # 有不通过时退出码 2
```

对桥用到的每个 ProgID，从注册表查 CLSID、`TypeLib` 和 `Version`，找到 `HKCR\TypeLib\{guid}\{ver}\0\win32` 登记的类型库（没有时用 `InprocServer32` 登记的组件文件本身），以 `LoadTypeLibEx(REGKIND_NONE)` 读出该类所有非事件接口的成员，与桥内置的期望表（`co/bridge/src/SigTable.cs`）比较实参个数、可选尾参数和按引用下标。

只读：不创建对象、不登录 U8、不写注册表；不需要 `config.json`，也不需要停止服务。

输出一行 JSON（非 ASCII 字符写成 `\uXXXX`）：

- `summary`：`ok` 或 `mismatch:<n>`（n 为不通过的功能个数）。
- `counts`：各状态的行数。
- `features`：按功能（`login`、`sa`、`pu`、`st`、`arap`、`arc-write`、`wf`、`mo` 等）给出名称 `title`、`status`、受影响的 `routes`，以及不通过或带提示的行（`progid`、`member`、`status`、`detail`、`note`）。

| 状态 | 含义 |
| --- | --- |
| `ok` | 成员存在，参数个数和按引用方式与桥的调用一致 |
| `mismatch` | 成员不存在、调用方式不符、实参个数不在类型库允许范围内，或桥按引用传递的槽位在类型库中为按值（桥无法读取写回值） |
| `missing` | ProgID 未注册、没有登记服务器，或组件文件不存在 |
| `unknown` | 读不到类型库（.NET 组件通常没有类型库，只确认注册），或读取过程中出错 |

类型库为按引用、桥按值传递的槽位不算问题（VB6 会自行转换，只是桥不读写回值）。

运行时行为与类型库声明不一致、以实际行为为准的几处（采购 `Delete`、采购 `GetDefaultVTID`、调拨 `Verify` 第 9 个参数、销售 `VerifyVouch`、销售 `BodyCheck`）只在 `note` 中提示。

服务启动后在后台线程执行一次自检，不阻塞启动：

- 审计日志写事件行 `"event":"signature_check"`，含摘要、计数和至多 30 条不通过的行。
- `GET health` 带 `"signatures"`（`pending`、`ok`、`mismatch:<n>`，自检本身失败时为 `unknown`，不含细节）。
- 完整报告在签名调用的 `meta` 的 `features.signatures` 中。

加载 U8 的 .NET 程序集时，桥按固定顺序查找 `u8Home` 下的 `U8M`、`Interop`、`EAI` 等子目录；

每个实际加载的程序集按完整路径在审计日志中记一次 `"event":"assembly_loaded"`（`name`、`path`、`version`、`file_version`）。打补丁后据此确认使用的是哪一份程序集。

### 幂等台账库

带幂等键的写请求会在台账库（缺省 `U8CoLedger`，与账套库同一个 SQL Server 实例）记一行。安装时三选一：

- 缺省：不用做任何事，桥第一次用到时建库建表。U8 登录给出的连接没有 `CREATE DATABASE` 权限时，由 DBA 先建库。
- 用了 `sql.json`：由 DBA 先执行 `u8co-bridge.exe --database script` 生成的脚本（见 [sql.json](configuration.md#sql-json)），其中包括建库和授权。
- 不用台账：在 `config.json` 写 `"idemLedger": ""` 后重启服务。

台账库不可用时，带幂等键的写请求返回 503 `ledger_unavailable`、不执行，其他请求不受影响。

## 安装 API 服务 {#api}

API 服务（`api/u8co_api/`）对外发布 `/v1/co/*` 和 OpenAPI，校验调用方密钥或 OIDC 令牌，再签名转发给桥。它不连 U8 数据库，只需访问桥的端口（使用 OIDC 时还有身份提供方的 JWKS）。全部环境变量见 [配置参考](configuration.md)「API 服务」。

### 部署位置

```
调用方 --HTTPS--> 反向代理（TLS） --HTTP--> u8co-api:8080 --HTTP，签名--> 桥 :18089
                                              |
                                              +--HTTPS--> 身份提供方（仅 OIDC：JWKS / discovery）
```

- API 服务缺省使用 HTTP。对外须设 `U8CO_TLS_CERT_FILE`、`U8CO_TLS_KEY_FILE` 直接用 HTTPS（[配置参考](configuration.md#https)），或放在做 TLS 的反向代理之后。
- API 服务主机的 IP 须写进桥的 `allowedClients`；经过 NAT 时写桥看到的源地址。
- 一个容器只运行一个 uvicorn worker：限流计数在进程内，多个 worker 会各自计数。

### 准备

1. 桥已安装并通过健康检查。
2. 桥的共享密钥已存成文件（[分发密钥](#分发密钥)）。
3. 已选定认证方式（[调用方认证](authentication.md)）。
4. 已确定开放的账套，先只放测试账套。

仓库中的样例：

| 文件 | 内容 |
| --- | --- |
| `api/.env.example` | 环境变量样例 |
| `api/trust.example.json` | OIDC 信任配置样例 |
| `api/compose.example.yml` | Docker Compose 样例 |
| `api/Dockerfile`、`api/.dockerignore` | 镜像，构建上下文为 `api/` |

### 运行

**直接运行：**

```bash
cd api
uv sync --frozen
export U8CO_BRIDGE_URL=http://192.0.2.10:18089/u8co
export U8CO_BRIDGE_SECRET_FILE=/etc/u8co/bridge.secret   # 0400 或 0600，仅运行用户可读
export U8CO_ACCOUNTS=801
export U8CO_KEYS_FILE=/etc/u8co/keys/u8co-keys.json      # 目录须已存在，运行用户可写
uv run u8co-api keys create --name key-a --accounts 801 --read   # 创建第一把密钥，只显示一次
uv run u8co-api
```

`u8co-api` 按 `U8CO_API_HOST`、`U8CO_API_PORT`（缺省 `0.0.0.0:8080`）启动 uvicorn。

只用 HTTP 时也可以直接执行 `uvicorn --factory u8co_api.main:create_app --host 0.0.0.0 --port 8080 --timeout-graceful-shutdown 100 --no-proxy-headers`。其中 `--no-proxy-headers` 是启用调用方密钥时必需的（[来源地址](authentication.md#caller-ip)）。这种启动方式不读 `U8CO_TLS_*`，要 [HTTPS](configuration.md#https) 时用 `u8co-api`。

**Docker Compose：** 使用 `u8co-api setup` 生成部署目录，见 [Linux 部署](linux.md)。自行维护 compose 文件时见 [用 compose 样例手工部署](linux.md#9-用-compose-样例手工部署)。

**按账套分流到多个桥（可选）：** 为个别账套另装一个桥实例时，用 `U8CO_BRIDGE_ROUTES_FILE` 让这些账套走该实例，其余账套仍走 `U8CO_BRIDGE_URL`。不设该变量时行为不变。

```bash
mkdir -p secrets config
printf '%s' '<分流桥的 64 位小写十六进制密钥>' > secrets/bridge-802.secret
sudo chown 10001 secrets/bridge-802.secret && sudo chmod 0400 secrets/bridge-802.secret
cat > config/u8co-bridge-routes.json <<'EOF'
{"routes": [{"accounts": ["802"], "url": "http://192.0.2.11:18100/u8co", "secret_file": "/run/secrets/u8co_bridge_secret_802"}]}
EOF
```

然后在 compose 中挂载分流文件和该密钥（`compose.example.yml` 中有注释掉的样例），`.env` 的 `U8CO_ACCOUNTS` 加上 `802`。

每个分流桥使用各自的连接密钥（与该桥实例的 `secret.hex` 一致）；路由中的账套还须在 `U8CO_ACCOUNTS`、令牌的账套声明（如有）和该桥的 `allowedAccounts` 中。文件格式和校验规则见 [配置参考](configuration.md)「按账套分流的桥」。

启动后用 `/v1/co/health` 查看 `routes` 中每个分流桥的 `ok`。

**停止：** 进程停止时会等待正在执行的请求：uvicorn 使用 `--timeout-graceful-shutdown 100`，compose 的 `stop_grace_period` 也是 100 秒；桥对普通请求最多等 75 秒，足够一次请求完成。

强行终止进程时，已送出的写请求结果未知，调用方看到连接断开。

长时操作例外（`ia/post`、`ia/period_end`、`module` 为 `ia` 的 `openings/post`，以及 `module` 为 `ia` 或 `through` 为 `true` 的 `periods/close`）：桥对它们等待 `iaCommandSeconds` + 60 秒（缺省 960 秒），API 读桥使用 `U8CO_BRIDGE_LONG_TIMEOUT`（缺省 1000 秒）。

如需停机等待此类请求完成，须将 `U8CO_SHUTDOWN_GRACE`（缺省 100 秒）和 compose 的 `stop_grace_period` 一并调至不小于 `U8CO_BRIDGE_LONG_TIMEOUT`；否则停服务前须确认无此类请求在执行。

API 前面有反向代理或负载均衡时，这几条路径的读超时也要大于 `U8CO_BRIDGE_LONG_TIMEOUT`。

**启动检查：**

- 进程启动失败：环境变量格式错误、密钥文件、信任文件或分流文件有问题、`U8CO_READONLY_ACCOUNTS` 不在 `U8CO_ACCOUNTS` 中。
- 进程照常启动，但 `/healthz` 返回 `"configured": false`、`/v1/co/*` 返回 503 `unavailable`：桥地址或密钥文件缺失、不合法、权限过宽，或超时、并发、限流变量不是整数。启动日志列出有问题的变量名。

规则见 [配置参考](configuration.md)「API 服务」。

#### Windows 服务方式 {#api-windows}

API 服务也可以作为 Windows 服务运行，不需要 Docker，也不需要另装 Python。需要 64 位 Windows Server 2012 R2 及以上（或 Windows 8.1 及以上）和 Windows PowerShell 5.1（2012 R2、8.1 须先装 WMF 5.1）。

1. 生成离线包（联网的 Windows 10 1803 / Server 2019 以上计算机，需要 `uv` 和 Windows SDK）。将 `co/` 和 `api/windows/`（含 `out\payload`）按原相对位置复制到目标计算机，安装时不联网。发布页的 `u8co-api-windows` 压缩包已按此布局打包，解压后直接执行下一步：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\api\windows\build-payload.ps1
   ```

2. 以管理员安装。桥在本机时，桥地址、共享密钥和账套名单取自桥的运行目录；桥的 `allowedClients` 要包含 `127.0.0.1`：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\api\windows\install-api.ps1 -KeyName app-a -KeyAccounts 801
   ```

   桥位于其他计算机时指定地址和密钥文件：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\api\windows\install-api.ps1 `
     -BridgeUrl http://192.0.2.10:18089/u8co -BridgeSecretFile D:\transfer\secret.hex -AllowedAccounts 801
   ```

缺省只监听 `127.0.0.1:18090`。供其他计算机调用时要给 HTTPS 证书、`-ListenAddress 0.0.0.0` 和 `-AllowedClients`。参数、目录和其他脚本见 [配置参考](configuration.md)「Windows 服务方式」。

## 升级与卸载 {#upgrade}

### 升级桥

1. 在服务器上取得新版本，执行 `build.ps1`、`--selftest`。U8 升级或打补丁后，先执行一次 `--check-signatures`。
2. 备份 `<root>\bin\u8co-bridge.exe` 和 `u8co-bridge.exe.config`（例如复制为同目录的 `.prev`）。
3. 重新执行 `install.ps1`（`-Root` 和 `-ServiceName` 与原安装相同）。它会停止服务、替换程序、检查配置、启动并做健康检查，同时改写服务的 binPath。`config.json`、`secret.hex`、`sql.json` 和日志保持不变。
4. 查看 [变更日志](../CHANGELOG.md) 中有无新的配置键或行为变化，并核对下表。

   | 配置键 | 已有的安装 | 新安装 | 启用步骤 |
   | --- | --- | --- | --- |
   | `writePermission` | 没有这个键，等于 `off`，不检查 | `enforce` | 先设 `log`，用[配置参考](configuration.md#write-permission)中的命令列出审计日志里的 `perm_missing`，补齐授权后改为 `enforce` |
5. 核对防火墙入站规则：脚本只管理规则名等于服务名、分组为 `U8Co` 的规则；名称不同的其他规则不会被接管或删除，仍按原端口和远程地址放行。

   用 `Get-NetFirewallRule -Direction Inbound | Where-Object { $_.Group -ne 'U8Co' }` 查找，确认后 `Remove-NetFirewallRule -Name '<规则名>'`。

健康检查失败时回滚：停止服务，将两份 `.prev` 复制回原位，启动服务。

停止服务最多约 90 秒：桥在 `OnStop` 中等待工作线程 65 秒，仍有 COM 调用未返回时在 `unhandled.log` 记一行并自行结束进程，90 秒兜底同样如此（[架构](architecture.md)「超时和看门狗」）。

服务已显示「已停止」而替换程序时仍提示文件被占用，说明旧进程尚未退出：用 `Get-CimInstance Win32_Process` 找到 `ExecutablePath` 正好是 `<root>\bin\u8co-bridge.exe` 的进程，按进程号结束，确认退出后再替换文件、启动服务。

不要按进程名结束（同一台机器上可能有其他运行目录的桥）。

### 升级 API 服务

Docker 将镜像标签更新为新版本；从源码部署时拉取新版本后重新构建镜像或执行 `uv sync --frozen`，再重启服务。Windows 服务方式：使用新离线包重新运行 `install-api.ps1`，健康检查未通过时自动恢复原程序和设置。启动后检查 `/healthz` 的 `configured` 为 `true`，`/v1/co/health` 中各桥为 `ok`。

### 卸载桥

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1
```

`-Root`、`-ServiceName` 须与安装时相同。脚本停止并删除服务、`bin\` 中的程序和配置、urlacl、防火墙规则（只删除分组为 `U8Co` 的同名规则），日志写在 `results\u8co-uninstall-*.log`。

`config.json`、`secret.hex`、`sql.json` 和审计日志保留，以免重新安装后调用方的密钥对不上。

安全检查与安装相同：

- 读取 `config.json` 前核对 `<root>` 的上级目录和其中对象的所有者，不满足时停止（按不可信的 `listenPrefix` 删除 urlacl 可能删掉其他程序的保留）；
- `<root>` 中存在所有者非 SYSTEM 或 Administrators 的对象时中止，错误信息提供核对后将所有者改回 Administrators 的 `icacls` 命令；
- 同名服务的可执行文件不是 `<root>\bin\u8co-bridge.exe` 时停止，不删除。

确认不再使用、审计日志已经转存之后，可以手工删除整个运行目录。只删除解析后仍是该目录的路径：

```powershell
$expected = Join-Path $env:ProgramData 'U8Co\u8co'
$root = [System.IO.Path]::GetFullPath($expected)
if ($root -ne $expected) { throw '拒绝删除' }
Remove-Item -LiteralPath $root -Recurse -Force
```

卸载不会冲销业务数据。已在 U8 中审核、新增或删除的单据，须在 U8 客户端中处理。
