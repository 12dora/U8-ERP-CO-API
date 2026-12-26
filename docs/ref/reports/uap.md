---
title: U8 自带报表
summary: 使用 U8 自身的报表组件运行登记在报表库中的通用报表，覆盖专用报表之外的长尾。
---

通用报表接口运行 U8 自带的报表，结果与 U8 客户端一致。流程是三步：`catalog` 找报表，`describe` 查过滤项和列，`run` 取数。

这组接口只供低频、临时查询。每次运行都在 U8 登录上排队并整表生成结果。常用报表请用专用的 `reports/*` 接口（通用约定见[报表通用参数](overview.md)）。

桥配置 `uapReports.enabled` 为 `true` 时才开放，未启用返回 403 `feature_disabled`（见[配置](../../configuration.md)）。三条路由均为读接口。

## 通用规则 {#common}

| 项 | 规则 |
| --- | --- |
| 指定报表 | `report` 可写报表标识（目录的 `id`）、菜单编码（`menu`）或功能权限前缀（如 `SA040405`），按此顺序查找 |
| 可运行 | 只有带 COM 报表组件（`class_name`）且有过滤定义的报表可运行（目录的 `runnable`）。其余回 422 `report_not_runnable`，`detail.data_source_type` 给出数据源类型（如 `SQL`、`StoreProc`） |
| 过滤项 | 见下表 |
| 视图 | `view` 缺省为操作员在 U8 里选过的有权视图，没有时取第一个有权视图。`describe` 的 `views` 只列有权的视图 |
| 列 | `describe` 的 `columns` 是视图列字典。`run` 的列以实际结果表为准，`name` 是 U8 结果表列名，`type` 为 `string`、`number`、`date`、`datetime`、`bool`、`binary` |
| 功能权限 | 查询功能号 = 功能权限前缀 + `_01`，即目录、说明、响应里的 `function_id`。另要求视图功能号（前缀 + 视图序号）。账套主管放行，U8 标为不受控的报表不查。报表没有登记前缀时只有账套主管可运行。缺少时 403 `no_permission`，消息给出功能号 |
| 数据权限 | 由报表组件按登录的操作员自行过滤，接口不另加条件 |
| 字段权限 | 视图里对操作员不可见的列从 `describe` 与 `run` 的 `columns`（及 `rows`）中移除，列名列在 `masked_fields` |
| 只读账套 | 只开放 `uapReports.readonlyVerifiedFamilies` 里的报表组件，其他回 403 `report_not_verified`。目录的 `readonly_verified` 标出可运行的报表。详见[只读账套](../../guide/writes.md#read-only) |
| 翻页 | 按行序键集翻页，`limit` 1 到 1000，缺省 200；一页超过约 6 MB 时提前截断并给 `next`。`total` 是结果总行数，`next` 不透明。翻页可以只带 `after` |
| 结果缓存 | 同一账套、年度、操作员、报表、视图和条件在 `uapReports.cacheMinutes`（缺省 10 分钟）内重复运行时复用结果，`cache_hit` 为 `true`，`expires_at`（UTC）为失效时刻 |
| 护栏 | 同一调用方在同一账套上同时仅允许执行一个请求（含翻页）。报表组件每分钟最多运行 `uapReports.ratePerMinute`（缺省 6）次，缓存命中和翻页不计 |
| 超时 | 一次运行超过 `uapReports.timeBudgetSeconds`（缺省 60 秒）时丢弃结果，504 `report_timeout`，请缩小过滤范围 |

过滤项（`describe` 的 `filters`）：

| `type` | 传值 |
| --- | --- |
| `date` | 日期字符串 |
| `period` | `yyyyMM` 或 `yyyy-MM`，也可传可选值里的月份；不受可选值限制 |
| `enum` | 取 `options` 里的值，不在其中 400 `bad_filter` |
| `ref`、`number`、`text`、`bool` | 字符串、数字或布尔值 |

- `range` 为 `true` 的项传 `[起, 止]`，不限的一端写空串，只传一个值时为起点。`multi` 为 `true` 的项可传数组。
- `required` 的项缺少时 400 `missing_filter`，`detail` 给 `name`、`caption`。
- 没给的项用过滤定义里的缺省值（`default`），没有则为空，与 U8 引擎一致。U8 的「空日期」（1899-12-30、1899-12-01）不算缺省值。
- `filters` 的形状错误由接口返回 400 `bad_request`（`field` 为 `filters`）。项是否存在、是否必填、取值是否有效由 U8 报表定义判断。

## 报表目录 {#uap-catalog}

列出当前账套里的 U8 报表。

```op
POST reports/uap/catalog
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `items[].id` | 报表标识 |
| `items[].menu` | 菜单编码 |
| `items[].sub` | 子系统标识 |
| `items[].name` | 报表名称 |
| `items[].class_name` | U8 报表组件名 |
| `items[].has_class` | 是否有报表组件 |
| `items[].runnable` | 能否通过接口运行 |
| `items[].function_id` | 运行所需的查询功能权限号，不能确定时为 null |
| `items[].readonly_verified` | 能否在只读账套上运行 |
| `next` | 下一页的 `after`，最后一页为 null |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "sub": "SA", "q": "发货", "limit": 50}
```

```json 响应
{"ok": true, "items": [{"id": "SA[__]0000-demo-001", "menu": "SA040405", "sub": "SA", "name": "发货单开票收款勾对表",
  "class_name": "DemoReport.Cls", "has_class": true, "runnable": true, "function_id": "SA040405_01", "readonly_verified": true}],
 "next": null}
```

- 用 `q` 按名称、菜单编码或标识查找，用 `sub` 限定子系统。
- 目录只用于查找。`runnable` 为 `false` 的报表不能通过接口运行。

## 报表说明 {#uap-describe}

给出一张报表的过滤项、视图和列。

```op
POST reports/uap/describe
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `report` | 报表信息，键同目录项 |
| `filters[].name` | 过滤项名，运行时用作 `filters` 的键 |
| `filters[].caption` | 显示名称 |
| `filters[].type` | `date`、`enum`、`period`、`ref`、`text`、`number` 或 `bool` |
| `filters[].ref_type` | U8 参照类型 |
| `filters[].range` | 是否按区间 `[起, 止]` 传值 |
| `filters[].required` | 是否必填 |
| `filters[].default` | 缺省值 |
| `filters[].multi` | 是否可多选 |
| `filters[].options` | 可选值 `{value, label}`，没有固定可选值时为 null |
| `views[]` | 有权的视图：`id`、`name`、`default`（是否默认视图） |
| `columns[]` | 所选视图的列：`name`（U8 结果表列名）、`caption`（显示名称）、`type` |
| `masked_fields` | 因字段权限移除的列名（有时才出现） |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "report": "SA040405"}
```

```json 响应
{"ok": true, "report": {"id": "SA[__]0000-demo-001", "menu": "SA040405", "function_id": "SA040405_01"},
 "filters": [{"name": "发货日期", "caption": "发货日期", "type": "date", "range": true, "required": true, "multi": false}],
 "views": [{"id": "v1", "name": "缺省视图", "default": true}],
 "columns": [{"name": "cDLCode", "caption": "发货单号", "type": "string"}]}
```

- `view` 只影响 `columns`，缺省为报表的默认视图。
- 没有这张报表 404 `report_not_found`，缺少查询功能权限 403 `no_permission`。

**权限**：功能权限同[通用规则](#common)。

## 运行报表 {#uap-run}

使用 U8 自身的报表组件运行一张报表，分页返回结果。

```op
POST reports/uap/run
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `report` | 报表信息，键同目录项 |
| `view` | 本次使用的视图 |
| `columns[]` | `name`（U8 结果表列名）、`caption`、`type` |
| `rows` | 结果行，每行按 `columns` 的顺序排列。日期 `yyyy-MM-dd`，日期时间 `yyyy-MM-ddTHH:mm:ss`，金额和数量为数字 |
| `total` | 结果总行数 |
| `next` | 下一页的 `after`，最后一页为 null |
| `cache_hit` | 是否复用了上一次运行的结果 |
| `expires_at` | 结果失效时间（UTC） |
| `readonly_check` | 只在 `verify_readonly` 时给出：运行前后的三项计数、`ok`，以及更新计数有变化的表名 `changed_tables`（最多 20 个） |
| `timing` | 耗时（毫秒）：`login_wait_ms`（排队与登录）、`getsql_ms`（组件取数）、`read_ms`（读本页） |
| `where` | U8 生成的查询条件，只在桥开启调试时给出 |
| `masked_fields` | 因字段权限移除的列名（有时才出现） |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "report": "SA040405",
 "filters": {"发货日期": ["2026-08-01", "2026-08-31"], "客户": ["C900001"]}, "limit": 100}
```

```json 响应
{"ok": true, "report": {"id": "SA[__]0000-demo-001", "menu": "SA040405"}, "view": "v1",
 "columns": [{"name": "cDLCode", "caption": "发货单号", "type": "string"}, {"name": "iQuantity", "caption": "数量", "type": "number"}],
 "rows": [["0000000123", 10]], "total": 1, "next": null, "cache_hit": false, "expires_at": "2026-09-27T08:10:00Z",
 "timing": {"login_wait_ms": 120, "getsql_ms": 340, "read_ms": 15}}
```

- 翻页时 `report`、`view`、`filters` 须与第一页一致（`verify_readonly` 除外），否则 400 `cursor_mismatch`。结果已失效时 400 `cursor_expired`，不带 `after` 重新运行。
- 许可点数已满时 503 `u8_license_full`，超过频率上限时 429 `rate_limited`（`detail.retry_after_seconds` 为建议等待秒数），都按 `Retry-After` 重试。
- 组件报错或取消时 502 `report_failed`，消息为 U8 的原文（去除连接信息）。
- `verify_readonly` 只限桥的测试账套，每次都重新运行组件，不走缓存。
- 读桥超时不低于 150 秒（`U8CO_BRIDGE_TIMEOUT` 更大时取它）。API 前的反向代理对这条路径的读超时须相应放长。

**权限**：功能权限同[通用规则](#common)。数据权限由报表组件按操作员过滤。

## 命令行与 MCP {#cli-mcp}

命令行直接访问桥，地址和密钥配置同其他命令。完整参数见[命令行](../../guide/cli.md)。

```bash
python3 -m co.client.u8co_client report-uap run --acc 801 --year 2026 --operator op001 --date 2026-09-27 \
  --report SA040405 --filter 发货日期=2026-08-01..2026-08-31 --filter 客户=C900001,C900002 --all-pages --format csv
```

| 参数 | 说明 |
| --- | --- |
| `--filter 名=值` | 可重复。`名=起..止` 为区间（任一端可空），`名=a,b` 为多选 |
| `--all-pages` | 按 `next` 读完所有页后一起输出。没给 `--limit` 时每页 1000 行，遇到 429 按建议的秒数等待后继续 |
| `--format` | `json`（缺省）或 `csv`（表头为 U8 列名）。`csv` 且存在下一页时，在标准错误给出 `--after` |

Python 客户端方法：`report_uap_catalog`、`report_uap_describe`、`report_uap_run`、`report_uap_run_all`。

MCP 工具 `u8_report_uap`：参数 `action`（`catalog`、`describe`、`run`）加上各接口的字段，`run` 缺省每页 50 行。见 [MCP 服务](../../mcp.md)。

## 错误码 {#errors}

| 状态 | 码 | 含义 |
| --- | --- | --- |
| 400 | `missing_filter` | 缺必填过滤项，`detail` 给出缺少的项 |
| 400 | `bad_filter` | 过滤项或取值无效 |
| 400 | `cursor_mismatch`、`cursor_expired` | 翻页条件改变、结果已失效 |
| 403 | `no_permission` | 缺功能权限，消息给出功能号 |
| 403 | `feature_disabled` | 接口未启用 |
| 403 | `report_not_verified` | 只读账套不开放该报表 |
| 404 | `report_not_found` | 没有这张报表 |
| 422 | `report_not_runnable` | 该报表不能通过接口运行 |
| 429 | `rate_limited` | 超过每分钟运行次数，带 `Retry-After` |
| 503 | `u8_license_full` | 许可点数已满，带 `Retry-After` |
| 503 | `unavailable` | 没有收到桥的结果，可以重试 |
| 502 | `report_failed` | U8 报表组件报错 |
| 504 | `report_timeout` | 超过时间预算，缩小过滤范围后重试 |

完整错误码见[错误码](../../guide/errors.md)。

<details markdown="1"><summary>U8 实现</summary>

- 报表登记在 UFMeta 的 `UAP_Report`。组件为 COM 报表组件，数据源不是临时表的报表、.NET 组件不可运行。
- 登录子系统：`catalog`、`describe` 用 SA。`run` 在报表自身的子系统（`UAP_Report.SubID`）上运行组件：
  - 报表标识形如 `SA[__]…` 时按前缀登录。
  - 没有这种前缀或属于稀缺产品包时先用 SA 登录，再按 `SubID` 另开一次登录、用完即关。
- 稀缺产品包（`uapReports.scarcePacks`，缺省 `HK`，即成本管理 CA）只在运行组件时登录、用完即注销。翻页和缓存命中只读桥的结果表，用 SA 登录，不占该产品包。
- 功能权限前缀按视图、再按报表取自 UFMeta 的 `UAP_ReportView_AuthId`，没有时取账套库 `Rpt_GlbDef_Base`。
- 字段权限用 U8 的字段权限组件取视图对操作员不可见的列。
- 视图序号为 77 时，持有前缀 + `01` 也算有视图权限（同 U8 的视图权限检查）。
- `verify_readonly` 返回运行前后账套库的版本号、索引更新计数和用户表总数三项值，用于核对运行不改动账套库。
- 组件结果复制到桥自身的 tempdb 表，按行序键集翻页。组件结果表有标识列时按它排序复制，否则行序是组件结果表的扫描顺序。组件生成的临时表在复制后立即删除。
- 多页结果的最后一页送出、到期或桥重启后，桥删除自身的结果表。单页即可读完的结果保留至到期。
- 翻页游标校验：`report`、`view`、`filters` 与第一页比较，`verify_readonly` 不参与比较。
- 期间过滤项统一成 `yyyyMM` 交给 U8；多选项用逗号连起来交给 U8。`uapReports.debugWhere` 为 `true` 时响应带 `where`。
- 审计行另记 `report`、`rows`、`cache_hit`；过滤条件和结果数据不记录。

</details>
