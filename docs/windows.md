# Windows 安装与运维

安装程序 `U8-ERP-CO-API-setup-<版本>.exe` 在 Windows 上安装以下组件，安装时不联网：

| 组件 | 作用 | 安装位置 |
| --- | --- | --- |
| U8 连接服务（桥） | 登录 U8 并执行读写 | U8 应用服务器 |
| API 服务 | 接收业务系统的调用 | 同一台计算机，或另一台 Windows 计算机 |
| 管理工具 | 管理两个服务的图形界面 | 有上述任一服务的计算机 |

API 服务也可以装在 Linux 上，见 [Linux 部署](linux.md)。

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

1. 以管理员身份运行安装程序，选择组件。API 服务与 U8 在同一台计算机时，三个组件都选。没有找到 U8 时「U8 连接服务」不可选；U8 装在本机时，在组件页的「U8 安装目录」填写或「浏览…」选择目录，点「检查」，认出后即可选择；改过目录后须重新检查。目录不对时下方说明缺什么。
2. 「环境检查」列出 Windows、.NET Framework、U8、端口等项目。处理「未通过」的项目后点击「重新检查」；「注意」不影响安装。U8 版本不是 V18.0 或认不出时记「注意」；有 U8 组件与接口程序不匹配时记「注意」并给出功能个数，点「查看」列出组件和受影响的接口。
3. 填写 U8 应用服务器（与 U8 登录界面一致）和允许访问的账套。账套缺省只读，需要写入时先只选测试账套。
4. 选择访问范围。缺省只允许本机访问；允许其他计算机访问时，填写它们的 IP 地址并选择证书。
5. 创建第一个调用方密钥，选择权限和账套。
6. 核对设置后安装。密钥只在完成页显示一次，应立即保存。

![安装程序的环境检查页，逐项显示通过或注意](images/setup-check.png)

