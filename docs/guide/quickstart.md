---
title: 快速开始
summary: 五步完成第一次调用：取令牌、健康检查、登录检查、读一张单据、预演新增。
---

假设 API 服务已部署好，地址是 `https://u8co.example.com`，测试账套是 `801`，U8 操作员是 `op001`。安装桥和 API 服务见 [部署](../getting-started.md)。

**先在测试账套上试。** 第 5 步只做预演，不写入。

约定：

- 请求为 `POST https://u8co.example.com/v1/co/<路由>`，带 `Authorization: Bearer <令牌>` 和 `Content-Type: application/json`。
- 请求体都带 `acc`、`operator`、`password`，`year`、`date` 可省，见 [请求约定](conventions.md#common-params)。
- 口令不要写在命令行里。下面把请求体放在文件里，用 `curl -d @文件` 发送。

## 1. 取令牌

向身份提供方用 client credentials 换一个访问令牌。令牌里要带读权限（只读调用）或写权限，见 [认证与令牌](auth.md)。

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
{"ok": true, "version": "1.2.0", "license": "ok", "replicated_writes": false}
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
 "lines": [{"cInvCode": "I0001", "iQuantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

`vouchers/load` 的键是 U8 的列名，值是 U8 存储的字符串。单据通用规则见 [单据通用规则](vouchers.md)，各单据的字段见接口目录。

## 5. 预演新增

加 `dry_run: true`：桥照常登录、检查、加锁，走到写库为止，不写入，回滚后返回「正式写入会是什么结果」。需要令牌带写权限。`create.json`：

```json
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "dry_run": true,
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxunitprice": 1.13}]}
```

```bash
curl -s -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d @create.json https://u8co.example.com/v1/co/vouchers/create
```

```json
{"ok": true, "dry_run": true, "mode": "rollback", "route": "vouchers/create", "type": "sale_order", "action": "create",
 "docs": [{"type": "sale_order", "id": 9000000001, "code": "0000000001", "state": "exists",
           "head": {"ccuscode": "C900001", "ddate": "2026-01-15", "cstcode": "01"},
           "lines": [{"cinvcode": "I0001", "iquantity": 10.0, "itaxunitprice": 1.13, "isum": 11.3}],
           "lines_total": 1}],
 "warnings": ["number_may_skip", "locks_held"],
 "message": "预演完成，已回滚，没有写入"}
```

核对 `docs` 里的客户、存货、数量和价税合计。确认无误后，去掉 `dry_run`，加请求头 `Idempotency-Key`（每次写入一个新的随机值，重试时保持不变）再发一次，即真正新增。

- 程序只按 `ok`、`dry_run`、`mode`、`docs`、`warnings` 判断，`message` 供人阅读。
- 预演失败就是正式执行时会遇到的错误，例如 409 `u8_rejected`，或 400 `bad_request` 带 `field`。
- 预演不能带 `Idempotency-Key`。

预演和幂等键的完整规则见 [写入](writes.md)。

## 接着做什么

| 想做的事 | 去哪里 |
| --- | --- |
| 看哪些单据支持哪些操作 | [支持总览](matrix.md) |
| 把采购、生产、仓储单据串起来 | [采购、生产与仓储流程](flows.md) |
| 名称转编码、字段中文名、必填项 | `archives/resolve`、[字段标签](../ref/system/meta.md#fields) |
| 出错怎么处理、什么时候能重试 | [错误码](errors.md) |
| 完整的端到端示例（解析、预演、正式新增、读回） | [部署](../getting-started.md) 第 5 节 |
| 让 AI 代理使用 | [MCP 服务](../mcp.md) |
