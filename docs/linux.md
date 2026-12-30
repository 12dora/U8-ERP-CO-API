# Linux 部署

API 服务可以运行在 Linux 主机上，U8 连接服务仍安装于 U8 应用服务器。U8 连接服务和 API 服务都在 Windows 上时，使用 [Windows 安装程序](windows.md)更简单，无需阅读本文。

## 准备

| 位置 | 要求 |
| --- | --- |
| U8 应用服务器 | 已安装 U8 连接服务和管理工具，并已开放测试账套，见 [Windows 安装](windows.md#split) |
| Linux 主机 | x86-64 或 ARM64；Docker 和 Docker Compose 2.20.2 或更高版本；可访问 U8 应用服务器的 18089 端口 |
| 需要提供的信息 | Linux 主机的 IP 地址 |

Linux 主机不能访问外网时，见[离线安装](#offline)。

## 安装 {#install}

### 1. 在 U8 应用服务器上生成安装命令

使用管理工具或命令行，结果相同。

**管理工具：** 打开「账套与访问」，单击「连接 Linux 主机」，填写 Linux 主机的 IP 地址，单击「生成安装命令」。

**命令行：** 以管理员身份运行 PowerShell：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File "$env:ProgramFiles\U8-ERP-CO-API\api\windows\pair-connection.ps1" -ClientAddress 192.0.2.20
```

此操作将该 IP 地址加入允许访问的计算机。地址为新增时，U8 连接服务会重新启动。

安装命令包含一次性配对码，10 分钟内有效。安装完成前保持窗口打开。

### 2. 在 Linux 主机上执行安装命令

安装命令的格式如下，请使用第 1 步实际生成的内容：

```bash
curl -fsSLo install.sh https://github.com/12dora/U8-ERP-CO-API/releases/download/v<版本>/install.sh \
  && sudo sh install.sh --pair 192.0.2.10:18089 --pair-code XXXX-XXXX-XXXX-XXXX
```

命令取得连接设置，启动 API 服务并测试连接，过程中不提问。完成后显示接口地址和第一个调用方密钥。密钥仅显示一次，请立即保存。

未安装 Docker 时，命令显示适用于当前系统的安装方法后停止。安装 Docker 后重新执行；配对码过期时重新生成。

### 3. 确认连接

管理工具显示「连接正常」。在 Linux 主机上也可随时检查：

```bash
sudo u8co check
```

检查内容包括网络、连接密钥、两台计算机的时间和开放的账套。需要同时验证 U8 登录时，执行 `sudo u8co check --login-test 801:op001`，按提示输入口令。

检查通过后，按[快速开始](guide/quickstart.md)发送第一个请求。

## 安装后的缺省设置

| 项目 | 缺省值 | 更改方法 |
| --- | --- | --- |
| 部署目录 | `/opt/u8co` | 安装时使用 `--dir` |
| 接口地址 | `http://127.0.0.1:8080`，仅本机可访问 | [允许其他计算机访问](#open) |
| 账套 | 与 U8 连接服务一致，只读账套保持只读 | `sudo u8co setup --accounts 801,802 --readonly-accounts 802` |
| 调用方密钥 | 名称 `app`，只读，可访问全部开放的账套 | `sudo u8co keys --help` |
| 调用统计、审计日志 | 启用，保存在 `data/` | [配置参考](configuration.md#调用统计) |

## 允许其他计算机访问 {#open}

对外提供接口时使用 HTTPS。以下方式任选一种：

```bash
sudo u8co open --cert server.crt --key server.key      # PEM 证书和私钥
sudo u8co open --pfx server.pfx                        # PFX 证书
sudo u8co open --self-signed                           # 自签证书
```

- 使用自签证书时，各调用方须信任 `config/server.crt`。
- 主机启用了防火墙时，另行放行接口端口，并限制来源地址。
- 已有反向代理时无需执行本命令，由反向代理提供 HTTPS 并转发至 `http://127.0.0.1:8080`。

恢复为仅本机访问：`sudo u8co close`。

## 日常操作 {#operate}

| 命令 | 作用 |
| --- | --- |
| `u8co status` | 查看服务状态、版本和连接状态 |
| `u8co check` | 检查配置和连接，给出处理方法 |
| `u8co logs` | 查看日志 |
| `u8co start`、`stop`、`restart` | 启动、停止、重新启动服务 |
| `u8co setup <参数>` | 更改设置并重新启动服务，未指定的设置保持不变 |
| `u8co keys`、`policy`、`oidc`、`stats` | 管理调用方密钥、写入策略、身份提供方，查看调用记录 |
| `u8co upgrade [版本]` | 升级，缺省为最新版本 |
| `u8co backup <文件>`、`restore <文件>` | 备份和恢复配置 |
| `u8co uninstall` | 删除服务，保留部署目录 |

各命令使用 `--help` 查看参数。

### 升级

升级前查看[变更日志](../CHANGELOG.md)。先升级 U8 连接服务，再执行：

```bash
sudo u8co upgrade
```

设置和密钥保持不变。新版本未能正常启动时，自动恢复原版本。

### 备份

```bash
sudo u8co backup site.u8co-backup
```

备份文件包含连接密钥和调用方密钥，由口令保护，口令须另行保存。`data/` 中的统计和审计日志不在备份范围内。详见[配置备份](configuration.md#config-backup)。

## 单据事件服务 {#events}

单据事件服务将 U8 单据的变化通知业务系统。HTTP 推送无需其他组件：

```bash
sudo u8co setup --events-push-url https://app.example.com/u8co/events --events-operator 801:op001
sudo u8co events push-test
```

- 操作员使用仅具有查询权限的 U8 账号，口令按提示输入。
- 接收方使用 `events/push.secret` 中的签名密钥验证来源。
- 使用 Redis Streams 代替 HTTP 推送时，将 `--events-push-url` 及其地址改为 `--events`。Redis 随服务启动，仅供 Compose 网络 `<目录名>_events` 中的容器访问。

事件格式、数据范围和接收方实现见[单据事件](events.md)。

## 离线安装 {#offline}

1. 在可联网的计算机上，从[发布页](https://github.com/12dora/U8-ERP-CO-API/releases)下载 `install.sh` 和 `u8-erp-co-images-<版本>-linux-<架构>.tar.gz`，核对 `SHA256SUMS` 后复制到 Linux 主机的同一目录。架构为 `amd64`（x86-64）或 `arm64`。
2. 按[第 1 步](#install)生成安装命令。在该目录中只执行命令的后半部分：

   ```bash
   sudo sh install.sh --pair 192.0.2.10:18089 --pair-code XXXX-XXXX-XXXX-XXXX
   ```

升级时使用新版本的两个文件执行 `sudo sh install.sh`，无需配对。事件服务使用 Redis 时，另需自行导入镜像 `redis:7-alpine`。

## 由脚本或编码代理安装 {#agent}

- 安装命令不提问，可直接由脚本或编码代理执行。标准输出不是终端时，调用方密钥不显示，保存至部署目录的 `app.key`，仅管理员可读。
- `--json` 使安装命令、`u8co status` 和 `u8co check` 的最后一行输出 JSON，其中不含密钥。
- 退出码：0 成功；1 安装或检查未通过；2 参数有误；3 未安装 Docker 或版本过低。
- 重复执行安装命令不改变已有设置。
- 生成安装命令时，`pair-connection.ps1` 使用 `-Json` 逐行输出进度；安装命令位于 `command` 字段。脚本在配对完成或过期后退出，应在后台运行。

验证安装：`u8co status --json` 的 `ok` 为 `true`，`bridge` 为 `ok`；刚启动时 `bridge` 可能为 `pending`，30 秒内更新。

## 部署目录 {#layout}

| 路径 | 内容 |
| --- | --- |
| `u8co` | 管理命令，`/usr/local/bin/u8co` 指向此文件 |
| `.env` | 版本、监听地址、账套和其他[环境变量](configuration.md) |
| `compose.yml` | 服务定义，由安装程序维护，请勿修改 |
| `compose.override.yml` | 可选。本机的附加设置，例如内存限制、网络，由 Docker Compose 自动合并 |
| `config/` | 写入策略、信任配置、证书等。在 `.env` 中使用 `/config/…` 路径引用 |
| `keys/`、`secrets/` | 调用方密钥、连接密钥 |
| `events/` | 单据事件服务的设置和操作员凭证 |
| `data/` | 调用统计和审计日志 |

`config/`、`keys/`、`secrets/` 中的文件由服务账户（uid 10001）读取。直接编辑或添加文件后，执行 `sudo u8co check` 核对权限和内容，再执行 `sudo u8co setup` 使设置生效。

## 故障排查 {#troubleshooting}

执行 `sudo u8co check`，按提示处理。常见情况：

| 提示 | 处理 |
| --- | --- |
| 无法连接 U8 连接服务 | 核对 U8 应用服务器的地址和端口，确认 U8 连接服务正在运行、两台计算机之间的防火墙已放行 |
| 配对未开启或已结束 | 配对窗口已关闭或配对码已过期。重新生成安装命令 |
| 本机地址与填写的地址不一致，或配对时连接超时 | Linux 主机可能经其他地址访问 U8 应用服务器（多网卡或地址转换）。使用实际的来源地址重新生成安装命令 |
| U8 连接服务拒绝了请求 | 确认本机 IP 地址在「账套与访问」的允许名单中；连接密钥更换后须重新配对 |
| 时间相差超过 120 秒 | 校准两台计算机的时间 |
| 端口已被占用 | 在安装命令末尾添加 `--listen 127.0.0.1:<端口>` 重新执行 |

重新配对仅更新连接地址和连接密钥，其他设置不变：重新生成安装命令，在 Linux 主机上执行。

## 其他安装方式

- 两台计算机之间不能在安装时直接通信时，使用[连接文件](manual-install.md#connect-file)。
- 不使用 Docker，或自行维护 Compose 文件，见[手动安装](manual-install.md#api)。
