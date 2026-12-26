---
title: 快速开始
summary: 完成第一次调用：准备令牌、健康检查、登录检查、读取单据、名称解析、预演、正式新增和出错处理。
---

假设 API 服务已部署好，地址是 `https://u8co.example.com`，测试账套是 `801`，U8 操作员是 `op001`。安装桥和 API 服务见 [部署](../getting-started.md)。

**先在测试账套上试。** 第 1 到 6 步不写入 U8，第 7 步新增一张单据。主键、单号和金额均为示意值。

约定：

- 请求为 `POST https://u8co.example.com/v1/co/<路由>`，带 `Authorization: Bearer <令牌>` 和 `Content-Type: application/json`。
- 请求体都带 `acc`、`operator`、`password`，`year`、`date` 可省，见 [请求约定](conventions.md#common-params)。
- 口令不要写在命令行里。下面把请求体放在文件里，用 `curl -d @文件` 发送。

## 1. 准备令牌

令牌是 API 服务的管理员给你的调用方密钥（`u8co_` 开头），或身份提供方签发的 OIDC 访问令牌。它要有读权限（只读调用）或写权限，见 [认证与令牌](auth.md)。

调用方密钥存成只有自己可读的文件：

```bash
TOKEN=$(cat ~/.config/u8co/api-token)
```

使用 OIDC 时，向身份提供方用 client credentials 换一个访问令牌：

```bash
TOKEN=$(curl -s -d grant_type=client_credentials -u "$CLIENT_ID:$CLIENT_SECRET" \
  https://idp.example.com/token | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')
```

## 2. 健康检查

确认 API 服务能连上桥。

```bash
curl -s -H "Authorization: Bearer $TOKEN" https://u8co.example.com/v1/co/health
```

```json
{"ok": true, "version": "1", "license": "ok", "replicated_writes": false}
```

返回 503 `unavailable` 说明桥没配置、连不上，或两端密钥不一致。字段说明见 [健康检查](../ref/system/health.md)。

## 3. 登录检查

确认操作员能登录 U8。`login-check.json`：

```json
{"acc": "801", "operator": "op001", "password": "…"}
```

```bash
curl -s -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d @login-check.json https://u8co.example.com/v1/co/login-check
```

```json
{"ok": true, "operator": "op001", "operator_name": "示例操作员"}
```

失败时看 [错误码](errors.md)：422 `login_failed` 是账套、年度、操作员或口令不对，403 `account_not_allowed` 是账套不在白名单。

## 4. 读一张单据

按类型和主键读。用 `fields` 只取需要的列，`compact=true` 去掉空值，见 [响应裁剪](conventions.md#fields-compact)。`load.json`：

```json
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123}
```

```bash
curl -s -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d @load.json \
  'https://u8co.example.com/v1/co/vouchers/load?fields=head.cSOCode,head.cCusCode,lines.cInvCode,lines.iQuantity&compact=true'
```

```json
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123",
 "head": {"cSOCode": "0000000123", "cCusCode": "C900001"},
 "lines": [{"cInvCode": "A01", "iQuantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

`vouchers/load` 的键是 U8 的列名，值是 U8 存储的字符串。单据通用规则见 [单据通用规则](vouchers.md)，各单据的字段见接口目录。

## 5. 查编码和字段

为客户「甲公司」新增一张销售订单，存货为「示例存货」（规格 X1）。从这一步起，请求体省略 `acc`、`operator`、`password`。

`archives/resolve`（读权限）把名称换成编码：

```json
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15",
 "items": [{"archive": "customer", "q": "甲公司"},
           {"archive": "inventory", "q": "示例存货X1"},
           {"archive": "department", "q": "示例车间"}]}
```

```json
{"ok": true, "results": [
  {"archive": "customer", "q": "甲公司", "status": "exact",
   "match": {"code": "C900001", "name": "甲公司", "match": "abbr"},
   "candidates": [{"code": "C900001", "name": "甲公司", "match": "abbr", "abbr": "甲公司"}], "more": false},
  {"archive": "inventory", "q": "示例存货X1", "status": "partial",
   "match": {"code": "A01", "name": "示例存货", "match": "contains"},
   "candidates": [{"code": "A01", "name": "示例存货", "match": "contains", "spec": "X1", "unit": "01"}], "more": false},
  {"archive": "department", "q": "示例车间", "status": "exact",
   "match": {"code": "D901", "name": "示例车间", "match": "name"},
   "candidates": [{"code": "D901", "name": "示例车间", "match": "name"}], "more": false}
]}
```

- `exact` 可直接使用。
- `partial`（这里是名称「示例存货」+ 规格「X1」的包含匹配）须先由用户确认。
- `ambiguous` 时把 `candidates` 交给用户选择，不要自行决定；`more: true` 表示候选未列全。

`GET /v1/co/meta` 给出每种单据可写的字段、行数上限、字段到档案的对照（`field_refs`）和各操作的预演模式。要给人看中文名、必填项和枚举值，调用 `meta/fields`（按本账套的单据模板）：

```json
{"type": "sale_order", "op": "create"}
```

```json
{"ok": true, "type": "sale_order", "op": "create", "vt_id": 95, "card": "17", "vt_source": "card_default",
 "head": [{"name": "ccuscode", "label": "客户编码", "type": "string", "required": false, "max_length": 20},
          {"name": "cbustype", "label": "业务类型", "type": "enum", "required": true,
           "enum": [{"code": "普通销售", "name": "普通销售"}]}],
 "lines": [{"name": "iquantity", "label": "数量", "type": "decimal", "required": true}],
 "fields_revision": "…"}
```

模板要求必输的字段 `required` 为 `true`，写入时必须带上。需要避免重复下单时，先用 `vouchers/search` 按客户、存货和日期查询当天是否已有同样的订单。

## 6. 预演新增

加 `dry_run: true`：桥照常登录、检查、加锁，走到写库为止，不写入，回滚后返回「正式写入会是什么结果」。需要令牌带写权限。`create.json`：

```json
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "dry_run": true,
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "A01", "iquantity": 10, "itaxunitprice": 1.13}]}
```

```bash
curl -s -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d @create.json https://u8co.example.com/v1/co/vouchers/create
```

```json
{"ok": true, "dry_run": true, "mode": "rollback", "route": "vouchers/create", "type": "sale_order", "action": "create",
 "docs": [{"type": "sale_order", "id": 9000000001, "code": "0000000001", "state": "exists",
           "head": {"ccuscode": "C900001", "ddate": "2026-01-15", "cstcode": "01"},
           "lines": [{"cinvcode": "A01", "iquantity": 10.0, "itaxunitprice": 1.13, "isum": 11.3}],
           "lines_total": 1}],
 "warnings": ["number_may_skip", "locks_held"],
 "message": "预演完成，已回滚，没有写入"}
