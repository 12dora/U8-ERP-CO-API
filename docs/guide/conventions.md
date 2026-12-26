---
title: 请求约定
summary: 两个入口、公共参数、JSON 与大小限制、响应裁剪、翻页与增量。
---

本页说明全部接口共用的请求与响应规则。各接口页仅列出其独有内容，不再重复。

## 两个入口 {#entrypoints}

同一套业务路由有两个入口：

| 入口 | 路径 | 认证 | 错误体 |
| --- | --- | --- | --- |
| API 服务（推荐） | `/v1/co/<路由>` | OIDC Bearer JWT，读写分级，见 [认证与令牌](auth.md) | `{"error":{"code","message","retryable","field","hint","detail"}}` |
| 桥（仅限内网、受信任的调用方） | `/u8co/v1/<路由>` | HMAC 签名加来源 IP 白名单，见 [架构](../architecture.md) | `{"ok":false,"code","message","field","hint","detail"}` |

`field`、`hint`、`detail` 可能没有，见 [错误码](errors.md)。例如 `POST /v1/co/vouchers/load` 转发到桥的 `POST /u8co/v1/vouchers/load`。文档里的路径都省略前缀，写成 `vouchers/load`。

两层的请求字段相同，区别只有：

- API 收明文 `password`，加密成 `password_enc` 后转给桥；直接调桥时由调用方加密。
- API 的 `date`、`year` 可省略；桥要求必填。
- API 先以自身模型校验。不合法时返回 400 `bad_request`「请求参数无效：<字段>」，`error.field` 为出错字段的路径，不访问桥；桥上同类错误返回更具体的中文 `message`。
- API 的每个 POST 路由另收查询参数 `fields`、`compact`，用于[裁剪响应](#fields-compact)。
- API 另有令牌权限、账套白名单、只读账套、频率和并发限制。

## 公共参数 {#common-params}

除 `health`、`meta`、`compat/status` 和 `stats/*` 外，每个请求体都带下列字段。

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `acc` | 是 | 三位账套号。须在 API 的账套白名单（`U8CO_ACCOUNTS`）和桥的 `allowedAccounts` 里，否则 403 `account_not_allowed`，不登录 U8。只读账套的写路由 403 `account_read_only`，见 [写入](writes.md#read-only) |
| `year` | API 可省 | 四位年度，即账套库年度（数据库名 `UFDATA_<账套>_<年度>` 里的年度），不一定等于当前会计年度。API 缺省取 `date` 的年份；账套库年度不同时要显式传。桥必填 |
| `operator` | 是 | U8 操作员编码，1 到 20 个字符，不含空白、引号或分号 |
| `password` | 是（仅 API） | U8 操作员口令，1 到 128 个字符。只在本次请求里使用，不保存，不写审计 |
| `password_enc` | 是（仅桥） | 加密后的口令，见 [架构](../architecture.md) |
| `date` | API 可省 | 登录日期 `yyyy-MM-dd`。API 缺省为 `U8CO_TIMEZONE`（缺省 `+08:00`）的今天。总账的会计年度取这个日期的年份。桥必填 |
| `dry_run` | 否 | 仅写路由。`true` 为预演，见 [写入](writes.md#dry-run) |

- 顶层出现未知字段是 400（桥上 `message` 为「含未知字段」）。读路由带 `dry_run` 同样是 400。
- 单据主键 `id` 是 1 到 2147483647 的整数。
- `date` 和各接口的查询日期最晚 `9999-12-30`。
- 每次请求均使用该操作员登录 U8，按其在 U8 中的权限判定是否允许执行，见 [U8 权限](permissions.md)。桥和 API 不保存操作员和口令。
- 写路由可带请求头 `Idempotency-Key`，见 [写入](writes.md#idempotency)。

## 请求与响应 {#json}

- 请求和响应都是 UTF-8 JSON。
- 桥的请求体上限 64 KiB，成功响应最多 8 MiB，错误响应最多 64 KiB。
- 成功响应在桥上都带 `"ok": true`，API 原样返回。
- 响应超过 8 MiB 时，API 按无法解析的成功响应处理，返回 504 `outcome_unknown`。

## 响应裁剪 {#fields-compact}

仅 API。每个 `/v1/co/*` 的 POST 路由都收两个查询参数，用来减小响应体。

| 参数 | 说明 |
| --- | --- |
| `fields` | 逗号分隔的键名，最多 100 个，每个是 `[A-Za-z0-9_]+`，可带前缀 `head.`、`lines.`、`items.`、`fields.`、`docs.head.`、`docs.lines.`。不分大小写 |
| `compact` | 布尔，缺省 `false`。`true` 时去掉值为 `null`、空串（去掉空白后）、`[]`、`{}` 的键；`0` 和 `false` 保留 |

示例：`POST /v1/co/vouchers/list?fields=id,code,cus_code,doc_date&compact=true`

规则：

- 两者只作用在自由形态的容器上：`head`（对象）、`lines`（对象数组）、`items`（对象数组）、`fields`（`archives/get` 的对象）、预演响应的 `docs[].head`、`docs[].lines`。信封上的键（`ok`、`type`、`id`、`code`、`next`、`watermark` 等）永远不删。
- 不带前缀的名字作用于所有容器；带前缀的只作用于对应容器（`head.` 只管顶层 `head`，`docs.head.` 只管预演的 `docs[].head`）。例：`fields=head.ccuscode,lines.cinvcode,lines.iquantity`。
- 容器没有适用的名字时原样保留：`fields=lines.cinvcode` 只裁 `lines`，`head` 不动。
- 有适用的名字但一个都不在容器里时：对象容器变成 `{}`；数组容器每行变成 `{}`，行数不变。容器不会被删掉。
- `fields` 语法无效（超过 100 项、名称含非法字符、前缀无法识别）：返回 400 `bad_request`，`field` 为 `fields`。
- 先裁剪，再按响应模型校验，必填的信封字段不受影响。
- `vouchers/close`、`arap/writeoff`、`arap/writeoff/cancel`、`arap/voucher`、`ia/estimate_cost` 的响应是固定结构：带 `fields` 是 400「该接口不支持 fields」（`field` 为 `fields`），带 `compact=true` 是 400「该接口不支持 compact」（`field` 为 `compact`）。这些路由的预演响应可以裁剪。
- `vouchers/load_many`、`archives/get_many` 只裁每一项的顶层键。
- 字段权限遮蔽的字段在 `masked_fields` 里保留，见 [U8 权限](permissions.md#field-permission)。

## 单据类型 {#types}

单据接口用请求体的 `type` 指明单据类型。各类型支持哪些操作见[支持总览](matrix.md)，通用规则见 [单据通用规则](vouchers.md)。

- `type` 不在支持的类型里是 400「单据类型无效」。
- 共 49 种可读取类型。
- 修改时的行主键是 `line_id`，生单时来源行的行主键是 `source_line_id`；每个类型的行主键列写在它的接口页上。
- 读取方式分两种：经 U8 业务组件读取，或直接查表（SQL）。后者在接口页上注明。
- 标为「生单」的类型只能经 `vouchers/generate` 参照来源新增，`vouchers/create` 是 400。
- `ia_adjust`、`inventory_price_adjust` 只读，写路由一律 400。

## 翻页与增量 {#paging}

列表类接口都按主键翻页：`after` 填上一页的 `next`。最后一页：经 API（`/v1/co/…`）响应里没有 `next` 键（API 丢弃 null，`reports/uap/*` 例外，保留 `next: null`）；直连桥（`/u8co/v1/…`）是 `"next": null`。接口页示例里的 `"next": null` 表示最后一页，用 `next` 是否为空判断，不要依赖键是否存在。

增量同步：

1. 一轮从缺省 `after` 开始，按 `next` 读到没有下一页。
2. 保存第一页的 `watermark`，作为下一轮的 `changed_since`。
3. `watermark` 在查询前取，是数据库的 `MIN_ACTIVE_ROWVERSION() - 1`，十进制字符串。

`watermark` 和 `ufts` 均为十进制字符串。下一轮原样传回第一页的 `watermark`，不要转换为十六进制或浮点数。

- 表体有 rowversion 的类型按表头、表体两者较大的算，下游只回写了表体也能看到。
- 生产订单另算计划日期表（`mom_morder`）和子件用料表（`mom_moallocate`）：只改开工、完工日期或只回写子件已领数量也能看到。
- `keys_only` 的整轮主键集合可以用来发现被删的单据。
- 档案的 `changed_since` 用法相同；人员按两张人员表中较大的 `ufts`。
- [现存量](../ref/stock/current.md#changes)、[货位流水](../ref/stock/position-moves.md#changes)的 `changed_since` 用法相同；删掉的行不出现在增量结果里。

## OpenAPI 文档 {#openapi}

`GET /v1/openapi.json`（仅 API）：OpenAPI 3.1，只含 `/v1/co/*`。

- 任意已认证调用方都能读，不要求读写权限。
- 每条路径带 Bearer 安全要求，说明末尾写明所需权限，`password` 标为 writeOnly，每个操作带扩展字段 `x-u8co-access`，见 [认证与令牌](auth.md#access-levels)。
- `/docs`、`/redoc`、`/openapi.json` 都是 404。

不启动服务也能导出同一份文档：

```bash
cd api && uv run python -m u8co_api.openapi_export --out openapi.json
```

导出在内存里建应用（空信任项、空桥地址，不取 JWKS、不连桥），输出与 `/v1/openapi.json` 相同，只有两处不同：说明里的账套一行换成「以部署配置为准」（`--accounts 801,802` 可写入具体账套），`servers` 是占位地址 `https://u8co.example.com`；另补顶层 `tags` 的中文分组说明。输出按键排序，重复导出逐字节相同。

<details markdown="1"><summary>U8 实现</summary>

- 各类型使用的 U8 登录子系统：

  | 范围 | 子系统 |
  | --- | --- |
  | 销售和质量单据 | `SA` |
  | 库存单据 | `ST` |
  | 采购单据 | `PU` |
  | 收款单、客户退款、应收单 | `AR` |
  | 付款单、供应商退款、应付单 | `AP` |
  | 生产订单 | 读取和关闭 `SA`；审核、新增、修改、删除 `MO` |
  | 物料清单 | 读取和列表 `SA`；审核、新增、修改、删除 `BO` |
  | 总账（不带类型的路由） | `GL` |
  | 档案（不带类型的路由） | `AS` |
  | 列表、现存量、`login-check`、不带 `type` 的待办 | `SA` |

  个别写入另用 `QM`、`AR`、`AP`，在各接口页注明。
- 路由名单每层只有一份：桥是写闸门的写路由表，API 是权限表里的写动作（`api/u8co_api/co_access.py` 的 `ACCESS`，没登记的路由按写处理），MCP 是 `routes.json` 里 `access` 为 `write` 的路由，客户端是 `WRITE_ROUTES`。
- 文档站点的构建见 [测试](../testing.md#docs-site)。

</details>
