---
title: 幂等记录查询
summary: 按幂等键查第一次写请求的结果，用于结果未知时核对。
---

写路由带幂等键后，桥会记下第一次请求的结果。收到 504 `outcome_unknown` 或连接中断后，先查第一次的结果，再决定是否重发。幂等键的规则见 [写入](../../guide/writes.md#idempotency)。

## 查询 {#get}

按原请求的路径和 `Idempotency-Key` 查桥上的幂等记录。

```op
POST idempotency/get
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…",
 "path": "/v1/co/vouchers/create", "key": "6f1c2a0e-3b7d-4c52-9a55-0d8f3e1b2a47"}
```

```json 响应
{"ok": true, "found": true, "state": "ok", "status": 200, "created_utc": "2026-09-29T08:00:00Z",
 "response": {"ok": true, "type": "sale_order", "id": 1000004, "code": "0000000004"}}
```

响应字段：

| 字段 | 说明 |
| --- | --- |
| `found` | 记录在不在。没有或已过期是 `{"ok":true,"found":false}`，HTTP 200 |
| `state` | `ok`（第一次成功）、`outcome_unknown`（结果未知，要按业务内容核对）、`in_flight`（第一次还在执行） |
| `status` | 第一次请求的 HTTP 状态。经 API 时是 API 会返回的状态（桥的 500 对应 502 等） |
| `created_utc` | 第一次请求到达的时间（UTC） |
| `response` | 第一次的响应体，`in_flight` 时没有。经 API 时非 2xx 的响应换成 API 错误体 `{"error":{…}}`，码和状态的对应见 [错误码](../../guide/errors.md) |

- 读路由；登录照常校验，不调用业务组件、不进写闸门、不加单据锁。只读账套上写路由一律被拒绝，但仍可用本接口查询以前的结果。
- 记录绑定操作员和调用方：只有第一次请求的 U8 操作员（去空格、不分大小写）和同一信任项、同一客户端查得到，其他人（即使同一令牌、同一账套）得到 `found: false`。
- `found: false` 不等于「没有写入」：第一次请求没带幂等键、或以不占用键的结果结束时也查不到。`state` 为 `outcome_unknown` 时仍要按业务内容核对。
- 成功的记录保留 24 小时，结果未知的保留 72 小时，见 [写入](../../guide/writes.md#idempotency)。
- 客户端命令：`idem-get`。

### 请求字段 {#fields}

公共字段之外：

| 字段 | 说明 |
| --- | --- |
| `path` | 第一次请求的 API 路径，须是写路由，如 `/v1/co/vouchers/create`、`/v1/co/gl/vouchers/void`、`/v1/co/arap/writeoff`；读路由 400（`field` 为 `path`）。`/v1/co/intercompany/generate_buyer` 按买方桥上 `vouchers/generate` 的记录查 |
| `key` | 第一次请求头 `Idempotency-Key` 的值 |

直接调桥时，请求体是 `route`（写路由的桥路径，否则 400、`field` 为 `route`）、`idempotency_key`、可选 `caller`（缺省 `direct`）。

<details markdown="1"><summary>U8 实现</summary>

- 登录子系统跟原路由走：`/u8co/v1/gl/` 下的路由按 `GL`，其余按 `AS`。
- API 把 `path` 转成桥路径 `route`，加上 `idempotency_key` 和 `caller` 转给桥。

</details>