```

核对 `docs` 里的客户、存货、数量和价税合计。

- 程序只按 `ok`、`dry_run`、`mode`、`docs`、`warnings` 判断，`message` 供人阅读。
- `number_may_skip`：预演中 U8 取过的单号、主键不退回，正式执行时的号会不同。
- 预演响应的 `head`、`lines` 是表列（列名小写、值为 JSON 数字），与 `vouchers/load` 的写法不同。
- 预演失败就是正式执行时会遇到的错误，例如 409 `u8_rejected`，或 400 `bad_request` 带 `field`。
- 预演不能带 `Idempotency-Key`。

## 7. 正式新增并读回

从 `create.json` 去掉 `dry_run`，加请求头 `Idempotency-Key`：每次写入一个新的随机值，重试时保持不变。

```bash
curl -s -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: 6f1c2a0e-3b7d-4c52-9a55-0d8f3e1b2a47' \
  -d @create.json https://u8co.example.com/v1/co/vouchers/create
```

```json
{"ok": true, "type": "sale_order", "id": 9000000002, "code": "0000000002",
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

按第 4 步用返回的 `id` 读回，并在 U8 客户端中核对这张订单。审核（`vouchers/verify`）、参照生单（`vouchers/generate`）等后续写入按同样的方式先预演、再带新的幂等键执行。完整规则见 [写入](writes.md)。

## 出错时 {#errors}

| 情况 | 处理 |
| --- | --- |
| `retryable: true`（如 429 `busy`、`rate_limited`，503 `busy_timeout`、`u8_license_full`） | 请求未执行。按 `Retry-After` 等待后原样重发，写请求沿用同一个幂等键；设置重试上限 |
| 504 `outcome_unknown`、网络中断 | 写入可能已生效，不要直接重发。用 `idempotency/get`（`{"path": "/v1/co/vouchers/create", "key": "<原键>"}`）查询首次结果：`state: "ok"` 即已成功；`in_flight` 稍后再查；`found: false` 先按业务内容核对，确认未生效后用同一个键重发 |
| 400 | 按 `field` 和 `message` 修正请求后重发（4xx 不占用幂等键） |
| 409 | 业务状态不符（`state_mismatch`、`u8_rejected`、`workflow_enabled`、`stock_shortage` 等）。先读取现状，把 `message` 交给用户，不要原样重发 |
| 同一个键、请求内容不同 | 409 `idempotency_mismatch`：恢复原内容，或确认首次未生效后换新键 |

`idempotency/get` 须使用与首次请求相同的调用方和 U8 操作员。完整的错误码与重试规则见 [错误码](errors.md#retry)、[幂等键](writes.md#idempotency)。

## 接着做什么

| 想做的事 | 去哪里 |
| --- | --- |
| 看哪些单据支持哪些操作 | [支持总览](matrix.md) |
| 把采购、生产、仓储单据串起来 | [采购、生产与仓储流程](flows.md) |
| 名称转编码、字段中文名、必填项 | `archives/resolve`、[字段标签](../ref/system/meta.md#fields) |
| 出错怎么处理、什么时候能重试 | [错误码](errors.md) |
| 从命令行或 Python 直接调用桥 | [Python 客户端](../client.md) |
| 让 AI 代理使用 | [MCP 服务](../mcp.md) |