安装后在完成页点击「打开管理工具」，按[「开始使用」](guide/manager.md#guide)测试登录、读取一张单据并复制调用示例。其他调用见 [快速开始](guide/quickstart.md)。

### 分两台计算机安装 {#split}

1. 在 U8 应用服务器上只选「U8 连接服务」和「管理工具」，填写 API 服务所在计算机的 IP 地址。完成后点击「导出连接文件」并设置口令。
2. 把连接文件经安全渠道传到另一台计算机，在那里只选「API 服务」和「管理工具」，选择连接文件并输入口令。API 服务装在 Linux 上时按 [Linux 部署](linux.md) 导入。
3. 完成后删除两边的连接文件。文件含有连接密钥。

### 第二套安装 {#second}

在同一台计算机上另装一套（例如测试环境）时，用命令行参数 `/SERVICE=<名称>` 启动安装程序。服务名、目录和卸载项都与第一套分开，端口用 `/BRIDGEPORT`、`/APIPORT` 指定。以后更新时给出相同的 `/SERVICE`。

## 无人值守安装 {#unattended}

```powershell
.\U8-ERP-CO-API-setup-<版本>.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="C:\Temp\setup.log" `
  /COMPONENTS=bridge,api,manager /ANSWERS="C:\Temp\answers.txt"
```

组件用 `/COMPONENTS` 选择。其余参数写成 `/名称=值`，或写进 `/ANSWERS=文件`（UTF-8，每行 `名称=值`，`#` 开头为注释）；两处都有时以命令行为准。口令和密钥只接受文件。已有设置的组件沿用设置，忽略相应参数。

| 参数 | 内容 |
| --- | --- |
| `U8SERVER`、`U8HOME` | U8 应用服务器、U8 安装目录；缺省用环境检查的结果 |
| `ACCOUNTS`、`WRITABLEACCOUNTS` | 允许访问的账套、其中可写入的账套；未列为可写入的一律只读 |
| `BRIDGECLIENTS` | 只装 U8 连接服务时，API 服务所在计算机的 IP |
| `CONNECTFILE`、`CONNECTPASSWORDFILE` | 只装 API 服务时的连接文件及其口令文件 |
| `BRIDGEURL`、`BRIDGEKEYFILE` | 没有连接文件时的地址和连接密钥文件 |
| `APICLIENTS`、`PFX`、`PFXPASSWORDFILE` | 允许访问的计算机、HTTPS 证书及口令文件；不给 `APICLIENTS` 时只允许本机访问 |
| `KEYNAME`、`KEYPERMISSIONS`、`KEYACCOUNTS`、`KEYOUTFILE` | 第一个调用方密钥；权限缺省 `read`，账套缺省 `all`；密钥写进 `KEYOUTFILE`（须是不存在的文件） |
| `SERVICE` | 第二套独立安装的服务名，缺省 `u8co`；API 服务名为它加 `-api`。更新时给相同的值 |
| `BRIDGEROOT`、`APIROOT`、`BRIDGEPORT`、`APIPORT` | 运行目录和端口 |

退出码：0 成功；1 参数有误；2、5 已取消；3、4 复制文件时出错；7 环境或设置未通过检查；10 服务没有全部装好；13 服务已装好，但没有创建密钥或没有写入 `KEYOUTFILE`。原因见 `/LOG` 的文件。

## 服务与目录 {#layout}

| | U8 连接服务 | API 服务 |
| --- | --- | --- |
| 服务名 | `u8co` | `u8co-api` |
| 登录账户 | LocalSystem | 虚拟账户 `NT SERVICE\u8co-api` |
| 端口 | 18089（HTTP，只对 API 服务所在计算机开放） | 18090（缺省只监听本机；对外时使用 HTTPS） |
| 运行目录 | `%ProgramData%\U8Co\u8co` | `%ProgramData%\U8Co\api` |
| 主要设置 | `config.json`、`secret.hex` | `config\api.env`、`keys\caller-keys.json` |
| 日志 | `logs\`，启动失败见 `startup-error.txt` | `logs\` |

- 程序文件在 `%ProgramFiles%\U8-ERP-CO-API`。运行目录只有 SYSTEM、Administrators 和相应的服务账户能访问。
- 防火墙规则由安装程序建立，只放行填写的计算机。更改访问范围用管理工具或 `set-access.ps1`，不要直接修改规则。
- 新安装在写入前检查操作员的 U8 功能权限，缺少时拒绝；更新时保留原来的设置。更改见[写入前的功能权限检查](configuration.md#write-permission)。
- 设置项见 [配置参考](configuration.md)。

## HTTPS {#https}

API 服务监听本机以外的地址时必须使用 HTTPS。在安装程序的「访问范围」页，或管理工具「账套与访问」页导入 PFX 证书；续期时重新导入。证书 30 天内到期时 `/healthz` 带 `tls_cert: "expiring"`。U8 连接服务只提供 HTTP，应放在受信任的网段。

## 监控 {#monitoring}

- 两个服务随 Windows 自动启动，不需要有人登录。进程异常结束后 60 秒自动重启，一天内最多两次。
- 用监控系统轮询 API 服务的 `GET /healthz`。它不需要令牌，桥不可用时仍返回 HTTP 200，因此要判断响应内容：`configured` 应为 `true`，`bridge` 应为 `ok`，`caller_keys`、`oidc_trust`、`stats` 不应为 `degraded`。字段见 [存活检查](ref/system/health.md#healthz)。
- 管理工具只在打开时显示状态，没有托盘图标，也不发送通知。

## 管理工具 {#manager}

从「开始」菜单打开「U8 接口管理工具」。各页的内容和用法见 [Windows 管理工具](guide/manager.md)。

## 更新 {#update}

运行新版本的安装程序，选择「更新或修复」。环境检查按现有 `config.json` 的 `u8Home` 查找 U8（`/U8HOME` 优先）。设置、密钥和日志保持不变；API 服务更新失败时自动恢复原来的程序。更新前查看 [变更日志](../CHANGELOG.md) 的升级说明，并[备份配置](guide/manager.md#backup)。

## 卸载 {#uninstall}

在 Windows 的「应用」或「程序和功能」中卸载。服务、防火墙规则和程序被删除，设置和日志缺省保留，可以选择一并删除，删除后不能恢复。卸载不改动 U8 中的数据。

无人值守卸载运行程序目录中的 `unins000.exe`；`/REMOVECONFIG=1` 删除设置、密钥和恢复前的自动备份，`/REMOVELOGS=1` 删除日志和统计。

## 故障排查 {#troubleshooting}

| 现象 | 处理 |
| --- | --- |
| 环境检查提示策略禁止运行 PowerShell 脚本 | 组策略规定了脚本执行策略，由管理员放行安装目录中的脚本 |
| 不能选择「U8 连接服务」 | 本机没有找到 U8。在 U8 应用服务器上安装；U8 装在本机时，在组件页指定安装目录后点「检查」，无人值守安装用 `/U8HOME` |
| 完成页显示「未完成」 | 按提示和完成页列出的日志处理后重新运行安装程序；已写入的设置保留 |
| U8 连接服务不能启动 | 查看运行目录的 `startup-error.txt`，在管理工具「诊断」页检查运行环境和配置 |
| API 服务不能启动 | 查看 `logs\service-yyyyMMdd.log`。组策略改过「作为服务登录」时，须包含 `NT SERVICE\ALL SERVICES` |
| `/healthz` 的 `bridge` 为 `unreachable` | U8 连接服务未运行，或不允许 API 服务所在的计算机访问 |
| 调用返回 401、403、503 | 见 [部署后核对](getting-started.md#verify) |
| 需要反馈问题 | 在「诊断」页导出诊断包，发送前打开核对内容 |
