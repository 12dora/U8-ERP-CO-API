# 出错与重试

全部错误码见 <https://12dora.github.io/U8-ERP-CO-API/guide/errors.md#codes>，重试规则见 <https://12dora.github.io/U8-ERP-CO-API/guide/errors.md#retry>。

## 错误体

```json 响应
{"error": {"code": "bad_request", "message": "请求参数无效：lines.0.cinvcode", "retryable": false,
           "field": "lines.0.cinvcode", "hint": "…"}}
```

`field`、`hint`、`detail` 可能没有。程序只按 `code`、`retryable`、`field` 判断。

## 写请求的三种结局

每个写请求必须归到其中一种，代码里不要有「其他错误就重试」的分支。

| 结局 | 判定条件 | 处理方式 |
| --- | --- | --- |
| 成功 | 2xx 且正文是完整的 JSON | 读回核对 |
| 未执行 | 正文是上面的错误体（有 `code` 和 `retryable`），并且是 4xx、`retryable: true` 或 501 `not_simulated`；例外见[下文](#partial) | 见下表 |
| 未知 | 其余一切：504、502、500、`retryable: false` 的 503、超时、连接中断、重定向、不是本接口的错误体（含 4xx）、2xx 但缺少 `ok: true` 或该写入应有的标识 | [查第一次的结果](#unknown) |

`502 u8_fields_ignored` 例外：档案已经保存，只是 `detail.fields` 里的列没写进去，不要重发新增。

没有执行的：

| 错误 | 做法 |
| --- | --- |
| `busy`、`busy_timeout`、`stopping`、`rate_limited`、`unavailable`、`store_unavailable`、`u8_license_full` 等 `retryable: true` | 按 `Retry-After`（秒）等待，每次重发前再查一次重，用原键原文。时限按经过的时间算（请求加等待），请求的超时也不超过剩余时间。仍失败就报告用户，保留键和正文 |
| `write_frozen`、`write_window`、`write_quota`、`write_policy_unavailable` | 没有执行，但等待时间可能很长：不要占着线程等，按 `Retry-After` 告诉用户何时再试 |
| 400 `bad_request` | `field` 指出出错字段（如 `lines.0.iquantity`），改后换新键 |
| 401 | 密钥错或过期 |
| 403 `forbidden`、`no_permission` | 令牌没有写权限，或操作员没有这项 U8 权限，请用户找管理员 |
| 403 `account_not_allowed`、`account_read_only`、`write_not_allowed`、`operator_not_allowed`、`feature_disabled`、`test_account_only` | 部署方有意限制，告诉用户，不要绕过 |
| 422 `login_failed` | 账套、年度、操作员或口令不正确 |
| 409 `u8_rejected`、`state_mismatch`、`stock_shortage`、`workflow_enabled` 等 | `message` 为 U8 或接口返回的原文，呈现给用户；先 `vouchers/load` 查看现状 |
| 409 `cross_month` | 将 `date` 调整到单据所在月份 |
| 409 `idempotency_mismatch` | 同一个键发了不同内容，是程序错误：这个键已有记录，用原键查那次的结果，不要换键掩盖 |
| 409 `key_fenced` | 这个键已判定为未执行并封存，换新键 |

### 4xx 也可能写了一部分 {#partial}

`vouchers/create` 新增销售订单的 4xx 没有写入。下面这些操作不能这样认定：

- `gl/vouchers/copy` 从第 2 份起失败时，前面的凭证已经保存，`detail.created` 是它们的凭证号。只有明确拒绝（4xx）且 `detail` 里有完整的 `created` 时，才用份数减去它得出还缺几份。504 `outcome_unknown` 时出错的那一份可能也已保存，应答里也没有 `created`：先在 U8 里核对已生成的凭证，再决定补几份。
- 销售报价单审核、弃审的 409 `state_mismatch`，以及存货核算：可能已经提交，先读单据和 `detail`。

做法：把 `detail` 原样存下来给用户看，不要整体重发。写其他操作前先读它的接口页。

## 结果未知 {#unknown}

`504 outcome_unknown` 的意思是「可能已经写进去了」。换一个键重发会生成第二张单据。

用**原键**调 `idempotency/get`。地址、账套、年度、操作员和调用方密钥都要与第一次相同：换了调用方、账套或操作员得到的是 `found: false`，看起来像没写过。状态文件里记下这些（不记密钥和口令），不同就停下；调用方换没换程序看不出来，所以重新启动后不再发送。

```json POST /v1/co/idempotency/get
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026",
 "path": "/v1/co/vouchers/create", "key": "6f1c2a0e-3b7d-4c52-9a55-0d8f3e1b2a47"}
```

| 应答 | 做法 |
| --- | --- |
| `found: true`，`state: "ok"` | 已经成功，`response` 就是第一次的响应（含 `id`），读回核对 |
| `found: true`，`state: "in_flight"` | 还在执行，几秒后再查 |
| `found: true`，`state: "outcome_unknown"` | 接口亦无法确认。停止执行，保留状态，将 `response` 中的错误（可能含单号）呈现给用户，请用户在 U8 中核对 |
| `found: false` | 没有记录，但不等于没写。还在发送的那一次运行之内、预演后没有多出单据，才用**原键原文**再发一次；程序已重新启动就停下，保留状态，请用户核对 |

- 成功记录保留 24 小时，结果未知保留 72 小时；过期后原键会被当成新请求。
- 把第一次的错误（`code`、`message`、`detail`）和 `idempotency/get` 的应答存进状态并给用户看：里面可能有已保存的单号。
- `idempotency/get` 本身失败（超时、忙）时隔几秒再查几次，仍不行就停下，不要当作「没有记录」。
- `idempotency/status`（请求字段是 `route`、`key`）给出 `executed` / `not_executed` / `in_flight` / `indeterminate`，答 `not_executed` 时同时封存这个键，之后换新键重发；模拟桥不支持。见 <https://12dora.github.io/U8-ERP-CO-API/ref/system/idempotency.md#status>。
- 读请求失败直接重读即可。
