---
title: 调用统计
summary: 按小时汇总的接口调用次数、错误和耗时，用来决定哪些接口要优化、哪些通用报表要改做专用接口。
---

仅 API。API 服务把每个 `/v1/co/*` 请求按小时汇总进本地 SQLite 库（`U8CO_STATS_DB`，见 [配置参考](../../configuration.md)「调用统计」）。不设库路径时停用。

- 只有计数和耗时，不记过滤条件、请求体、响应内容、操作员和终端用户。
- `/healthz`、`/v1/openapi.json` 不计。
- 两条路由都是 GET，不带账套和口令，不访问桥；计入调用方的频率限制。

权限：只给信任项写了 `stats: true` 且令牌有读或写权限的调用方（否则 403 `forbidden`），能看到全部调用方和账套的计数，见 [认证与令牌](../../guide/auth.md#access-levels)。未启用统计返回 404 `stats_not_configured`，统计库读不出返回 503 `unavailable`。

## 用量 {#usage}

按时间范围合并小时汇总，按接口、报表、调用方或账套分组。

```op
GET stats/usage
```

查询参数：

| 参数 | 缺省 | 说明 |
| --- | --- | --- |
| `from`、`to` | 最近 7 天（含当天） | UTC，`yyyy-MM-dd` 或 `yyyy-MM-ddTHH`，首尾都含 |
| `group_by` | `endpoint` | `endpoint`、`report`、`caller`、`account`。按 `report` 分组时只统计带报表 id 的调用 |
| `endpoint` | 无 | 只看一个接口，如 `co:vouchers/load` |
| `report` | 无 | 只看一张通用报表 |

```http 请求
GET /v1/co/stats/usage?group_by=endpoint&from=2026-09-21
```

```json 响应
{
  "ok": true,
  "from": "2026-09-21T00",
  "to": "2026-09-27T10",
  "group_by": "endpoint",
  "items": [
    {"key": "co:vouchers/load", "count": 120, "errors_4xx": 2, "errors_5xx": 0, "p50_ms": 250, "p95_ms": 1000,
     "p99_ms": 2000, "avg_ms": 310.5, "max_ms": 1840, "rows": 0, "bytes": 912345, "cache_hits": 0,
     "bridge_timing": null}
  ],
  "total": {"count": 120, "errors_4xx": 2, "errors_5xx": 0, "p50_ms": 250, "p95_ms": 1000, "p99_ms": 2000,
            "avg_ms": 310.5, "max_ms": 1840, "rows": 0, "bytes": 912345, "cache_hits": 0, "bridge_timing": null},
  "writer": {"state": "ok", "last_flush": "2026-09-27T10:30:00Z", "last_error": null, "pending_keys": 0, "dropped": 0}
}
```

响应：`ok`、`from`、`to`（实际的起止小时）、`group_by`、`items`（按调用次数从多到少）、`total`（`items` 合计）、`writer`（见[写入状态](#writer)）。`items` 每项：

| 字段 | 说明 |
| --- | --- |
| `key` | 分组值；没有时为 `null` |
| `count`、`errors_4xx`、`errors_5xx` | 次数 |
| `p50_ms`、`p95_ms`、`p99_ms` | 百分位所在分档的上界；落在最后一档时给最大耗时；没有调用为 `null` |
| `avg_ms`、`max_ms` | 平均、最大耗时 |
| `rows`、`bytes`、`cache_hits` | 返回行数（报表接口）、响应字节、缓存命中次数 |
| `bridge_timing` | `calls`、`avg_login_wait_ms`、`avg_getsql_ms`、`avg_read_ms`；桥没给过耗时分解时为 `null` |

- 耗时分档上界（毫秒）：10、25、50、100、250、500、1000、2000、5000、10000、30000、更大。百分位是直方图档的上界。
- 命令行：`stats usage [--from …] [--to …] [--group-by …] [--endpoint …] [--report …]`。地址和令牌见 [配置参考](../../configuration.md) 第 4 节。

## 候选报表 {#candidates}

列出时间窗内 `reports/uap/run` 的报表里，日均调用或 p95 超过门槛的清单，供决定是否改做专用接口。只列出，不做任何改动。

```op
GET stats/candidates
```

查询参数：

| 参数 | 缺省 | 说明 |
| --- | --- | --- |
| `days` | 30 | 时间窗天数，1 到 400。日均按整个时间窗平均 |
| `min_daily_calls` | 20 | 日均调用门槛 |
| `min_p95_ms` | 2000 | p95 门槛（毫秒）。p95 取分档上界，门槛宜取分档值 |

```http 请求
GET /v1/co/stats/candidates?days=30&min_daily_calls=20&min_p95_ms=2000
```

```json 响应
{"ok": true, "from": "2026-08-29T00", "to": "2026-09-27T10", "days": 30, "min_daily_calls": 20, "min_p95_ms": 2000,
 "items": [{"report": "XX[__]示例报表", "daily_calls": 45.2, "reasons": ["daily_calls"], "count": 1356,
            "errors_4xx": 0, "errors_5xx": 0, "p50_ms": 500, "p95_ms": 1000, "p99_ms": 2000,
            "avg_ms": 640.1, "max_ms": 3100, "rows": 52000, "bytes": 8123456, "cache_hits": 10, "bridge_timing": null}],
 "writer": {"state": "ok", "last_flush": "2026-09-27T10:30:00Z", "last_error": null, "pending_keys": 0, "dropped": 0}}
```

- 日均调用超过 `min_daily_calls` 或 p95 超过 `min_p95_ms`（均为严格大于）的报表入选。
- `items` 每项为 `report`、`daily_calls`、`reasons`（`daily_calls`、`p95`）以及[用量](#usage)各项的计数和耗时字段。
- 响应：`ok`、`from`、`to`、`days`、`min_daily_calls`、`min_p95_ms`、`items`、`writer`。
- 命令行：`stats candidates [--days …] [--min-daily-calls …] [--min-p95-ms …]`。

## 记什么 {#recorded}

一行是一个 UTC 小时内同一组合的汇总：

| 项 | 说明 |
| --- | --- |
| `endpoint` | 路由名，如 `co:vouchers/load`、`co:reports/uap/run`。不含单据主键等 |
| `report` | 通用报表的报表 id，只有 `reports/uap/run` 有。调用失败时，429 和 5xx 按请求里的报表 id（`XX[__]…` 或 GUID）记名；其它 4xx 和写菜单编码的记为无报表 |
| `caller` | 信任项 `name`；令牌的客户端标识（审计的 `caller`）与 `sub` 不同时记 `信任项/客户端`。不记个人标识 |
| `account` | 账套号。一次请求涉及多个账套时记一次，账套号逗号分隔；不带账套的请求为空 |
| 计数 | 调用次数、4xx 次数、5xx 次数、返回行数、响应字节、缓存命中次数 |
| 耗时 | 总和、最大值和分布 |
| 桥耗时 | 桥返回 `timing` 时累计 `login_wait_ms`、`getsql_ms`、`read_ms` |

## 写入状态 {#writer}

请求只在内存里累加，后台每 `U8CO_STATS_FLUSH_SECONDS` 秒（缺省 30）落库一次，停机时再落一次。

- 落库失败不影响任何请求：数据留在内存下次重试，内存里最多暂存 5000 组，超出的调用只计入 `dropped`。
- 超过 `U8CO_STATS_RETENTION_DAYS` 天（缺省 400）的数据每天清理。

状态在 `/v1/co/health` 的 `stats` 和上面响应里的 `writer`：

| 字段 | 说明 |
| --- | --- |
| `state` | `ok`、`disabled`（未启用）、`degraded`（最近一次落库或清理失败） |
| `last_flush` | 最近一次落库时间（UTC），还没有时为 `null`（在 `/v1/co/health` 的 `stats` 里省略） |
| `last_error` | 失败的简短原因，恢复后为 `null`（在 `/v1/co/health` 的 `stats` 里省略） |
| `pending_keys` | 内存里还没落库的组数 |
| `dropped` | 进程启动以来丢弃的调用次数 |
