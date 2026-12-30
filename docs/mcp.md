# MCP 服务

`mcp/` 为 MCP（Model Context Protocol）服务 `u8co-mcp`：AI 客户端（Claude Code、Claude Desktop、Cursor 等）将其作为子进程启动，经标准输入输出通信；该服务再经 HTTPS 调用 API 服务的 `/v1/co/*`。AI 代理因此可通过若干通用工具读写 U8，无需自行拼接 HTTP 请求或管理令牌与口令。

```
AI 客户端 --stdio (MCP)--> u8co-mcp（本机） --HTTPS + Bearer--> API 服务 --> 桥 --> U8
```

- 只用 Python 标准库（3.10 及以上），没有第三方依赖。
- 不直接连桥，不需要桥的共享密钥；API 服务的全部检查（令牌读写分级、账套白名单、限流、审计）照常生效。
- 账套、操作员、口令来自本机配置并注入每个请求；AI 代理无法查看口令，仅可在配置列出的身份中选择（「多个 U8 身份」），不可切换为其他操作员。

## 1. 安装

在仓库根目录：

```bash
uv tool install ./mcp          # 或 pipx install ./mcp
which u8co-mcp
```

安装完成后命令为 `u8co-mcp`。未安装时也可通过 `python3 -m u8co_mcp` 运行（在 `mcp/` 目录下或将其加入 `PYTHONPATH`）。

## 2. 配置

