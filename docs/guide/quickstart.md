---
title: 快速开始
summary: 完成首次调用：准备令牌、健康检查、登录检查、读取单据、预演和正式新增。
---

假设 API 服务已部署完成，地址为 `https://u8co.example.com`，测试账套为 `801`，U8 操作员为 `op001`。部署服务见 [部署方式](../getting-started.md)。

**须先在测试账套上验证。** 第 1 至 5 步不写入 U8，第 6 步新增一张销售订单。下文主键、单号与金额均为示意值。

约定：

- 除 `GET /v1/co/health`、`GET /v1/co/meta` 外，业务接口均为 `POST https://u8co.example.com/v1/co/<路由>`。
- 业务接口均须携带请求头 `Authorization: Bearer <令牌>`；POST 请求携带 `Content-Type: application/json`。
- POST 请求体均须包含 `acc`、`operator`、`password`，`year` 与 `date` 可省略（[请求约定](conventions.md#common-params)）。
- 切勿在命令行直接填写口令。下文将请求体保存为 JSON 文件，以 `curl -d @文件` 发送。

## 1. 准备令牌

令牌为管理员签发的调用方密钥（`u8co_` 开头），或身份提供方签发的 OIDC 访问令牌（[认证与令牌](auth.md)）。

将调用方密钥保存为仅当前用户可读的文件后读取：

```bash
TOKEN=$(cat ~/.config/u8co/api-token)
```

使用 OIDC 时，通过 client credentials 向身份提供方换取访问令牌：

```bash
TOKEN=$(curl -s -d grant_type=client_credentials -u "$CLIENT_ID:$CLIENT_SECRET" \
  https://idp.example.com/token | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')
```

## 2. 健康检查

无令牌存活检查：`GET https://u8co.example.com/healthz`。

确认 API 服务可以连接 U8 连接服务（桥）：

```bash
curl -s -H "Authorization: Bearer $TOKEN" https://u8co.example.com/v1/co/health
```

```json
{"ok": true, "version": "1", "bridge": "ok", "license": "ok", "replicated_writes": false}
```

- 返回 HTTP 503 `unavailable` 表示 U8 连接服务未配置或无法连接；返回 503 `unhealthy` 表示 U8 连接服务自身异常。
- 连接密钥、来源地址或时钟不符时，返回 HTTP 200 且 `bridge` 为 `refused`。字段说明见 [健康检查](../ref/system/health.md)。

## 3. 登录检查

确认操作员可以登录 U8。创建 `login-check.json`：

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

422 `login_failed` 表示账套、年度、操作员或口令无效；403 `account_not_allowed` 表示账套未开放（[错误码](errors.md)）。

## 4. 读取单据

按单据类型与主键读取。使用 `fields` 限定返回列，`compact=true` 省略空值（[响应裁剪](conventions.md#fields-compact)）。创建 `load.json`：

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

需要按名称查找客户、存货编码时，调用 `POST /v1/co/archives/resolve`（[名称解析](../ref/archives/overview.md#resolve)）。需要查询可写字段与模板必填项时，使用 `GET /v1/co/meta`（无需登录）或 `POST /v1/co/meta/fields`（须提供登录参数，见 [字段标签](../ref/system/meta.md#fields)）。

## 5. 预演新增

在写请求中附加 `"dry_run": true`：U8 连接服务照常登录、检查并加锁，写库前回滚并返回预期结果。令牌须具备写权限，预演不可携带 `Idempotency-Key`。创建 `create.json`：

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
 "message": "预演完成，已回滚，未写入"}
```

- 程序仅依据 `ok`、`dry_run`、`mode`、`docs`、`warnings` 判断，`message` 供人工阅读。
- `number_may_skip` 表示 U8 已分配的单号和主键不会退回，正式新增时编号将不同。

## 6. 正式新增并读回

从 `create.json` 移除 `dry_run`，添加请求头 `Idempotency-Key`（每次新写入使用新的随机值，重试时保持不变）：

```bash
curl -s -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: 6f1c2a0e-3b7d-4c52-9a55-0d8f3e1b2a47' \
  -d @create.json https://u8co.example.com/v1/co/vouchers/create
```

```json
{"ok": true, "type": "sale_order", "id": 9000000002, "code": "0000000002",
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

按第 4 步使用返回的 `id` 读回单据，并在 U8 客户端核对。审核、参照生单等后续写入遵循相同的「先预演、后带幂等键执行」流程（[写入](writes.md)）。

## 出错处理 {#errors}

| 情况 | 处理 |
| --- | --- |
| `retryable: true`（如 429、503 `busy_timeout`） | 请求未执行。按 `Retry-After` 等待后原样重发，写请求沿用原幂等键 |
| 504 `outcome_unknown` 或网络中断 | 写入可能已生效，切勿直接重发。先以相同调用方和操作员调用 `idempotency/get` 查询首次结果 |
| 400 / 409 | 修正参数（400）或读取现状后处理业务冲突（409），切勿原样重发 |

完整错误码与重试规则见 [错误码](errors.md#retry) 与 [幂等键](writes.md#idempotency)。

## 后续参考

| 目标 | 文档 |
| --- | --- |
| 查询各单据支持的操作 | [支持总览](matrix.md) |
| 单据读取与写入通用规则 | [单据通用规则](vouchers.md)、[写入](writes.md) |
| 串联采购、生产与仓储流程 | [采购、生产与仓储流程](flows.md) |
| 名称转编码、字段中文名与必填项 | [名称解析](../ref/archives/overview.md#resolve)、[字段标签](../ref/system/meta.md#fields) |
| 错误处理与重试规则 | [错误码](errors.md) |
