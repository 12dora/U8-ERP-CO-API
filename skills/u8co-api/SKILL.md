---
name: u8co-api
description: 为用户编写调用 U8 CO API（用友 U8+ 的 HTTP 接口，/v1/co/*，项目 U8-ERP-CO-API）的程序时使用：读写单据、总账凭证和基础档案，审核与参照生单，处理写入结果未知与重试，接收单据事件推送，或在没有 U8 时用模拟桥开发。
---

# 用 U8 CO API 写集成程序

所编写的程序将修改用户 U8 中的业务数据。用户可能不熟悉 U8：U8 的事实应从接口读取，未能读取的信息向用户确认，不要凭常识补全。

接口只走 API 服务：`POST https://<地址>/v1/co/<路由>`，带 `Authorization: Bearer <密钥>`，JSON 正文。不要让程序直接调桥（`/u8co/v1/`），那一层要自己做签名和口令加密。

## 先读示例代码，在它上面改

- Python（只用标准库）：[references/u8co_example.py](references/u8co_example.py)
- C#（.NET 8）：[references/csharp/](references/csharp/U8CoExample.csproj)

两者都是「预演 → 用户确认 → 带键写一次 → 应答丢失时查结果 → 读回核对」，另有推送验签。**写程序前先读对应语言的那一份，以它为底本**：应答的结构、错误分类和恢复步骤都已写对，从头另写容易漏掉。换成别的语言时照它的流程翻译。

- 示例写的是一张销售订单，流程适用于普通单据（`vouchers/create`、`vouchers/generate` 等）；换单据时改类型、查重条件和核对的字段。总账凭证、档案和自动核销见[下文](#others)。
- **无法判断即停止**：保留状态文件，将接口应答和需在 U8 中核对的内容告知用户。不要添加自动补救分支，不要由程序删除或改写状态文件；须由人工确认 U8 中无该单据后方可删除。
- 结果不明确的写入，仅在同一次运行内用原键原文重发一次；程序重新启动后仅查结果，不再发送。预演应答不明确时同样停止。
- 一个订单文件对应一个状态文件，运行期间独占。修改后的订单另存为新文件名；同一张订单不要更换文件名或复制到其他位置再次执行。

### 无人值守 {#unattended}

- 每张订单单独处理：先预演，退出码 0 才 `--commit`。退出码 4 表示当天该客户已有订单，留给人确认，不要自动继续。
- 单张停止（退出码 1、3）不影响下一张；将订单文件名、退出码和错误信息汇总发送至用户可见渠道（向用户确认邮件或消息），仅写日志或报告文件不算通知。退出码 3 在 `--commit` 时表示订单已保存、核对未完成或存在差异，不能当作失败重下；预演时表示预演不完整，不能写入。
- 状态文件的 `stage` 是 `sending` 或 `saved` 的（上一轮发送过）直接 `--commit`，不要重新预演。每次都先过示例的 `check_state`，`saved` 的也一样：换了账套，同一个 `id` 是别的单据。
- 退出码 0 的订单文件和它的状态文件一起移到完成目录：留在原处每晚都会再核对，之后有人在 U8 里改了单据就会误报。其余的留在原处，不要移动或改名。
- 停在 `sending` 的当晚隔几十分钟再运行一两次，仅查询结果。等到次日晚间，成功记录已满 24 小时无法查得，仅能由人工核对。
- 用户没有明确同意过「预演通过就写」之前，只做预演。

## 开始前向用户要

| 项 | 程序里的来源（本技能约定的环境变量） |
| --- | --- |
| API 地址，如 `https://u8co.example.com` | `U8CO_URL` |
| 调用方密钥或 OIDC 访问令牌，写入要有写权限 | `U8CO_TOKEN_FILE`（存密钥的文件路径）或 `U8CO_TOKEN`（密钥本身） |
| 账套号（三位数字），并确认是否为测试账套 | `U8CO_ACC` |
| U8 操作员编码和口令 | `U8CO_OPERATOR`、`U8CO_PASSWORD_FILE`（文件路径）或 `U8CO_PASSWORD` |

- 没给的项就问，不要编造、猜测或沿用示例值，猜错会写到别的账套。
- 密钥和口令不写进代码、仓库、日志和命令行参数，泄露后等于交出 U8 账号；`.env`、密钥文件和程序的状态文件（`*.state.json`，含订单内容）加进 `.gitignore`。
- **先在测试账套上做。** 用户明确说了可以写正式账套之后才写，写错的正式单据要人工冲销。`GET /v1/co/meta/accounts` 给出账套名称和是否只读，念给用户确认；接口不标明哪个是测试账套。
- 跨主机使用 `https`；不跟随重定向（避免将口令发往其他地址）；客户端超时大于 90 秒（普通请求在服务端的缺省等待上限）；存货核算和期末操作可能耗时十余分钟，超时单独设置，缺省上限 1000 秒。

## 读取顺序

1. `GET /v1/co/health`：确认连通；带 `simulated: true` 表示模拟桥。
2. `POST /v1/co/login-check`：操作员能登录。失败就停下问用户，不要换口令反复试。
3. `GET /v1/co/meta`：每种单据能做什么、可写字段（`kinds[].writable`）、字段对应哪种档案（`field_refs`）、预演模式。
4. `POST /v1/co/meta/fields`：本账套单据模板的中文名、必填和枚举值；各账套不同，不要写死在程序里。
5. 读数据：`vouchers/search`、`vouchers/list`、`vouchers/load`、`vouchers/load_many`、`archives/list`、`archives/get`、`gl/vouchers/load`。

字段名是 U8 的列名（如 `ccuscode`），不要自己翻译成英文驼峰名。

## 写的顺序

下面是普通单据的顺序，完整例子见 [references/writes.md](references/writes.md)。每一步都不能省：

1. **名称换编码**：`archives/resolve`。`status: "exact"` 并且 `match.match` 与用户给的是同一种值才直接用：给的是名称要求 `name`，给的是编码要求 `code`。编码先于名称匹配，名称恰好等于别家编码时也是 `exact`。命中简称、助记码，以及 `partial`、`ambiguous` 把 `candidates` 给用户选，`none` 问用户，猜一个会开错客户。
2. **字段清单**：按 `meta/fields` 的 `required` 补齐；缺的值问用户。
3. **查重**：`vouchers/search` 查询是否已有相同单据，接口不自动判重。存在 `next` 则继续翻页，未读完不能判定「无」；预演后新增的单据须停止并向用户确认。
4. **预演**：相同正文加 `dry_run: true`，不带 `Idempotency-Key`（携带将返回 400）。`mode: "rollback"` 表示在 U8 中实际执行后回滚；`validate` 未执行 U8 保存检查，正式写入仍可能被拒。
5. **向用户展示**预演的 `docs`（客户、存货、数量、金额），确认后再写入。
6. **正式写入**：请求头带 `Idempotency-Key`。每次新写入一个新的随机值；键和正文在发送前存盘，程序中断后还能用原键接着处理。
7. **读回核对**：先把 `id` 和单号告诉用户，再用 `id` 调 `vouchers/load`，逐项比对；应答带 `ids` 或 `docs`（如生单按仓库拆成多张）时每一张都要读回，`id` 只是第一张。读回失败时单据已经保存，不要重写。应答里的 `parity_warnings` 给用户看。审核、生单等后续写入各自再走一遍预演和新键。

审核用 `vouchers/verify`（支持预演；`sale-orders/verify`、`dispatches/verify` 不支持）。

### 不是普通单据时 {#others}

预演、确认、幂等键和「结果未知」的规则相同，标识和读回的路由不同：

| 写入 | 成功后的标识 | 读回 |
| --- | --- | --- |
| 总账凭证 `gl/vouchers/create` 等 | `period`、`sign`、`no`，没有 `id`；会计年度取 `date` 的年份 | `gl/vouchers/load` |
| 档案 `archives/create`、`archives/update` | `archive`、`code` | `archives/get` |
| 自动核销 `arap/writeoff/auto` | `batches`、`total` | 核对每批的 `items` |

- 预演的 `mode` 是 `validate` 时可能无 `docs`：向用户展示 `detail`（总账凭证在 `detail.voucher`），并说明尚未执行 U8 保存检查。
- `arap/writeoff/auto` 的预演是计划：给用户看 `plan`、`total` 和 `skipped`。
- **可能只完成一部分的操作**，出错时（4xx 也一样）保留 `detail`，不要整体重发。例如 `gl/vouchers/copy`：明确拒绝（4xx）且 `detail.created` 完整时才能算出还缺几份；结果未知时先核对，见 [errors-and-retry.md](references/errors-and-retry.md#partial)。用到哪个操作，先读它的接口页。

## 出错怎么办

只按 `error.code`、`error.retryable`、`error.field` 判断，不解析 `message`。细节见 [references/errors-and-retry.md](references/errors-and-retry.md)。

| 看到 | 程序做什么 |
| --- | --- |
| 504 `outcome_unknown`、502 `internal` / `bad_response`、500、超时、连接中断 | **写入可能已经生效。不要换键重发，也不要当失败处理。** 用原键调 `idempotency/get` 查第一次的结果；查不清楚就停下，请用户在 U8 里核对。预演遇到这些也一样，它没有键可查，直接停下 |
| `retryable: true`（429、部分 503） | 没有执行。按 `Retry-After` 等待，再查一次重，用原键原文重发。整段（请求加等待）有一个总时限，示例是 4 分钟；要等更久的（冻结、时段、限额）停下，告诉用户何时再试 |
| 4xx 但正文不是本接口的错误体 | 代理或网关的页面，按「可能已经生效」处理 |
| 400 | 按 `field` 改请求；改了内容就换新键 |
| 401、403、422 `login_failed` | 停下告诉用户缺什么权限或配置，不要换账号或绕过 |
| 404 `not_found` | 类型、id 或编码无效 |
| 409 | 业务状态不允许。读取现状，将 `message` 原样呈现给用户，不要原样重发，不要为通过校验而修改数据 |
| 502 `u8_fields_ignored` | 档案已保存但部分列没写进去；不要重发新增 |
| 501 `not_simulated` | 只有模拟桥返回：它不支持这个功能 |

## year 与 date

- `date` 是 U8 登录日期，缺省今天；总账的会计年度取它的年份。写单据时给成单据日期的同一个月，否则可能 409 `cross_month`。
- 同一件事的每个请求（查名称、查重、预演、写入、查结果、读回）都带同样的 `date` 和 `year`，否则跨年度后会读到另一个年度库。
- `year` 是账套库年度（库名 `UFDATA_<账套>_<年度>`），缺省取 `date` 的年份，跨年度时两者可能不同；从 `meta/accounts` 看有哪些年度，不确定就问用户。

## 读到的数据

- HTTP 200 不代表数据完整：没有字段权限的值是 `null`，字段名列在 `masked_fields`。不要把它当作空值或 0 参与计算、回写。
- `vouchers/load` 的值是字符串，空值的键不出现；金额用定点小数处理，不用浮点。
- `watermark`、`ufts` 是十进制字符串，原样传回。
- 列表按 `next` 翻页。
- 不要给 `health`、`meta`、`meta/accounts` 传 `acc`、`password`。

## 事件

要在单据变化时得到通知，用单据事件服务的 HTTP 推送，不要自己高频轮询。见 [references/events.md](references/events.md)。

## 没有 U8 时

克隆项目仓库运行 `./dev.sh run`（Windows 用 `dev.ps1`，需要 uv），启动 API（`http://127.0.0.1:8080`）和模拟桥，输出里给出密钥。账套 `801`（有示例单据）、`802`，操作员 `op001`，口令 `demo`。

- 能用：销售订单、发货单、销售发票、采购订单、采购入库单和总账凭证的常用读写，参照生单链，部分档案读取，预演、幂等键、`idempotency/get`。
- 不能用：`archives/resolve`、`meta/fields` 等返回 501（用 `archives/list` 代替名称查找；没有销售类型档案，`cstcode` 不填）；不算金额、成本和库存，不查权限、期间、审批和账套选项。
- 应答丢失要实测：在程序和 API 之间放一个本机转发脚本，让第一次写请求执行完但应答不回给程序，确认程序查到了结果、模拟桥里只多一张单据。正常跑通不能说明这一段是对的。让要写的那一张单据本身走转发脚本，不要为了测试另外多写一张。
- **模拟桥上通过不代表 U8 上可行**，交付前仍须在测试账套上验证。范围见 <https://12dora.github.io/U8-ERP-CO-API/development.md#simbridge>。

## 完整参考文档

本技能只讲做法。字段、路由、错误码以下面这些为准，用到哪个单据读哪一页：

- 页面索引 <https://12dora.github.io/U8-ERP-CO-API/llms.txt>；每页有 Markdown 原文，如 <https://12dora.github.io/U8-ERP-CO-API/ref/sales/sale-order.md>。仓库里是 `docs/`。
- 机器可读的接口清单 <https://12dora.github.io/U8-ERP-CO-API/catalog.json>。
- OpenAPI：用户部署上的 `GET /v1/openapi.json`（带认证）最准；离线版 <https://12dora.github.io/U8-ERP-CO-API/openapi.json>。
- 用户账套的实际字段：`GET /v1/co/meta`、`POST /v1/co/meta/fields`。
- 每种单据支持哪些操作 <https://12dora.github.io/U8-ERP-CO-API/guide/matrix.md>、预演模式 <https://12dora.github.io/U8-ERP-CO-API/guide/writes.md#dry-run-routes>、已知限制 <https://12dora.github.io/U8-ERP-CO-API/limitations.md>。

部署版本可能落后于文档；接口说没有的字段或路由，以接口为准。
