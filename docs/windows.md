# Windows 安装与运维

安装程序 `U8-ERP-CO-API-setup-<版本>.exe` 用于在 Windows 上安装以下组件，安装过程不联网：

| 组件 | 作用 | 安装位置 |
| --- | --- | --- |
| U8 连接服务（桥） | 登录 U8 并执行读写的 Windows 服务 | U8 应用服务器 |
| API 服务 | 接收业务系统调用 | 同一台计算机，或其他 Windows 计算机 |
| 事件推送服务（缺省不选） | U8 单据变更时向业务系统发送 HTTP 通知，见[单据事件](events.md) | 可访问 U8 连接服务的 Windows 计算机 |
| 管理工具 | 管理上述服务的图形界面（U8 接口管理工具） | 安装了上述任一服务的计算机 |

API 服务也可安装于 Linux，见 [Linux 部署](linux.md)。

## 准备 {#prepare}

- 64 位 Windows Server 2012 R2、Windows 8.1 或更高版本，须具备管理员权限。
- U8 连接服务需要 .NET Framework 4.8，由管理员自行安装。
- 安装脚本需要 Windows PowerShell 5.1；Windows Server 2012 R2、Windows 8.1 须先安装 WMF 5.1。
- 安装 .NET Framework 4.8 或 WMF 5.1 可能需要重新启动计算机；本安装程序本身无需重启。
- 允许其他计算机访问 API 服务时，须准备含私钥的 HTTPS 证书（PFX 文件）。
- 本项目在 U8+ V18.0 上开发与测试，其他版本未经验证。识别为其他版本或无法识别版本时仅提示，不阻止安装、启动和写入。
- 准备一个专用测试账套。其他要求见[环境要求](getting-started.md#requirements)。

### 核对文件 {#checksum}

发布页的 `SHA256SUMS` 列出各附件的 SHA-256 校验值。下载后核对，结果须与该文件一致：

```powershell
Get-FileHash .\U8-ERP-CO-API-setup-<版本>.exe -Algorithm SHA256
```

安装程序无代码签名，Windows 会提示发布者未知。仅运行从发布页下载且校验值一致的文件。

## 安装 {#install}

1. 以管理员身份运行安装程序，选择需要安装的组件。
2. API 服务与 U8 位于同一台计算机时，勾选「U8 连接服务」「API 服务」「管理工具」。
3. 业务系统需要接收单据变更通知时，另勾选「事件推送服务」。
4. 未自动找到 U8 时「U8 连接服务」不可选；在「U8 安装目录」填写或单击「浏览」选择目录，单击「检查」识别后即可勾选。修改目录后须重新检查，目录无效时下方列出缺失项。
5. 「环境检查」核对 Windows、.NET Framework、U8 与端口。处理「未通过」项后单击「重新检查」；「注意」不阻止安装。U8 版本非 V18.0、无法识别或组件签名不匹配时记「注意」，单击「查看」可查看受影响的接口。
6. 填写 U8 应用服务器（与 U8 登录界面一致）和允许访问的账套。账套缺省只读，需要写入时先仅勾选测试账套。
7. 选择访问范围。缺省仅允许本机访问；允许其他计算机访问时，填写对应 IP 地址并选择 PFX 证书。
8. 创建第一个调用方密钥，指定权限与账套。
9. 勾选「事件推送服务」时填写推送设置，见[安装事件推送服务](#install-events)。
10. 核对设置后开始安装。调用方密钥仅在完成页显示一次，须立即保存。

![安装程序的环境检查页，逐项显示通过或注意](images/setup-check.png)

安装完成后，在完成页单击「打开管理工具」，在[「开始使用」](guide/manager.md#guide)中测试登录、读取单据并复制调用示例。其他调用见[快速开始](guide/quickstart.md)。

### 安装事件推送服务 {#install-events}

事件推送服务可与其他组件一起安装，也可单独安装。已有安装时运行安装程序，选择「添加组件」。

1. 填写推送地址，即业务系统接收通知的 HTTP 或 HTTPS 地址。
2. 为每个待推送的账套填写 U8 操作员和口令。账套须在 U8 连接服务允许名单中；留空的账套不推送。
3. 状态检查端口缺省为 8090，仅监听本机。端口被占用时在「高级」中指定其他端口。

U8 连接服务位于本机时，安装程序使用填写的操作员逐个测试登录：已安装时在进入下一步前测试，随本次一起安装时在安装完成后测试。登录失败不阻止安装，完成页列出原因。U8 连接服务位于其他计算机时不测试，安装后在管理工具中查看状态。

U8 连接服务位于其他计算机时，按[分两台计算机安装](#split)准备连接文件；本机 API 服务已连接时自动沿用其地址和密钥。U8 连接服务位于本机但未允许本机访问时，确认提示后自动将本机列入允许名单并重新启动 U8 连接服务。

完成页显示签名密钥，须配置至接收方以核验通知来源；后续可在管理工具中查看或更换。推送内容与验签方法见[单据事件](events.md)。

### 分两台计算机安装 {#split}

- **API 服务位于 Linux 主机**：在 U8 应用服务器上仅选「U8 连接服务」和「管理工具」，填写 Linux 主机的 IP 地址。完成后在 Linux 主机上运行 `install.sh`，在完成页单击「连接 Linux 主机」并生成授权码，在 Linux 主机的提示处输入，详见 [Linux 部署](linux.md)。后续也可在管理工具「账套与访问」中打开「连接 Linux 主机」。
- **API 服务或事件推送服务位于另一台 Windows 计算机**（或两台计算机安装时无法直接通信）：
  1. 在 U8 应用服务器上仅选「U8 连接服务」和「管理工具」，填写目标计算机的 IP 地址。完成后单击「导出连接文件」并设置口令。
  2. 将连接文件经安全渠道传输至目标计算机。在 Windows 目标计算机上运行安装程序，仅选所需组件及「管理工具」，选择连接文件并输入口令。Linux 主机离线导入见[使用连接文件](manual-install.md#connect-file)。
  3. 安装完成后删除双方的连接文件。文件包含连接密钥。

## 服务与目录 {#layout}

下表为缺省安装（`SERVICE=u8co`）的布局。使用 `/SERVICE=<名称>` 安装第二套时，服务名为 `<名称>`、`<名称>-api`、`<名称>-events`，程序目录为 `%ProgramFiles%\U8-ERP-CO-API-<名称>`。

| 项目 | U8 连接服务 | API 服务 | 事件推送服务 |
| --- | --- | --- | --- |
| 服务名 | `u8co` | `u8co-api` | `u8co-events` |
| 登录账户 | LocalSystem | 虚拟账户 `NT SERVICE\u8co-api` | 虚拟账户 `NT SERVICE\u8co-events` |
| 端口 | 18089（HTTP，仅对 API 服务所在计算机开放） | 18090（缺省仅监听本机；对外须使用 HTTPS） | 8090（状态检查，仅监听本机） |
| 运行目录 | `%ProgramData%\U8Co\u8co` | `%ProgramData%\U8Co\api` | `%ProgramData%\U8Co\events` |
| 主要设置 | `config.json`、`secret.hex` | `config\api.env`、`keys\caller-keys.json` | `config\config.json`；进度在 `data\state.sqlite3` |
| 日志 | `logs\`；启动失败见 `startup-error.txt` | `logs\` | `logs\` |

- 程序文件位于 `%ProgramFiles%\U8-ERP-CO-API`。运行目录仅允许 SYSTEM、Administrators 和对应服务账户访问。
- 防火墙规则由安装程序维护，仅放行已填写的计算机。更改访问范围须使用管理工具或 `%ProgramFiles%\U8-ERP-CO-API\api\windows\set-access.ps1`（第二套安装为 `U8-ERP-CO-API-<名称>\…`），切勿直接修改规则。
- 新安装缺省在写入前检查操作员的 U8 功能权限，缺少时拒绝；更新时保留原设置。更改方式见[写入前的功能权限检查](configuration.md#write-permission)。
- 全部配置项见[配置参考](configuration.md)。

## HTTPS {#https}

API 服务监听本机以外的地址时须使用 HTTPS。在安装程序「访问范围」页或管理工具「账套与访问」页导入 PFX 证书，续期时重新导入。证书 30 天内到期时 `/healthz` 返回 `tls_cert: "expiring"`。U8 连接服务仅提供 HTTP，须部署于受信任网段。

## 监控 {#monitoring}

- 各服务随 Windows 自动启动，无需用户登录。进程异常结束后 60 秒自动重启：U8 连接服务与 API 服务每日最多两次；事件推送服务不限次数，第三次起每 300 秒重试一次。
- 监控系统轮询 API 服务的 `GET /healthz`。该端点无需令牌，连接异常时仍返回 HTTP 200，须校验响应体：`configured` 须为 `true`，`bridge` 须为 `ok`；`caller_keys`、`oidc_trust`、`stats` 存在时不应为 `degraded`（未配置时不返回对应字段）。字段说明见[存活检查](ref/system/health.md#healthz)。
- 管理工具仅在打开时显示状态，无托盘图标，不发送通知。

## 管理工具 {#manager}

从「开始」菜单打开「U8 接口管理工具」。各页用法见[Windows 客户端（U8 接口管理工具）](guide/manager.md)。

## 更新 {#update}

运行新版本安装程序，选择「更新或修复」。环境检查按现有 `config.json` 中的 `u8Home` 查找 U8（`/U8HOME` 优先）。设置、密钥和日志保持不变；API 服务和事件推送服务更新失败时自动恢复原程序。未安装事件推送服务时，更新不会添加该组件。更新前查看[变更日志](../CHANGELOG.md)并[备份配置](guide/manager.md#backup)。

## 卸载 {#uninstall}

在 Windows 的「应用」或「程序和功能」中卸载。服务、防火墙规则和程序文件将被删除；设置、日志和事件推送进度缺省保留，可选择一并删除，删除后无法恢复。卸载仅影响本套安装的文件，不改动 U8 中的数据。

无人值守卸载运行程序目录中的 `unins000.exe`：`/REMOVECONFIG=1` 删除设置、密钥、自动备份和事件推送进度；`/REMOVELOGS=1` 删除日志和统计。

## 故障排查 {#troubleshooting}

| 现象 | 处理 |
| --- | --- |
| 环境检查提示策略禁止运行 PowerShell 脚本 | 组策略限制了脚本执行策略，由管理员放行安装目录中的脚本 |
| 无法勾选「U8 连接服务」 | 本机未检测到 U8。请在 U8 应用服务器上安装；U8 已安装于本机时，在组件页指定安装目录并单击「检查」，无人值守安装使用 `/U8HOME` |
| 完成页显示「未完成」 | 按提示与完成页列出的日志排查后重新运行安装程序；已写入的设置保留 |
| U8 连接服务无法启动 | 查看运行目录的 `startup-error.txt`，并在管理工具「诊断」页检查环境与配置 |
| API 服务无法启动 | 查看 `%ProgramData%\U8Co\api\logs\service-yyyyMMdd.log`（或 `<APIROOT>\logs\`）。组策略修改过「作为服务登录」时，须包含 `NT SERVICE\ALL SERVICES` |
| 事件推送服务无法启动，或业务系统未收到通知 | 查看事件推送服务运行目录的 `logs\service-yyyyMMdd.log`；在管理工具中查看状态并发送测试事件 |
| `/healthz` 的 `bridge` 为 `unreachable` | U8 连接服务未运行、连接地址或端口有误，或防火墙未放行 |
| `/healthz` 的 `bridge` 为 `refused` | API 服务所在计算机不在 `allowedClients` 名单中、连接密钥不一致，或双方时间偏差超过 120 秒 |
| 调用返回 401、403、503 | 见[部署后核对](getting-started.md#verify) |
| 需要反馈问题 | 在「诊断」页导出诊断包，发送前打开核对内容 |

## 高级安装

### 第二套安装 {#second}

在同一台计算机上另装一套（例如测试环境）时，使用命令行参数 `/SERVICE=<名称>` 启动安装程序。服务名、目录和卸载项均与第一套独立，端口通过 `/BRIDGEPORT`、`/APIPORT`、`/EVENTSPORT` 指定。后续更新须指定相同的 `/SERVICE`。

### 无人值守安装 {#unattended}

```powershell
.\U8-ERP-CO-API-setup-<版本>.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="C:\Temp\setup.log" `
  /COMPONENTS=bridge,api,manager /ANSWERS="C:\Temp\answers.txt"
```

使用 `/COMPONENTS` 选择组件：`bridge`、`api`、`events`（事件推送服务）、`manager`。更新时省略该参数以沿用已安装组件；添加组件时须列出全部组件（含已安装的）。其余参数以 `/名称=值` 传入，或写入 `/ANSWERS=文件`（UTF-8，每行 `名称=值`，`#` 开头为注释）；同时存在时以命令行为准。口令和密钥仅接受文件路径。已有设置的组件沿用原设置，忽略对应参数。

| 参数 | 说明 |
| --- | --- |
| `U8SERVER`、`U8HOME` | U8 应用服务器、U8 安装目录；缺省使用环境检查结果 |
| `ACCOUNTS`、`WRITABLEACCOUNTS` | 允许访问的账套、其中可写入的账套；未列为可写入的均只读 |
| `BRIDGECLIENTS` | 仅安装 U8 连接服务时，API 服务或事件推送服务所在计算机的 IP |
| `CONNECTFILE`、`CONNECTPASSWORDFILE` | U8 连接服务位于其他计算机时的连接文件及口令文件 |
| `BRIDGEURL`、`BRIDGEKEYFILE` | 无连接文件时的 U8 连接服务地址及连接密钥文件 |
| `APICLIENTS`、`PFX`、`PFXPASSWORDFILE` | 允许访问的计算机、HTTPS 证书及口令文件；未指定 `APICLIENTS` 时仅允许本机访问 |
| `KEYNAME`、`KEYPERMISSIONS`、`KEYACCOUNTS`、`KEYOUTFILE` | 第一个调用方密钥；权限缺省 `read`，账套缺省 `all`；密钥写入 `KEYOUTFILE`（目标文件须不存在） |
| `EVENTSSETTINGSFILE` | 事件推送服务设置文件，首次安装必填，格式见下文 |
| `PUSHURL` | 推送地址，设置文件中未指定 `push_url` 时生效。地址含令牌时须写入设置文件或应答文件，切勿经命令行传递 |
| `ALLOWLOCAL` | `1` 表示同意将本机列入已安装的 U8 连接服务允许访问的计算机并重启该服务。首次安装 API 服务或事件推送服务而名单不含本机时必填；未提供时不安装，退出码 7 |
| `SERVICE` | 第二套安装的服务名，缺省 `u8co`；API 服务名为 `<名称>-api`，事件推送服务名为 `<名称>-events`。更新时须指定相同值 |
| `BRIDGEROOT`、`APIROOT`、`EVENTSROOT`、`BRIDGEPORT`、`APIPORT`、`EVENTSPORT` | 运行目录和端口。三项服务的目录不可相同或互相包含，端口不可相同；已安装的服务沿用原目录 |

`EVENTSSETTINGSFILE` 为 UTF-8 编码的 JSON 文件，含操作员口令，安装后应删除：

```json
{
  "push_url": "https://receiver.example.com/u8co-events",
  "accounts": [
    {"acc": "801", "operator": "op001", "password": "<口令>"}
  ]
}
```

账套须在 U8 连接服务允许名单中，否则不安装并返回退出码 7；沿用本机 API 服务连接或使用 `BRIDGEURL` 时名单未知，不核对。每个账套还可指定 `year`、`sources`、`types`、`archives`（见[单据事件](events.md)）；`push_secret` 指定签名密钥，留空时自动生成并保存至事件推送服务运行目录的 `config\push.secret`。安装日志与应答文件不含口令和签名密钥。

退出码：0 成功；1 参数有误；2 已取消；3 准备安装阶段失败；4 安装阶段失败；7 环境或设置未通过检查；10 服务未全部安装完成；13 服务已安装完成，但未创建密钥或未写入 `KEYOUTFILE`。具体原因见 `/LOG` 指定的日志文件。

使用脚本部署事件推送服务见[手动安装](manual-install.md#events-windows)。