1. 在身份提供方为 MCP 单独登记一个 client credentials 客户端（例如 `mcp-client`），在 API 的信任配置里给它需要的权限：只查询就只给读权限（[调用方认证](authentication.md#oidc)）。
2. 在 U8 里给它用的操作员最小的功能权限和数据权限。
3. 写本机配置和密钥文件：

```bash
mkdir -p ~/.config/u8co
cp mcp/mcp.example.json ~/.config/u8co/mcp.json      # 改 base_url、token、u8
printf '%s' '<客户端密钥>' > ~/.config/u8co/mcp-client-secret
printf '%s' '<U8 口令>'   > ~/.config/u8co/mcp-u8-password
chmod 600 ~/.config/u8co/mcp-client-secret ~/.config/u8co/mcp-u8-password
```

键的含义、令牌来源与权限要求见下文[配置文件 `mcp.json`](#config-ref)。使用 API 服务签发的调用方密钥时，将密钥存为文件，配置 `"token": {"type": "file", "path": "~/.config/u8co/api-token"}`，无需身份提供方。密钥权限由 API 判定：配置了 `mgmt` 段即列出 `u8_mgmt_*` 工具，密钥无经营管理权限时调用返回 403。口令也可置于环境变量 `U8CO_MCP_PASSWORD`（仅用于 `u8` 段的缺省身份）。只读场景在配置中设 `"read_only": true`，写工具即不出现。存货核算记账、期末处理和经过存货核算的月末结账耗时数分钟，按 `long_timeout_s`（缺省 1000 秒）等待。

4. 自检：

```bash
u8co-mcp --check
```

它读配置、取令牌、调一次 `GET /v1/co/health`，结果写到标准错误。配置有错时服务照样能启动（客户端里每次工具调用都返回 `config_error`，便于看到原因），所以接入客户端之前先用 `--check` 确认。配了多个身份时，它另按身份各输出一行 `名称 账套/操作员`（只读的加「只读」），并确认每个身份的口令文件可读；不登录 U8，不输出口令。`u8co-mcp --version` 打印版本。

### 多个 U8 身份

`u8` 段是缺省身份，`identities` 列出其余身份（最多 15 个），一个 MCP 服务即可按不同的 U8 操作员、账套调用：

```json
"u8": {"acc": "801", "year": "2026", "operator": "op001", "password_file": "~/.config/u8co/mcp-u8-password",
       "name": "default", "label": "主管核对"},
"identities": [
  {"name": "clerk", "label": "业务员录入", "acc": "801", "operator": "op002", "password_file": "~/.config/u8co/mcp-u8-op002"},
  {"name": "audit", "label": "审计追溯", "acc": "802", "operator": "op003",
   "password_file": "~/.config/u8co/mcp-u8-op003", "read_only": true}
]
```

键见下文[配置文件 `mcp.json`](#config-ref)。

- 选身份：配了两个及以上身份时，`u8_describe`、`u8_read`、`u8_resolve`、`u8_idempotency_get`、`u8_report_uap`、`u8_write` 多一个可选参数 `as`（取值是身份名称，缺省用 `u8` 段的身份）；参数说明里列出每个身份的名称、说明、账套和操作员，代理按任务选用。只有缺省身份时工具定义不变。`u8_mgmt_*` 不用 `as`，仍按 `mgmt.accounts` 各账套的登录执行。
- 只读：每个身份各有 `read_only`。`u8_write` 的 `as` 只列可写的身份；用只读身份调写路由返回 `read_only`（「身份 audit 只读，不能调用写路由」）。全部身份只读（或顶层 `read_only` 为 `true`）时不提供 `u8_write`。
- 结果：配了两个及以上身份时，这些工具的成功和失败结果都带顶层 `as`，对话记录里能看到是哪个身份执行的。
- 不需要切换会话：每个调用自带身份，登录信息随请求体发出，没有「当前身份」这种会话状态，交替使用多个身份互不影响。
- 审计：本服务不另写审计文件，以 API 审计为准：每条记录含 `operators`（`账套=操作员`）、调用方和用户（[架构](architecture.md)「审计」）。建议将该调用方信任项的 `operators.allow` 限定为已配置的上述操作员，即使客户端被修改也无法使用其他操作员（[授权键](authentication.md#授权键)）。

## 3. 接入 AI 客户端

各客户端的配置都是「启动哪个命令、带哪些环境变量」。下面假定 `u8co-mcp` 在 `PATH` 上，配置文件在缺省位置；不在缺省位置时加环境变量 `U8CO_MCP_CONFIG`。

### Claude Code

```bash
claude mcp add u8co --scope user -- u8co-mcp
# 配置文件不在缺省位置时：
claude mcp add u8co --scope user --env U8CO_MCP_CONFIG=$HOME/.config/u8co/mcp.json -- u8co-mcp
```

`--scope user` 对本机所有项目生效；只给一个项目用时换成 `--scope project`（写进项目的 `.mcp.json`，里面不要放口令）。`claude mcp list` 查看是否连上。

### Claude Desktop

编辑 `claude_desktop_config.json`（macOS 在 `~/Library/Application Support/Claude/`，Windows 在 `%APPDATA%\Claude\`），然后重启 Claude Desktop：

```json
{"mcpServers": {
  "u8co": {"command": "u8co-mcp", "env": {"U8CO_MCP_CONFIG": "~/.config/u8co/mcp.json"}}
}}
```

图形界面启动的程序不一定继承终端的 `PATH`，`command` 找不到时写 `u8co-mcp` 的绝对路径（`which u8co-mcp`）。

### Cursor

在 `~/.cursor/mcp.json`（全局）或项目里的 `.cursor/mcp.json` 写同样的结构：

```json
{"mcpServers": {"u8co": {"command": "u8co-mcp"}}}
```

其他支持 stdio MCP 的客户端照此配置：命令 `u8co-mcp`，没有参数。

### 托管（HTTP 方式，多人共用）

AI 平台在服务端代多用户调用工具时，不在各终端启动子进程，而是将 `u8co-mcp` 部署为 HTTP 服务：

```
AI 平台 --HTTP (MCP Streamable HTTP) + 用户的 Bearer--> u8co-mcp（托管）
        --HTTPS + 服务令牌 + X-U8co-Caller-Token: 用户的 Bearer--> 身份绑定服务（部署方自行运行）
        --HTTPS + 用户的 Bearer + 该用户本人绑定的 U8 登录--> API 服务
```

```bash
u8co-mcp --http --host 0.0.0.0 --port 8095       # 配置里 token 为 {"type": "incoming"}
```

- 协议：`POST /mcp`（`http.path`），一条 JSON-RPC 消息（或批量）一个请求；含请求时回 `200 application/json`，只有通知时回 HTTP 202 Accepted。无状态，不发 `Mcp-Session-Id`，不开 SSE 流（`GET` / `DELETE /mcp` 回 405）。`GET /healthz` 不要令牌，给健康检查用。
- 令牌和工具：`token.type` 必须是 `incoming`，且配置 `read_only: true`，否则不启动（退出码 2）。没有配置 `person_proxy.accounts` 时只提供 `u8_guide` 和（令牌有经营管理权限时的）`u8_mgmt_*`；配置后另提供读取工具 `u8_describe`、`u8_read`、`u8_resolve`、`u8_report_uap`（见「通用读取」）。`u8_write`、`u8_idempotency_get` 无论怎么配都不列出，调用回 `-32602`；也没有 `as` 参数，`identities` 不能配置。共用的 U8 登录不存在（`u8` 段可以省略，`u8.password_file` 和 `U8CO_MCP_PASSWORD` 都不允许）。每个请求的 `Authorization: Bearer` 原样放在 `X-U8co-Caller-Token` 头里转给身份绑定服务，本服务不持有客户端密钥，也不持有任何 U8 口令；没有令牌回 401，JWT 已过期回 401（`invalid_token`）。工具列表、经营管理门控都按本次请求的令牌算，所以同一个服务对不同用户列出的工具可以不同。
- 连接：HTTP/1.1 长连接。凡不是 2xx 的响应都带 `Connection: close` 并关闭连接（请求体可能没读，不能复用）；不接受 `Transfer-Encoding`（分块上传），回 411 并关闭，请求体必须带 `Content-Length`，上限 256 KiB（超过回 413）。同时最多处理 32 个连接，超出时回 503（`Retry-After: 1`）；套接字读写 30 秒超时，空闲长连接 30 秒后关闭。收到 `SIGTERM` 后停止接受新连接，等在途请求最多 25 秒再退出（Compose 示例里 `init: true`、`stop_grace_period: 30s`）。
- 经营管理的缺省账套：工具没给 `accounts` 时，取配置的账套与令牌账套声明（`mgmt.accounts_claim`，缺省 `u8co_accs`）的交集；令牌没有这个声明，或声明值不是数组、字符串时，交集为空，工具报 `bad_arguments`，不发出请求。`accounts_claim` 写空串时取配置的全部账套。显式给出的 `accounts` 不按声明过滤，由身份绑定服务和 API 判断。
- 经营管理按人查询：托管方式下不能配置共用的 U8 登录（`mgmt.accounts` 里有 `operator` 或 `password_file` 时不启动），配置了 `mgmt` 就必须配置顶层 `person_proxy`（原 `mgmt.person_proxy` 已移到顶层，写在 `mgmt` 里启动报错）。每次工具调用只发一次请求给身份绑定服务（多账套也一次，带全部账套），由它验证调用者令牌、找到调用者本人在各账套绑定的 U8 操作员，再以这些操作员的登录一次调 API（多账套合并照常在 API 里做），结果只含这些操作员的功能权限和数据权限允许的数据。多账套全有或全无：任一账套没有绑定或无权，整个调用失败；API 部分账套失败（`complete` 为 `false`）时本服务也按失败处理（`incomplete`），不返回已取到的账套数据。工具列表仍按令牌的经营管理声明决定（只影响显示），能不能查以身份绑定服务和 API 的判断为准。
- 通用读取：`person_proxy.accounts`（1 到 32 个账套）是读取工具可查的账套，这些工具各带 `acc` 参数（取值限于这些账套）：只配一个账套时可省略，配了多个时必填；`u8_describe` 总是可省略，只有查字段（`type`、`archive`、`gl`）且配了多个账套时才需要。需要 U8 登录的路由（单据、档案、报表、`meta/fields`、`archives/resolve`、`reports/uap/*`、`compat/check` 等）每次调用一个账套、一次请求交给身份绑定服务，以调用者本人在该账套绑定的 U8 操作员执行，结果只含该操作员的功能权限、数据权限和字段权限允许的数据；不需要登录的路由（`health`、`meta`、`compat/status`、`openapi`）带调用者的令牌直接调 API。`body` 里出现 `acc`、`accs`、`login`、`logins`、`operator`、`password`、`password_enc` 时本服务拒绝（`bad_arguments`），不发出。
- 审计：令牌 `sub` 是 UUID 时，调 API 另带 `X-U8co-User`（`http.user_header`）。这个头只记审计，不是授权；授权仍看令牌本身的声明。经营管理查询和通用读取的审计由身份绑定服务和 API 记录（调用者、账套、路由、结果），本服务的日志不写令牌和请求体。
- 托管方式按令牌的 `sub` 找到用户，只支持 OIDC 令牌，不支持调用方密钥。
- 平台一侧：每个用户各自授权（按用户的 OAuth 连接），令牌由身份提供方按该用户的权限签发；不要用一个共享令牌加用户头冒充多人。
- 部署：`mcp/Dockerfile`（只用标准库，构建不联网）、`mcp/compose.example.yml`、`mcp/mcp.http.example.json`。对外放在 TLS 反向代理后面；只给服务端调用时 `http.allowed_origins` 留空，带 `Origin` 头的请求一律拒绝。键的说明见下文[HTTP 方式配置](#http-config)。

#### 身份绑定服务

`person_proxy.url` 指向的服务由部署方自行实现和运行，本服务按下面的协议调用它，经营管理查询和通用读取共用同一个地址和服务令牌。每次工具调用一次请求。经营管理查询单账套写 `acc`，多账套写 `accs`（二者恰好一个）；通用读取只有一个账套 `acc`，另可带 `query`：

```
POST {person_proxy.url}
Authorization: Bearer <person_proxy.token_file 里的服务令牌>
X-U8co-Caller-Token: <调用者本次请求的 Bearer 令牌，原样>
Content-Type: application/json; charset=utf-8

{"acc": "801", "route": "reports/mgmt/pnl", "body": {"fiscal_year": 2026, "period_from": 1, "period_to": 3}}
{"accs": ["801", "802"], "route": "reports/mgmt/pnl", "body": {"fiscal_year": 2026, "period_from": 1, "period_to": 3}}
{"acc": "801", "route": "vouchers/load", "body": {"type": "sale_order", "id": 9000000002}, "query": {"fields": "lines.cInvCode", "compact": "true"}}
```

- `route`：经营管理查询取 `reports/mgmt/overview`、`reports/mgmt/pnl`、`reports/mgmt/sales`、`reports/mgmt/arap_terms`、`reports/mgmt/cash_stock`、`reports/mgmt/bs`、`reports/mgmt/ratios`、`reports/mgmt/ops`，依次对应 API 的 `mgmt/overview`、`mgmt/pnl`、`mgmt/sales`、`mgmt/arap`、`mgmt/cash_stock`、`mgmt/bs`、`mgmt/ratios`、`mgmt/ops`；通用读取取 API 的路由名（去掉 `/v1/co/` 前缀，如 `vouchers/load`、`reports/gl_balance`、`meta/fields`、`archives/resolve`、`reports/uap/run`），只会是读路由。
- `body` 是工具参数去掉 `accounts` 后的 API 请求体（经营管理查询的 `consolidate` 有就照传），从不含 `logins`、`login`、`acc`、`accs`、`operator`、`password`、`password_enc`（服务端见到这些键应回 400 `forbidden_field`）。`query`（可省略）是 `fields`、`compact` 等查询参数，值都是字符串。
- 服务端应当：用服务令牌认证本服务（常量时间比较）；验证调用者令牌的签名、签发方、受众和有效期；经营管理查询另检查经营管理声明和账套声明含每个账套；按令牌 `sub` 找到调用者在每个账套的 U8 操作员绑定，缺任何一个就整体拒绝；只放行上面这几类路由（通用读取只放行读路由，并检查调用者有该账套的读取权限）；以调用者令牌为 Bearer 一次调 API：经营管理查询把本人的登录放在 `logins` 里（`year` 取 `fiscal_year`，`date` 本年取今天、往年取 `period_to` 的月末），通用读取把本人的 `acc`、`operator`、`password` 写在请求体顶层（请求体里的 `year`、`date` 照用，没有则按 API 缺省），`query` 原样带上；不记录口令和报表数字。
- 响应：`200 {"ok": true, "data": <API 的 JSON>}`；没有绑定 `409 {"error": {"code": "binding_missing", "accs_missing": ["802"]}}`（`accs_missing` 可省略，只列账套号）；无权 `403`，`code` 为 `mgmt_forbidden`（经营管理声明或账套不符）、`read_forbidden`（调用者没有该账套的读取权限）或 `no_permission`（操作员缺功能权限）；`400 forbidden_field`；`401`（不认本服务的服务令牌）。API 失败时，经营管理查询回 502 / 504；通用读取回 API 的 HTTP 状态和 `{"error": <API 的错误对象>}`，原样不改。
- 本服务不回显服务端的错误消息，已知的拒绝码（`binding_missing`、`mgmt_forbidden`、`read_forbidden`、`no_permission`）按固定的说明转述。通用读取收到的其余非 2xx 响应按 API 错误转述，只取四项：`code`（只收不超过 64 个字符的 snake_case，否则记为 `bad_response`）、`message`（字符串，不超过 500 个字符，已去掉口令和令牌；否则用「身份绑定服务返回 HTTP {status}（账套 {acc}）」）、`retryable`（布尔值，缺省时 429、502、503、504 为 `true`）、`field`（1 到 128 个字符），其余内容一律丢弃。

## 4. 工具

路由名是 API 路径去掉 `/v1/co/` 前缀，例如 `vouchers/create`、`reports/gl_balance`、`health`、`meta`（后两个是 GET）。全部路由及其读写分级在包内的 `routes.json` 里，与 API 的路由表一致（有测试核对）。

| 工具 | 参数 | 作用 |
| --- | --- | --- |
| `u8_guide` | 无 | 返回给代理看的简短操作指南（中文）：先解析、再查字段、先预演、再写入、写后核对；504 的处理；幂等键；`fields` / `compact` |
| `u8_describe` | `route?`、`type?`（配 `op?`、`source?`）、`archive?`、`gl?`、`as?`、`acc?` | 四个选择一次只给一个。`route`：该路由的请求 JSON Schema（取自 API 的 `/v1/openapi.json`，展开引用，去掉 `acc`、`operator`、`password`，约 12 KB 封顶）、说明和读写分级；`type`：meta 里该单据类型的条目（操作、可写字段、必填项、生单来源、预演模式）加 `field_refs`，`op`（`create` 缺省、`update`、`generate`）和 `source`（`generate` 必填）选字段所属的操作；`archive`：meta 里该档案的条目；`gl=true`（或 `type=gl`）：meta 的 `gl` 和 `gl_field_refs`；不带参数：路由目录（路由、读写、说明）。`type`、`archive`、`gl` 另调 `meta/fields`（[字段标签](ref/system/meta.md#fields)），把本账套模板里的字段中文名、类型、必填、枚举放进 `fields`；这一步失败时照样返回 meta 的内容，另带 `fields_error`（同工具错误的形状）。结果超过大小上限时按步骤删减（先去掉重复的可写字段表，再截枚举、去枚举，再只留字段名和中文名，最后从最长的字段列表尾部删项并标 `fields_truncated`），做过的步骤列在 `trimmed` 里 |
| `u8_read` | `route`（读路由）、`body?`、`fields?`、`compact?`（缺省 `true`）、`as?`、`acc?` | 调读路由，包括 `meta/fields`、`vouchers/search`、`vouchers/load_many`、`archives/get_many`、`compat/check`（U8 兼容性自检，登录一次，须账套主管）、`compat/status`（同上的最近结果，不注入账套和口令，`body` 只收布尔的 `detail`，其他字段在本服务拒绝，不发出）。销售发票 `code_like` 同时匹配数电/金税发票号，行上另有 `amount`（与 `open_amount`、`settled` 只算有权限的明细行）；`settled` 筛核销状态（销售发票无权看金额时 403）；无权按 `defines.defineN` 搜索时 403。账龄/往来账期另有 `max_overdue_days`、`oldest_overdue_date`（起算日与 `basis` 相同）。`fields`、`compact` 转成查询参数（[响应裁剪](guide/conventions.md#fields-compact)） |
| `u8_write` | `route`（写路由）、`body`、`dry_run?`（缺省 `false`）、`idempotency_key?`、`as?` | 调写路由。`dry_run: true` 做预演（`architecture.md`「预演」）；`body` 里也可以写 `dry_run`，但必须是 JSON 布尔值，与参数 `dry_run` 不一致时拒绝（`arap/writeoff/auto` 的计划模式也这样传）。每个正式写入（不是预演）没给键时都自动生成一个（UUID），包括审核、删除、核销和自动核销的执行；预演和自动核销的计划模式从不带键。结果（成功或失败）里带用到的 `idempotency_key`，重试时用同一个。`read_only` 时（配置或所有身份）没有这个工具；托管方式没有 |
| `u8_resolve` | `items`（`[{archive, q}]`）、`limit?`、`include_disabled?`、`as?`、`acc?` | 名称 → 编码，调 `archives/resolve`（[名称解析](ref/archives/overview.md#resolve)） |
| `u8_idempotency_get` | `route`（任一写路由）、`key`、`as?` | 按幂等键查第一次请求的结果，调 `idempotency/get`（`architecture.md`「幂等键」）；托管方式没有 |
| `u8_report_uap` | `action`（`catalog`、`describe`、`run`）、`report?`、`view?`、`filters?`、`sub?`、`q?`、`after?`、`limit?`（`run` 缺省 50）、`year?`、`date?`、`as?`、`acc?` | 通用报表：用 U8 自己的报表组件查目录、过滤项并运行任意报表，调 `reports/uap/*`（[通用报表](ref/reports/uap.md)）。低频使用，常用报表用 `u8_read` 调专用的 `reports/*`。登录照常注入；`run` 的读超时不低于 180 秒 |
| `u8_mgmt_overview`、`u8_mgmt_pnl`、`u8_mgmt_sales`、`u8_mgmt_arap`、`u8_mgmt_cash_stock`、`u8_mgmt_bs`、`u8_mgmt_ratios`、`u8_mgmt_ops` | `fiscal_year`、`period_to`、`period_from?`（缺省等于 `period_to`；`u8_mgmt_bs`、`u8_mgmt_ratios` 缺省 `1`，即年初）、`accounts?`（配置里的账套，1 到 32 个；缺省取配置账套中令牌账套声明 `mgmt.accounts_claim` 列出的，`accounts_claim` 为空串时取全部）、`consolidate?`（只有 2 个及以上账套时才合并，缺省合并），以及各报表的参数：利润表 `include_unposted?`、`dims?`、`compare?`（`prior_year` 去年同期，`prior_period` 前一个等长期间）；销售 `group_by?`（`customer`、`inventory`、`person`、`department`、`period`）、`top?`、`compare?`；往来 `side?`（`ar` / `ap`，没有 `both`）、`as_of?`、`buckets?`、`default_credit_days?`；资产负债表、财务比率 `include_unposted?`；运营指标 `sections?`（`inventory`、`production`、`quality`、`purchase_delivery`、`sales_delivery`、`backlog` 的子集，缺省全部）、`idle_days?`（30 到 1095，缺省 180）。概览、资金存货没有额外参数（用 API 的缺省） | 经营管理查询，分别调 `mgmt/overview`、`mgmt/pnl`、`mgmt/sales`、`mgmt/arap`、`mgmt/cash_stock`、`mgmt/bs`（资产负债表）、`mgmt/ratios`（财务比率）、`mgmt/ops`（运营指标）（[经营管理查询](ref/reports/mgmt.md)；没有 `mgmt/meta` 的工具）。只在配置了 `mgmt`、`enabled` 不为 `false`，且令牌带经营管理声明（`claim` 为 `true`，或令牌的 `scope` / `scp` 含配置的 `scope`）时出现（配置参考）。stdio 方式下 `logins` 由配置的各账套登录注入（`year` 取 `fiscal_year`，`date` 本年取今天、往年取 `period_to` 的月末）；托管方式下不注入任何登录，经身份绑定服务以调用者本人的 U8 操作员一次执行，多账套全有或全无（上文「身份绑定服务」）；没有权限时调用返回 `mgmt_forbidden` |

`as` 只在配了两个及以上身份的 stdio 方式出现（「多个 U8 身份」）；`acc` 只在托管方式配了 `person_proxy.accounts` 时出现（「托管」的「通用读取」）。托管方式下 `u8_describe` 只有查字段时才要 `acc`，`u8_read` 只调读路由，`u8_report_uap` 的 `year`、`date` 照传给身份绑定服务。

生产与供应链查询使用 `u8_read`。生产用料见 `reports/mo_allocations`、`reports/material_check`；采购见 `reports/purchase_price_history`、`reports/inspection_pending`、`reports/unbilled_receipts`、`reports/purchase_receipts_daily`；货位流水见 `stock/position_moves`。用 `u8_describe` 查各路由的参数和限制。

`body` 就是 API 的请求体去掉公共字段：`acc`、`operator`、`password` 由服务注入，`body` 里出现 `acc`、`operator`、`password`、`password_enc` 时工具报错；`year`、`date` 可以在 `body` 里覆盖（`date` 缺省本机今天）。

结果：成功时是一段紧凑 JSON 文本（API 的响应体原样；`u8_write` 用了幂等键时另加 `idempotency_key`），同时放在 `structuredContent` 里。失败时工具结果带 `isError: true`，内容是：

```json
{"status": 409, "error": {"code": "u8_rejected", "message": "…", "retryable": false}, "retry_after": 5, "idempotency_key": "…"}
```

| 键 | 说明 |
| --- | --- |
| `status` | API 的 HTTP 状态；服务在本机就失败（没有发出请求，或发出后没收到响应）时为 `0` |
| `error` | API 的错误体（`code`、`message`、`retryable`，可能有 `field`、`hint`，见 [错误码](guide/errors.md#shape)），或本机生成的同形错误 |
| `retry_after` | 响应头 `Retry-After` 的秒数，有才带 |
| `error.accounts`、`error.accs_missing` | 托管方式的经营管理查询失败时：本次请求的账套号；没有绑定时缺绑定的账套号（只有账套号） |
| `idempotency_key` | `u8_write` 用了幂等键时带上，重试用同一个 |
| `as` | 配了两个及以上身份时带上，是执行这次调用的身份名称（成功和失败都有） |

`status` 为 `0` 时的 `code`：

| code | 含义 |
| --- | --- |
| `bad_arguments` | 工具参数无效（`as` 非已配置身份，`acc` 不在 `person_proxy.accounts` 中，`body` 含账套、操作员、口令，`dry_run` 非布尔值，预演携带幂等键，`u8_describe` 的选择参数组合无效等），`field` 可能指明参数 |
| `config_error` | 配置文件或密钥文件不可用（见 `--check`） |
| `token_failed` | 无法获取令牌（令牌端点不可达或拒绝） |
| `read_only` | 配置了 `read_only`，或所用身份只读（`身份 <名称> 只读，不能调用写路由`），却调用了写路由 |
| `mgmt_forbidden` | 调用了 `u8_mgmt_*`，但配置未启用 `mgmt`，或令牌无经营管理声明 |
| `unavailable` | 无法连接 API，请求未发出，`retryable: true` |
| `outcome_unknown` | 写请求可能已送达但未收到响应；或写请求在 API 前置网关（反向代理）上收到非 API 错误格式的 502、503、504。按结果未知处理：先核对，切勿直接重试 |
| `internal_error` | 服务自身出错，详情见标准错误日志 |

托管方式经身份绑定服务执行的调用另有这些来自它的 `code`（`status` 为它的 HTTP 状态）：`binding_missing`（409，调用者在该账套没有绑定 U8 操作员）、`mgmt_forbidden`（403，没有该账套的经营管理权限；经营管理查询里未知的 403 也归为它）、`read_forbidden`（403，没有该账套的读取权限，只用于通用读取）、`no_permission`（403，绑定的操作员缺这项查询的功能权限）、`forbidden_field`（400，请求体带了登录字段）、`proxy_unauthorized`（401，身份绑定服务不认本服务的令牌，检查配置）、`incomplete`（经营管理查询的 API 部分账套失败，整体不返回，`retryable: true`）；连不上时 `status` 为 0、`code` 为 `unavailable`。通用读取里 API 自己的错误（如 400 `field`、403、404、409、429）带 API 的 `code`、`message`、`retryable` 和 `field` 原样转述，规则见「身份绑定服务」。

读请求在网关上得到非 API 格式的错误时是 `bad_response`（429、502、503 为 `retryable: true`）。

另外提供一个资源 `u8co://guide`（`resources/list`、`resources/read`）：同 `u8_guide` 的指南。

### 提示模板

`prompts/list` 列出三个分析模板，`prompts/get` 返回一条用户消息，写明按什么顺序调哪些工具、结论写什么（结构、同比环比、风险）。`prompts` 能力的 `listChanged` 为 `false`。

| 名称 | 作用 | 用到的工具 |
| --- | --- | --- |
| `business_analysis` | 经营分析：收入、毛利、客户和产品结构、同比环比、应收风险 | `u8_mgmt_overview`、`u8_mgmt_pnl`、`u8_mgmt_sales`、`u8_mgmt_arap` |
| `financial_analysis` | 财务分析：资产负债结构、偿债、盈利、营运比率和利润变化 | `u8_mgmt_bs`、`u8_mgmt_ratios`、`u8_mgmt_pnl`、`u8_mgmt_arap`、`u8_mgmt_cash_stock` |
| `operations_analysis` | 运营分析：库存呆滞、生产完工、质检合格率、交付准时率、订单积压 | `u8_mgmt_ops`、`u8_mgmt_cash_stock` |

参数（字符串）：`fiscal_year`（必填）、`period_to`（必填）、`period_from`（缺省 `1`，即年初累计）、`accounts`（逗号分隔的账套号，缺省为工具的缺省账套）。消息只引用当前会话列出的工具：没有经营管理工具时改用 `u8_read` 调 `reports/*` 报表（经营分析：`customer_churn`、`sales_price_history`、`open_orders`；财务分析：`gl_balance`、`arap_aging`、`cash_flow`；运营分析：`stock_age`、`production_daily`、`mo_progress`、`qm_pass_rate`、`arrival_otif`、`sales_otif`），两者都没有时只说明缺少分析工具；托管方式没有配置 `person_proxy.accounts` 时只列经营管理工具。提示名不存在、缺必填参数或参数值不对时回 JSON-RPC `-32602`。

协议版本：`initialize` 接受 `2025-11-25`、`2025-06-18`、`2025-03-26`、`2024-11-05`，客户端给的版本在其中时原样回应，否则回 `2025-11-25`。

## 5. 推荐的调用顺序

建议代理按以下顺序执行写入（与指南一致，完整示例见 [快速开始](guide/quickstart.md)）：

1. **解析。** 用户提供名称（「甲公司」「示例存货 X1」）时，使用 `u8_resolve` 转换为编码；`ambiguous`、`partial` 须交由用户确认，切勿自行选择。
2. **查字段。** 调用 `u8_describe type=<类型>`（修改附加 `op=update`，生单附加 `op=generate source=<来源>`）查看可写字段、中文名、必填项、枚举值及字段对应的档案。查找已有单据使用 `u8_read vouchers/search`（销售发票可按数电号、`settled` 筛选核销；账龄与往来账期查看最长逾期天数），批量读取使用 `vouchers/load_many` / `archives/get_many`。
3. **预演。** 调用 `u8_write dry_run=true`，将 `docs` 中的客户、存货、数量、金额展示给用户确认。`validate_only` 表示 U8 自身的保存校验未执行。
4. **写入。** 用户确认后以相同 `body` 去掉 `dry_run` 再次调用；记录结果中的 `idempotency_key`（未提供时自动生成），重试时沿用原键。
5. **核对。** 使用 `u8_read vouchers/load` 等回读结果。
6. **出错。** `retryable: true` 按 `Retry-After` 稍后重试；504 `outcome_unknown` 切勿直接重试，先经 `u8_idempotency_get`（已带键时）或 `u8_read` 核对；400 按 `field` 修正后重发。

## 6. 安全

- 代理能做的就是这个令牌和配置里这些 U8 操作员能做的全部。给最小权限；只读场景用只读令牌 + `read_only: true`；多个身份时只给需要写入的身份开写，其余设 `read_only`，并在 API 信任项的 `operators.allow` 里只写配置的操作员。
- 托管方式不保存共用的 U8 登录：经营管理查询和通用读取一律经身份绑定服务以调用者本人的 U8 操作员执行，不能让多人借同一个操作员看到超出自己 U8 权限的数据；写入在托管方式下不可用。请求体里的登录字段在本服务就被拒绝，身份绑定服务也应再拒一次。
- 客户端的「每次调用前确认」开关建议对 `u8_write` 保持打开，至少在预演之后、正式写入之前由人确认。
- 口令、客户端密钥、令牌只在本机密钥文件或环境变量里；服务的日志写到标准错误，不含这些内容，错误信息也会去掉它们。配置文件、密钥文件都不要放进任何仓库或项目目录。
- stdio 方式只在本机经标准输入输出通信，不监听端口。HTTP 方式（上文「托管」）只接受带 Bearer 令牌的请求，缺省只绑 `127.0.0.1`，令牌只在本次请求内使用，不缓存、不写日志。
- 调 API 和令牌端点时不使用系统代理（忽略 `HTTPS_PROXY` 等环境变量），也不跟随重定向，令牌和口令只发给配置里的地址。
- API 的限流按调用方计：代理循环调用时会先碰到 429 `rate_limited`，按 `Retry-After` 等待。

## 7. 测试

单元测试只用标准库，不连任何服务（HTTP 层用假的传输替换）：

```bash
python3 -m unittest discover -s mcp/tests -t mcp
```

在仓库根目录运行。API 侧另有测试核对 `mcp/u8co_mcp/routes.json` 与 API 的路由表一致（`api/tests`）。

## 8. 配置文件 `mcp.json` {#config-ref}

配置文件缺省路径为 `~/.config/u8co/mcp.json`，可通过环境变量 `U8CO_MCP_CONFIG` 更改，样例见 `mcp/mcp.example.json`。配置文件不存放密钥，仅填写密钥文件路径；切勿提交真实配置。

```json
{"base_url": "https://u8co.example.com",
 "token": {"type": "client_credentials", "token_url": "https://auth.example.com/oauth/token",
           "client_id": "mcp-client", "client_secret_file": "~/.config/u8co/mcp-client-secret", "scope": "openid"},
 "u8": {"acc": "801", "year": "2026", "operator": "op001", "password_file": "~/.config/u8co/mcp-u8-password"},
 "read_only": false, "timeout_s": 90, "long_timeout_s": 1000, "ca_file": null}
```

### 服务与超时

| 键 | 说明 |
| --- | --- |
| `base_url` | 必填。API 服务地址，不含 `/v1/co`。须为 `https://`（本机回环 `localhost` / `127.0.0.1` 可用 `http://`），不可含用户名、口令或查询串 |
| `token` | 必填。Bearer 令牌来源，见下文 |
| `read_only` | 缺省 `false`。`true` 时不提供 `u8_write` 并拒绝写调用 |
| `timeout_s` | 调用 API 的超时秒数，1 到 600，缺省 90（须大于桥的 75 秒）。MCP 读 API 的 `reports/uap/run` 时限取 `timeout_s` 与 180 秒中的较大者；API 读桥该路由取 `U8CO_BRIDGE_TIMEOUT` 与 150 秒中的较大者 |
| `long_timeout_s` | 长时操作（`ia/post`、`ia/period_end`、`openings/post` `module=ia`、`periods/close` `module=ia` 或 `through=true`）超时秒数，不小于 `timeout_s`、不超过 7300；省略时取 1000 与 `timeout_s` 中的较大者。API 的 `U8CO_BRIDGE_LONG_TIMEOUT` 须相应放长 |
| `ca_file` | 可选，自签证书的 CA 文件（PEM）。TLS 证书校验始终启用 |
| `timezone` | 可选，缺省登录日期所用时区（写法同 `U8CO_TIMEZONE`），省略时使用本机时区；IANA 时区名须系统或 Python 具备 `tzdata` |
| `allow_insecure_http` | 缺省 `false`。仅可与 `token.type: incoming` 同时使用，`true` 时允许非回环 `http://` 的 `base_url`（如容器内网），不影响 `token_url` |
| `http` | 可选，HTTP 方式监听设置，见下文[HTTP 方式配置](#http-config) |
| `person_proxy` | 可选，身份绑定服务。仅 `token.type: incoming` 可配置；配置 `mgmt` 时必填 |
| `mgmt` | 可选，经营管理查询（`u8_mgmt_*`），见下文 |

### 缺省 U8 身份（`u8`）与其他身份（`identities`）

| 键 | 说明 |
| --- | --- |
| `u8.acc`、`u8.operator` | 必填（`token.type: incoming` 时可省略整个 `u8` 段）。三位账套号与 U8 操作员编码 |
| `u8.year` | 可选，四位账套年度；省略时由 API 按登录日期确定 |
| `u8.password_file` | U8 操作员口令文件。亦可由环境变量 `U8CO_MCP_PASSWORD` 提供（优先，仅用于 `u8` 段） |
| `u8.name`、`u8.label` | 可选。名称缺省 `default`；说明不超过 32 个字符，不含控制字符 |
| `u8.read_only` | 可选，缺省 `false`。`true` 时禁止该身份调用写路由 |

`identities`（可选，1 到 15 项，与 `u8` 合计最多 16 个，不可与 `token.type: incoming` 共用）：每项含 `name`（必填，`^[a-z][a-z0-9_-]{0,31}$`，全局唯一）、`acc`、`operator`、`password_file`（必填）及可选的 `label`、`year`、`read_only`（缺省 `false`）。存在未知键、名称重复或（账套、操作员、年度）完全相同时启动失败。

### 令牌来源（`token`）

| `token.type` | 键 | 行为 |
| --- | --- | --- |
| `client_credentials` | `token_url`、`client_id`、`client_secret_file`（必填），`scope`（可选） | 以 client credentials 换取令牌，缓存至过期前 60 秒；API 返回 401 时丢弃缓存重试一次。`token_url` 地址规则同 `base_url` |
| `file` | `path` | 每次调用重读文件（调用方密钥或外部刷新的 OIDC 令牌） |
| `env` | `name` | 每次调用读取该环境变量 |
| `incoming` | 无 | 仅用于 HTTP 方式：将请求的 `Authorization: Bearer` 原样转给 API 或身份绑定服务，不缓存、不刷新 |

### 经营管理（`mgmt`）

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `accounts` | 必填 | 1 到 32 项，各账套只读登录 `{acc, operator, password_file}`（`incoming` 方式仅写 `{acc}`），账套不可重复 |
| `claim` | `u8co_mgmt` | 令牌经营管理权限声明名，须与 API 信任项 `mgmt_claim` 一致（API 侧无缺省值） |
| `scope` | 无 | 经营管理权限 scope 值，须与 API 信任项 `mgmt_scope` 一致，字母或下划线开头，仅含字母、数字与 `_.:/-` |
| `accounts_claim` | `u8co_accs` | 令牌可用账套声明名，须与 API 信任项一致；无此声明时写 `""` |
| `enabled` | `true` | 是否启用经营管理工具 |

- JWT 令牌：未传 `accounts` 时取配置账套与 `accounts_claim` 交集（无交集时返回 `bad_arguments`）。`enabled` 为 `true` 且 `claim` 为 `true` 或 `scope`/`scp` 含配置值时列出工具（仅解码载荷，不验签，授权以 API 为准）。
- 调用方密钥（`u8co_`）：`enabled` 为 `true` 且未配 `person_proxy` 时列出工具，`claim`、`scope`、`accounts_claim` 不生效；未传 `accounts` 时取 `mgmt.accounts` 全部账套。配置 `person_proxy` 时不列出（身份绑定服务依赖令牌 `sub`）。
- `incoming` 方式：禁止 `u8.password_file` 与 `U8CO_MCP_PASSWORD`；`person_proxy` 须位于顶层。

**密钥文件权限：** 客户端密钥、令牌文件与 U8 口令文件须为普通文件，权限不对属组和其他用户开放（`0600`），去首尾空白后非空；路径中的 `~` 自动展开。工具 `body` 禁止含 `acc`、`operator`、`password`、`password_enc`，`year`、`date` 可覆盖。

### HTTP 方式配置 {#http-config}

`u8co-mcp --http`（或 `http.enabled: true`）须同时满足 `token.type: incoming` 与 `read_only: true`，否则以退出码 2 拒绝启动。样例见 `mcp/mcp.http.example.json`。

| `http` 的键 | 缺省 | 说明 |
| --- | --- | --- |
| `enabled` | `false` | `true` 时无需 `--http` 即以 HTTP 方式运行 |
| `host`、`port` | `127.0.0.1`、`8095` | 监听地址与端口，命令行 `--host` / `--port` 覆盖 |
| `path` | `/mcp` | 路径 |
| `user_header` | `X-U8co-User` | 与 API 的 `U8CO_USER_HEADER` 一致 |
| `allowed_origins` | 空 | 为空时带 `Origin` 头的请求一律 403；浏览器直连时列出允许的来源 |

| `person_proxy` 的键 | 说明 |
| --- | --- |
| `url` | 必填。身份绑定服务地址，规则同 `base_url`（受 `allow_insecure_http` 控制） |
| `token_file` | 必填。服务令牌文件（权限要求同密钥文件），每次调用重读，可在线轮换 |
| `timeout_s` | 可选，1 到 600 秒，缺省同顶层 `timeout_s` |
| `accounts` | 可选，通用读取工具可查账套（1 到 32 个三位账套号）；省略时不提供通用读取工具 |

在 API 信任配置中应为托管用户令牌单独配置信任项（`mgmt_claim`、`accounts_claim`），切勿给机器客户端授予 `mgmt_claim`。
