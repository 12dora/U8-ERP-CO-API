# Windows 安装与运维

安装程序 `U8-ERP-CO-API-setup-<版本>.exe` 在 Windows 上安装以下组件，安装时不联网：

| 组件 | 作用 | 安装位置 |
| --- | --- | --- |
| U8 连接服务（桥） | 登录 U8 并执行读写 | U8 应用服务器 |
| API 服务 | 接收业务系统的调用 | 同一台计算机，或其他 Windows 计算机 |
| 事件推送服务（缺省不选） | U8 单据有变化时，向业务系统的地址发送 HTTP 通知，见[单据事件](events.md) | 可访问 U8 连接服务的 Windows 计算机 |
| 管理工具 | 管理这些服务的图形界面 | 安装了上述任一服务的计算机 |

API 服务也可安装于 Linux，见 [Linux 部署](linux.md)。

## 准备 {#prepare}

- 64 位 Windows Server 2012 R2、Windows 8.1 或更高版本，管理员账户。
- U8 连接服务需要 .NET Framework 4.8；安装脚本需要 Windows PowerShell 5.1（Server 2012 R2、Windows 8.1 须先安装 WMF 5.1）。两者的安装可能需要重新启动计算机。
- 允许其他计算机访问 API 服务时，准备含私钥的 HTTPS 证书（PFX 文件）。
- U8 版本：本项目在 U8+ V18.0 上开发和测试，其他版本未经验证；环境检查认出其他版本或认不出版本时只给提示，不阻止安装、启动和写入。
- 一个专用测试账套。其他要求见 [环境要求](getting-started.md#requirements)。

### 核对文件 {#checksum}

发布页的 `SHA256SUMS` 列出每个附件的 SHA-256。下载后核对，结果应与该文件中的值一致：

```powershell
Get-FileHash .\U8-ERP-CO-API-setup-<版本>.exe -Algorithm SHA256
```

安装程序没有代码签名，Windows 会提示发布者未知。只运行从本项目发布页下载且校验值一致的文件。

## 安装 {#install}

1. 以管理员身份运行安装程序，选择组件。API 服务与 U8 位于同一台计算机时，勾选「U8 连接服务」「API 服务」「管理工具」；业务系统需要接收变更通知时另勾选「事件推送服务」。未找到 U8 时「U8 连接服务」不可选；U8 安装于本机时，在组件页的「U8 安装目录」填写或单击「浏览」选择目录，单击「检查」，识别后即可选择；修改目录后须重新检查。目录无效时下方将说明缺失项。
2. 「环境检查」列出 Windows、.NET Framework、U8、端口等项目。处理「未通过」的项目后单击「重新检查」；「注意」不影响安装。U8 版本非 V18.0 或无法识别时记「注意」；U8 组件与接口程序不匹配时记「注意」并给出功能个数，单击「查看」列出组件和受影响的接口。
3. 填写 U8 应用服务器（与 U8 登录界面一致）和允许访问的账套。账套缺省只读，需要写入时先仅勾选测试账套。
4. 选择访问范围。缺省仅允许本机访问；允许其他计算机访问时，填写对应 IP 地址并选择证书。
5. 创建第一个调用方密钥，选择权限和账套。
6. 勾选「事件推送服务」时填写推送设置，见[安装事件推送服务](#install-events)。
7. 核对设置后安装。密钥仅在完成页显示一次，应立即保存。

![安装程序的环境检查页，逐项显示通过或注意](images/setup-check.png)

安装后在完成页单击「打开管理工具」，按[「开始使用」](guide/manager.md#guide)测试登录、读取单据并复制调用示例。其他调用见 [快速开始](guide/quickstart.md)。

### 安装事件推送服务 {#install-events}

可与其他组件一起安装，也可单独安装。已有安装时运行安装程序，选择「添加组件」。

1. 填写推送地址，即业务系统接收通知的 HTTP 或 HTTPS 地址。
2. 为每个要推送的账套填写 U8 操作员和口令。账套须在 U8 连接服务允许访问的账套中；操作员和口令留空的账套不推送。
3. 状态检查端口缺省为 8090，仅监听本机。端口被占用时在「高级」中另行指定。

U8 连接服务位于本机时，安装程序使用填写的操作员逐个测试登录：已安装的在进入下一步前测试，随本次一起安装的在安装完成后测试。登录失败时仍可继续安装，完成页将列出原因。U8 连接服务位于其他计算机时不测试，安装后在管理工具中查看状态。

U8 连接服务位于其他计算机时，按[分两台计算机安装](#split)准备连接文件；本机 API 服务已连接时，自动沿用其地址和密钥。U8 连接服务位于本机但未允许本机访问时，安装 API 服务或事件推送服务前会提示确认，确认后将本机加入允许访问的计算机，并重新启动 U8 连接服务。

完成页显示签名密钥，应配置至接收方以验证通知来源。后续由管理员在管理工具中查看或更换。推送内容和接收方验证方法见[单据事件](events.md)。

### 分两台计算机安装 {#split}

1. 在 U8 应用服务器上仅选「U8 连接服务」和「管理工具」，填写 API 服务或事件推送服务所在计算机的 IP 地址。完成后单击「导出连接文件」并设置口令。
2. 将连接文件经安全渠道传输至目标计算机，在目标计算机上仅选「API 服务」「事件推送服务」中所需组件及「管理工具」，选择连接文件并输入口令。API 服务安装于 Linux 时按 [Linux 部署](linux.md) 导入。
3. 完成后删除双方的连接文件。文件包含连接密钥。

### 第二套安装 {#second}

在同一台计算机上另装一套（例如测试环境）时，使用命令行参数 `/SERVICE=<名称>` 启动安装程序。服务名、目录和卸载项均与第一套独立，端口使用 `/BRIDGEPORT`、`/APIPORT`、`/EVENTSPORT` 指定。后续更新时指定相同的 `/SERVICE`。

## 无人值守安装 {#unattended}

```powershell
.\U8-ERP-CO-API-setup-<版本>.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="C:\Temp\setup.log" `
  /COMPONENTS=bridge,api,manager /ANSWERS="C:\Temp\answers.txt"
```

组件用 `/COMPONENTS` 选择：`bridge`、`api`、`events`（事件推送服务）、`manager`。更新时不给，沿用已安装的组件；添加组件时写全，包括已安装的。其余参数写成 `/名称=值`，或写进 `/ANSWERS=文件`（UTF-8，每行 `名称=值`，`#` 开头为注释）；两处都有时以命令行为准。口令和密钥只接受文件。已有设置的组件沿用设置，忽略相应参数。

| 参数 | 内容 |
| --- | --- |
| `U8SERVER`、`U8HOME` | U8 应用服务器、U8 安装目录；缺省用环境检查的结果 |
| `ACCOUNTS`、`WRITABLEACCOUNTS` | 允许访问的账套、其中可写入的账套；未列为可写入的一律只读 |
| `BRIDGECLIENTS` | 仅安装 U8 连接服务时，API 服务或事件推送服务所在计算机的 IP |
| `CONNECTFILE`、`CONNECTPASSWORDFILE` | U8 连接服务位于其他计算机时的连接文件及其口令文件 |
| `BRIDGEURL`、`BRIDGEKEYFILE` | 无连接文件时的地址和连接密钥文件 |
| `APICLIENTS`、`PFX`、`PFXPASSWORDFILE` | 允许访问的计算机、HTTPS 证书及口令文件；未指定 `APICLIENTS` 时仅允许本机访问 |
| `KEYNAME`、`KEYPERMISSIONS`、`KEYACCOUNTS`、`KEYOUTFILE` | 第一个调用方密钥；权限缺省 `read`，账套缺省 `all`；密钥写入 `KEYOUTFILE`（须为不存在的文件） |
| `EVENTSSETTINGSFILE` | 事件推送服务的设置文件，首次安装时必填，格式见下文 |
| `PUSHURL` | 推送地址，设置文件中未指定 `push_url` 时使用。地址含令牌时须写入设置文件或应答文件，切勿通过命令行传递 |
| `ALLOWLOCAL` | `1` 表示同意将本机加入已安装的 U8 连接服务允许名单并重新启动该服务。首次安装 API 服务或事件推送服务而名单中不含本机时需要；未提供时不安装，退出码 7 |
| `SERVICE` | 第二套独立安装的服务名，缺省 `u8co`；API 服务名为其加 `-api`，事件推送服务名为其加 `-events`。更新时须指定相同的值 |
| `BRIDGEROOT`、`APIROOT`、`EVENTSROOT`、`BRIDGEPORT`、`APIPORT`、`EVENTSPORT` | 运行目录和端口。三项服务的目录不可相同或互相包含，端口不可相同；已安装的服务沿用原目录 |

`EVENTSSETTINGSFILE` 是 UTF-8 的 JSON 文件，含有口令，安装后应删除：

```json
{
  "push_url": "https://receiver.example.com/u8co-events",
  "accounts": [
    {"acc": "801", "operator": "op001", "password": "<口令>"}
  ]
}
```

账套须在 U8 连接服务允许访问的账套中，不在其中时不安装，退出码 7；沿用本机 API 服务的连接或使用 `BRIDGEURL` 时名单未知，不核对。

每个账套还可以给 `year`、`sources`、`types`、`archives`，含义见[单据事件](events.md)。`push_secret` 指定签名密钥，不给时自动生成，保存在事件推送服务运行目录的 `config\push.secret`。安装日志和应答文件不含口令和签名密钥。

退出码：0 成功；1 参数有误；2、5 已取消；3、4 复制文件时出错；7 环境或设置未通过检查；10 服务未全部安装完成；13 服务已安装完成，但未创建密钥或未写入 `KEYOUTFILE`。原因见 `/LOG` 指定的日志文件。

## 服务与目录 {#layout}

| | U8 连接服务 | API 服务 | 事件推送服务 |
| --- | --- | --- | --- |
| 服务名 | `u8co` | `u8co-api` | `u8co-events` |
| 登录账户 | LocalSystem | 虚拟账户 `NT SERVICE\u8co-api` | 虚拟账户 `NT SERVICE\u8co-events` |
| 端口 | 18089（HTTP，只对 API 服务所在计算机开放） | 18090（缺省只监听本机；对外时使用 HTTPS） | 8090（状态检查，只监听本机） |
| 运行目录 | `%ProgramData%\U8Co\u8co` | `%ProgramData%\U8Co\api` | `%ProgramData%\U8Co\events` |
| 主要设置 | `config.json`、`secret.hex` | `config\api.env`、`keys\caller-keys.json` | `config\config.json`；推送进度在 `data\state.sqlite3` |
| 日志 | `logs\`，启动失败见 `startup-error.txt` | `logs\` | `logs\` |

- 程序文件在 `%ProgramFiles%\U8-ERP-CO-API`。运行目录只有 SYSTEM、Administrators 和相应的服务账户能访问。
- 防火墙规则由安装程序建立，只放行填写的计算机。更改访问范围用管理工具或 `set-access.ps1`，不要直接修改规则。
- 新安装在写入前检查操作员的 U8 功能权限，缺少时拒绝；更新时保留原设置。更改见[写入前的功能权限检查](configuration.md#write-permission)。
- 设置项见 [配置参考](configuration.md)。

## 事件推送服务 {#events}

将单据变化推送至指定地址的服务，内容见[单据事件](events.md)。使用程序目录 `api\windows` 中的脚本安装和维护，以管理员身份在 64 位 PowerShell 中运行；加 `-Json` 时最后一行输出 JSON 结果。可与 API 服务安装于同一台计算机，也可单独安装。

| | |
| --- | --- |
| 服务名、登录账户 | `u8co-events`，虚拟账户 `NT SERVICE\u8co-events` |
| 运行目录 | `%ProgramData%\U8Co\events` |
| 设置 | `config\config.json`、`config\bridge-secret.hex`（连接密钥）、`config\push.secret`（签名密钥）、`config\operator-<账套>.json`（U8 操作员和口令） |
| 状态库 | `data\state.sqlite3`：已处理位置及未送达的事件 |
| 日志 | `logs\` |
| 状态地址 | `http://127.0.0.1:8090/healthz`，仅限本机访问，无需防火墙规则 |

安装前准备一个 JSON 文件（UTF-8），安装后删除：

```json
{
  "push_url": "https://receiver.example.com/u8co-events",
  "accounts": [
    {"acc": "801", "operator": "op001", "password": "<口令>"}
  ]
}
```

操作员使用仅具查询权限的 U8 账号。每个账套还可指定 `year`、`sources`、`types`、`archives`，含义见[单据事件的配置](events.md#5-配置)。已有签名密钥时填写 `push_secret`，留空则自动生成。

```powershell
.\install-events.ps1 -SettingsFile C:\Temp\events.json                          # U8 连接服务在本机
.\install-events.ps1 -SettingsFile C:\Temp\events.json -BridgeUrl http://192.0.2.10:18089/u8co -BridgeSecretFile C:\Temp\secret.hex
```

| 脚本 | 作用 |
| --- | --- |
| `install-events.ps1` | 安装或更新。已有 `config.json` 时沿用全部设置。`-HealthPort` 修改状态地址端口，`-ValidateOnly` 仅核对 |
| `set-events.ps1` | 修改设置并重启服务：`-PushUrl`；`-SettingsFile`（格式同上，已有账套更新，新增账套追加）；`-NewPushSecret` 更换签名密钥；`-RemoveAccounts 802` 停止推送指定账套，未送达的事件保留在状态库；`-HealthPort` |
| `uninstall-events.ps1` | 删除服务和程序，保留设置、状态库和日志 |

- U8 连接服务位于本机而未允许 `127.0.0.1` 时，安装将中止；附加 `-AllowLocalClient` 确认后自动加入允许名单并重启 U8 连接服务。位于其他计算机时，将本机 IP 加入其允许名单。
- 自动生成的签名密钥仅在完成时显示一次，不写入日志。后续由管理员查看 `config\push.secret`。
- 地址包含令牌时须写入文件的 `push_url`，切勿使用 `-PushUrl`：命令行将进入系统记录。
- 进程异常结束后 60 秒自动重启，第三次起每 300 秒重试一次，不限次数。
- 从标准输入提供设置时写作 `-SettingsFile:-`，中间不留空格。
- 账套订阅了会计科目或汇率档案时，`set-events.ps1` 不接受新的 `year`：须先执行[换年度重置](events.md#6-运维)。
- 更新或修改设置失败时恢复原程序和设置。安装、更新、还原和卸载均不改动状态库；删除状态库后，未送达的事件和停机期间的变更将不再补发（[状态库丢失](events.md#状态库丢失)）。
- 改用 Redis 等其他设置时直接编辑 `config\config.json` 并重启服务；脚本仅修改其负责的配置项。

## HTTPS {#https}

API 服务监听本机以外的地址时必须使用 HTTPS。在安装程序的「访问范围」页，或管理工具「账套与访问」页导入 PFX 证书；续期时重新导入。证书 30 天内到期时 `/healthz` 带 `tls_cert: "expiring"`。U8 连接服务只提供 HTTP，应放在受信任的网段。

## 监控 {#monitoring}

- 各服务随 Windows 自动启动，不需要有人登录。进程异常结束后 60 秒自动重启：U8 连接服务和 API 服务一天内最多两次；事件推送服务不限次数，第三次起每 300 秒重试一次。
- 用监控系统轮询 API 服务的 `GET /healthz`。它不需要令牌，桥不可用时仍返回 HTTP 200，因此要判断响应内容：`configured` 应为 `true`，`bridge` 应为 `ok`，`caller_keys`、`oidc_trust`、`stats` 不应为 `degraded`。字段见 [存活检查](ref/system/health.md#healthz)。
- 管理工具只在打开时显示状态，没有托盘图标，也不发送通知。

## 管理工具 {#manager}

从「开始」菜单打开「U8 接口管理工具」。各页的内容和用法见 [Windows 管理工具](guide/manager.md)。

## 更新 {#update}

运行新版本的安装程序，选择「更新或修复」。环境检查按现有 `config.json` 的 `u8Home` 查找 U8（`/U8HOME` 优先）。设置、密钥和日志保持不变；API 服务和事件推送服务更新失败时自动恢复原程序。未安装事件推送服务时，更新不会添加该组件。更新前查看 [变更日志](../CHANGELOG.md) 的升级说明，并[备份配置](guide/manager.md#backup)。

## 卸载 {#uninstall}

在 Windows 的「应用」或「程序和功能」中卸载。服务、防火墙规则和程序将被删除，设置和日志缺省保留，可选择一并删除，删除后无法恢复。仅删除本套安装所部署服务的文件。事件推送进度随设置保留或删除；保留时重新安装后将继续推送。卸载不改动 U8 中的数据。

无人值守卸载运行程序目录中的 `unins000.exe`；`/REMOVECONFIG=1` 删除设置、密钥、恢复前的自动备份和事件推送的进度，`/REMOVELOGS=1` 删除日志和统计。

## 故障排查 {#troubleshooting}

| 现象 | 处理 |
| --- | --- |
| 环境检查提示策略禁止运行 PowerShell 脚本 | 组策略规定了脚本执行策略，由管理员放行安装目录中的脚本 |
| 不能选择「U8 连接服务」 | 本机未找到 U8。在 U8 应用服务器上安装；U8 安装于本机时，在组件页指定安装目录后单击「检查」，无人值守安装使用 `/U8HOME` |
| 完成页显示「未完成」 | 按提示和完成页列出的日志处理后重新运行安装程序；已写入的设置保留 |
| U8 连接服务无法启动 | 查看运行目录的 `startup-error.txt`，在管理工具「诊断」页检查运行环境和配置 |
| API 服务无法启动 | 查看 `logs\service-yyyyMMdd.log`。组策略修改过「作为服务登录」时，须包含 `NT SERVICE\ALL SERVICES` |
| 事件推送服务无法启动，或业务系统未收到通知 | 查看事件推送服务运行目录的 `logs\service-yyyyMMdd.log`；在管理工具中查看状态并发送测试事件 |
| `/healthz` 的 `bridge` 为 `unreachable` | U8 连接服务未运行，或不允许 API 服务所在的计算机访问 |
| 调用返回 401、403、503 | 见 [部署后核对](getting-started.md#verify) |
| 需要反馈问题 | 在「诊断」页导出诊断包，发送前打开核对内容 |
