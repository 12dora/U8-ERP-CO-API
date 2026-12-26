# Linux 部署

在 Linux 主机上使用 Docker 启动 API 服务（及可选的事件推送服务）。桥安装于 U8 应用服务器（[Windows 安装](windows.md#split)），通过 `u8co-api setup` 生成部署目录并核对连通，此后仅需使用 `docker compose`。

需要：Docker 和 Docker Compose 插件（2.20.2 或更高版本，生成的 `compose.yml` 用到了 `depends_on` 的 `required: false`）；本机能访问桥的端口（缺省 18089）。下文 `<所有者>` 是发布镜像的 GitHub 所有者（小写），`<版本>` 是发布版本号。地址和账套是占位。

## 1. 导出连接文件

在装桥的计算机上（`co/` 和 `api/windows/` 按仓库里的相对位置放着），以管理员执行。`192.0.2.20` 是这台 Linux 主机在桥看来的来源地址：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\api\windows\export-connection.ps1 `
  -ClientAddress 192.0.2.20 -AskPassword -OutFile site.u8co-connect
```

连接文件（`*.u8co-connect`）里有桥地址、共享密钥和账套名单。

- 持有文件和口令即可以服务身份调用桥：经安全渠道传输至 Linux 主机，导入后双方均须删除。
- `-AskPassword` 或 `-PasswordFile` 用口令保护文件（PBKDF2-SHA256、AES-256-CBC、HMAC-SHA256）。不给时内容是明文。
- 导入时给了口令而文件没有口令保护会被拒绝：文件可能在传递中被换过。
- `-ClientAddress` 经 `set-access.ps1` 将地址加入桥的 `allowedClients` 和防火墙规则，并重启桥服务。未提供时不修改。
- 其他参数：`-BridgeHost`（本机对外的地址，缺省按到目标计算机的路由取）、`-Accounts`（只导出部分账套）、`-BridgeRoot`、`-Force`。

不导出连接文件时，准备桥地址和 `<root>\secret.hex` 里的共享密钥，下一步会问。

## 2. 生成部署目录并启动

```bash
mkdir u8co && cp site.u8co-connect u8co/
docker run --rm -it --user 0 -v "$PWD/u8co:/setup" ghcr.io/<所有者>/u8-erp-co-api:<版本> setup
cd u8co && docker compose up -d
curl -s http://127.0.0.1:8080/healthz
```

`setup` 只问缺的项：连接文件口令、监听地址（缺省 `127.0.0.1:8080`）、第一把调用方密钥的名称和权限（缺省只读），可选做一次登录测试。最后核对桥可达、两台计算机的时钟差、账套是否放行，并给出接口地址和调用方密钥（只显示一次）。

`--user 0` 使 `setup` 可将密钥文件属主设为服务账户（服务本身以非 root 账户运行）。

新部署缺省开启[调用统计](configuration.md#调用统计)和按日审计（`data/`），并写好不加限制的写入策略文件，需要时直接用 `policy freeze` 等命令。没要第一把调用方密钥时写出空的密钥文件，以后用 `keys create` 添加。

全部用参数给出、不提问的写法：

```bash
docker run --rm -i --user 0 -v "$PWD/u8co:/setup" ghcr.io/<所有者>/u8-erp-co-api:<版本> setup --non-interactive \
  --bridge-url http://192.0.2.10:18089/u8co --accounts 801 --bridge-secret-file - < secret.hex
```

| 参数 | 作用 |
| --- | --- |
| `--connect`、`--connect-password-file` | 连接文件和它的口令；`--delete-connect-file` 导入后删除 |
| `--bridge-url`、`--bridge-secret-file` | 桥地址和共享密钥文件（`-` 为标准输入） |
| `--accounts`、`--readonly-accounts` | 开放的账套、其中只读的账套（`none` 清空） |
| `--listen` | 监听地址，如 `0.0.0.0:8080` |
| `--key-name`、`--key-permissions`、`--no-key` | 第一把调用方密钥 |
| `--events`、`--events-operator`、`--events-password-file` | 单据事件服务（第 5 节） |
| `--events-push-url` | 事件用 HTTP 推送到这个地址，不用 Redis（第 5 节） |
| `--login-test 801:op001`、`--password-file` | 登录测试。会真正登录 U8，口令不保存 |
| `--image-prefix`、`--image-version` | 从源码自行构建的镜像 |
| `--allow-simulated` | 开发用：允许桥地址指向[模拟桥](development.md)。缺省拒绝 |

监听本机以外的地址时接口是明文 HTTP，口令会在网络上传输：放在做 TLS 的反向代理后面，或按 [HTTPS](configuration.md#https) 配置证书。

## 3. 部署目录

| 路径 | 内容 |
| --- | --- |
| `compose.yml` | 服务定义，生成后不再改写，可按需修改 |
| `.env` | 版本、监听地址、桥地址、账套。其他环境变量（[配置参考](configuration.md)）直接追加至此文件 |
| `secrets/bridge.secret` | 桥的共享密钥，只有服务账户能读 |
| `keys/` | 调用方密钥文件 |
| `config/` | 可选文件（信任配置、写入策略等），`.env` 里写 `/config/...` 路径。归服务账户，其他账户只读 |
| `data/` | 调用统计、按日审计文件（`.env` 里写 `/data/...` 路径） |
| `events/` | 事件服务的配置、操作员凭证和推送验签密钥 |

再次运行 `setup` 不带参数时不改任何设置；带参数时只改对应的项，`.env` 里的其他行和 `events/config.json` 的其他设置保留。`.env` 里 `setup` 管理的项如果写法在 Compose、systemd 和 shell 里读出来不一样（值里有空格而没加引号、带行尾注释），会改成加引号的写法，注释移到上一行；同名的行以最后一行为准。去掉账套时，只读例外和分流桥路由里还有它会被拒绝，先改那两处。

`setup` 仅管理标准位置：两个密钥固定为 `secrets/bridge.secret`、`keys/u8co-keys.json`，其他引用文件的设置须指向 `secrets/`、`keys/`、`config/`、`events/`。现有部署使用其他路径时 `setup` 不作任何改动：可使用 `--check` 排查（按服务实际使用的文件核对），或将文件移至标准位置并更新设置后再运行。

手工放入 `config/` 的写入策略和信任配置文件须归属服务账户（容器部署为 uid 10001），否则 `policy`、`oidc` 命令无法修改。原有部署的 `compose.yml` 将 `./config` 挂载为只读时，如需在容器内执行这些命令，须移除 `:ro` 并执行 `sudo chown 10001 config`。

容器内 `config/` 可写，因此控制接口服务进程的主体亦可修改信任配置、写入策略和分流桥路由；无需在容器内使用 `policy`、`oidc` 命令时，可在 `compose.yml` 中将其挂载为只读（`./config:/config:ro`）。

调用方密钥的管理：

```bash
docker compose exec u8co-api u8co-api keys list
docker compose exec u8co-api u8co-api keys create --name app-b --accounts 801 --read --write
```

## 4. 检查与排错

```bash
docker run --rm -it --user 0 -v "$PWD/u8co:/setup" ghcr.io/<所有者>/u8-erp-co-api:<版本> setup --check
```

日常查看与桥的连接，看 `/healthz` 的 `bridge`（每 30 秒更新）：

```bash
curl -s http://127.0.0.1:8080/healthz
```

`ok` 为正常；`refused` 表示桥拒绝了本机请求；`unreachable` 表示无法连接；`unhealthy` 表示桥自身异常。状态变化时服务日志会记录处理建议（`docker compose logs u8co-api`）。具体原因可通过上述 `setup --check` 逐项核对，或在安装了桥的 Windows 计算机上打开管理工具的「概览」页查看。

`--check` 只读不写，缺省桥和每个分流桥都核对，没有账套走缺省桥时也核对它的密钥。设置指向的写入策略、信任配置和分流桥文件缺失或无效时检查不通过；分流桥文件要在部署目录的 `config/` 里。加 `--login-test 801:op001` 时另做登录测试。

| 提示 | 处理 |
| --- | --- |
| 无法连接桥 | 核对地址和端口；桥服务是否正在运行；Windows 防火墙是否放行本机 |
| 桥拒绝了请求 | 桥的 `allowedClients` 要有本机地址（`set-access.ps1 -BridgeClients`，给完整名单）；两端密钥一致 |
| 时钟相差超过 120 秒 | 两台计算机都校对时间，否则桥拒绝全部请求 |
| 账套不在 allowedAccounts 里 | 在桥上用 `set-access.ps1 -Accounts` 开放 |
| 桥地址为本机回环地址 | 容器内的 `127.0.0.1` 指向容器自身，须改用桥所在计算机的网络地址 |

## 5. 单据事件服务

```bash
docker run --rm -it --user 0 -v "$PWD/u8co:/setup" ghcr.io/<所有者>/u8-erp-co-api:<版本> setup \
  --events --events-operator 801:op001
cd u8co
docker compose up -d
docker compose exec u8co-events u8co-events status
```

- 生成 `events/config.json` 和操作员凭证文件（含口令，只有服务账户能读），`.env` 里加 `COMPOSE_PROFILES=events,events-redis`。
- 同时启动 Redis。Redis 不映射端口：消费方加入 Compose 网络 `<目录名>_events`，或在 `compose.yml` 里改成只绑本机。
- 单据类型、数据源、轮询间隔在 `events/config.json` 里改，见 [单据事件](events.md)。

### HTTP 推送（不用 Redis）

事件推送服务可将每条事件直接 POST 至指定地址，请求格式和接收方实现见 [单据事件](events.md)。

需要 0.3.0 或更高版本的镜像，0.2.0 的事件服务不认这项配置。已有部署先按[升级](#8-升级与备份)换到新版本：`setup` 不改 `.env` 里已有的 `U8CO_VERSION`。

```bash
docker run --rm -it --user 0 -v "$PWD/u8co:/setup" ghcr.io/<所有者>/u8-erp-co-api:<版本> setup \
  --events-push-url https://app.example.com/u8co/events --events-operator 801:op001
cd u8co
docker compose up -d
docker compose restart u8co-events
docker compose exec u8co-events u8co-events push-test
```

- `--events-push-url` 包含 `--events`。交互运行 `setup --events` 时会问推送地址，回车为 Redis（已在推送时为保持现有地址）。
- 地址须为 `http://` 或 `https://`，包含主机名，仅使用 ASCII 字符，不含账号口令和锚点。容器内的 `127.0.0.1` 指向容器自身。明文 `http://` 下单据内容在网络上不加密。`events/config.json` 本机其他账户可读，切勿将口令或令牌写入地址，接收方应使用签名核验来源。
- `setup` 在 `events/config.json` 中写入 `publisher.kind`、`push.url`、`push.secret_file`，移除 `publisher.batch`，`.env` 的 `COMPOSE_PROFILES` 仅保留 `events`（用户另加的 profile 保留）。
- 验签密钥生成在 `events/push.secret`（只有服务账户能读），已有时保留原值。`setup` 不显示它：在部署目录里用 `sudo cat events/push.secret` 取出交给接收方。
- `setup --check` 核对地址写法和密钥文件，不发请求；`push-test` 发一条测试事件。
- 从 Redis 切换时，原 Redis 容器不会自动停止：`docker compose --profile events-redis rm -sf redis`。数据卷 `redis-data` 保留。
- 0.2.0 生成的 `compose.yml` 照常可用，只是 Redis 仍会一起启动；不需要时删掉其中的 `redis` 服务、`redis-data` 卷和事件服务的 `depends_on`。
- 改回 Redis 改两处：`events/config.json` 的 `publisher.kind` 改为 `redis`，`.env` 的 `COMPOSE_PROFILES` 改为 `events,events-redis`；然后 `docker compose up -d && docker compose restart u8co-events`。直接部署没有第二处，但要确认 `redis.url` 指向实际的 Redis。

## 6. 离线安装

发布附件 `u8-erp-co-images-<版本>-linux-<架构>.tar.gz`（`amd64`、`arm64`）含接口和事件服务两个镜像，同名 `.txt` 是导入步骤：

```bash
docker load -i u8-erp-co-images-<版本>-linux-amd64.tar.gz
```

之后同第 2 节。事件服务用 Redis 时另需 `redis:7-alpine`（HTTP 推送不需要），它不在包里：在能联网的计算机上 `docker pull` 后 `docker save` 传过来。

## 7. 不用 Docker

需要 [uv](https://docs.astral.sh/uv/) 和本仓库的 `api/` 目录（下例放在 `/opt/u8co/api`）。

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

服务进程不能写 `config/`。写入策略用命令修改，在服务之外以服务账户执行；`--file` 指向在用的文件时先与它比较，放宽项要用 `--confirm` 确认：

```bash
sudo -u u8co /opt/u8co/api/.venv/bin/u8co-api policy set --file /etc/u8co/config/write-policy.json < new.json
```

## 8. 升级与备份

升级：将 `.env` 中的 `U8CO_VERSION` 更新为新版本号，然后执行：

```bash
docker compose pull && docker compose up -d
```

离线时先 `docker load` 新的镜像包，只执行 `docker compose up -d`。旧版本的 `.env`、密钥和 `compose.yml` 照常可用；[变更日志](../CHANGELOG.md) 写明需要新增的设置。回退时改回原版本号。不用 Docker 时换上新的 `api/` 目录，重新执行 `uv sync`，重启服务。

备份配置（口令至少 10 个字符，放在文件里）：

```bash
docker run --rm --user 0 -v "$PWD/u8co:/setup" -v "$PWD:/out" ghcr.io/<所有者>/u8-erp-co-api:<版本> \
  backup --out /out/site.u8co-backup --password-file /out/backup.password
docker run --rm --user 0 -v "$PWD/u8co:/setup" -v "$PWD:/out" ghcr.io/<所有者>/u8-erp-co-api:<版本> \
  restore --in /out/site.u8co-backup --password-file /out/backup.password --inspect   # 去掉 --inspect 才写入
```

备份包含连接密钥和调用方密钥，须与口令分开妥善保管。备份与还原范围见[配置备份](configuration.md#config-backup)。统计库和审计文件位于 `data/`，如需保留须另行复制。

事件服务的状态和 Redis 数据在命名卷 `events-state`、`redis-data` 里，丢失后事件服务要重新回填（[单据事件](events.md)）。

## 9. 用 compose 样例手工部署

不使用 `setup`、自行维护 compose 文件时，可从 `api/compose.example.yml` 和 `api/.env.example` 开始：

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

- 样例缺省使用已发布的镜像，在 `.env` 里用 `U8CO_IMAGE_OWNER` 给出所有者。从源码构建时按样例里的注释改用 `build: .`，执行 `docker compose up -d --build`。
- 镜像以 uid 10001 运行，密钥文件须让 uid 10001 可读。
  - 普通文件的权限宽于 0600（属组或其他用户有任何权限）时，服务拒绝使用该文件，按未配置处理并记一条警告，`/v1/co/*` 全部 503。
  - 挂在 `/run/secrets/` 下的 docker secrets（或同一路径下的 Kubernetes Secret 卷）不检查权限。
  - 启动后看 `/healthz` 的 `configured` 是否为 `true`。
- 样例仅将端口绑定于本机，根文件系统只读，移除全部 capability。
- 镜像带健康检查（`python -m u8co_api.healthcheck`，请求 `/healthz`）。
- 构建需要代理时，使用 Docker 代理设置或临时的 `--build-arg HTTP_PROXY=…`，切勿将代理写入 Dockerfile 或镜像。
- 切勿将密钥写入 compose 文件、`.env`、镜像或仓库。
