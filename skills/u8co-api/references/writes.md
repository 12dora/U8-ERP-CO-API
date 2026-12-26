# 写入完整例子：从名称到核对过的销售订单

用户的话：「给示例客户甲下一张订单，示例存货一 10 个，含税单价 1.13，部门是示例部门一，销售类型是普通销售，日期 2026-01-15。」

- 地址写作 `https://u8co.example.com`，请求头 `Authorization: Bearer <密钥>`。
- 账套 `801`、操作员 `op001` 是占位值；`password` 由程序运行时填入，不写在文件里。
- `date`（登录日期）和 `year`（账套库年度）先定下来，每个请求都带同样的值；不带时按当天取，跨年后会读到另一个年度库。
- 编码、主键、单号都是示意值。接口清单与字段见 <https://12dora.github.io/U8-ERP-CO-API/ref/sales/sale-order.md>。

在模拟桥上跑这个例子时，第 3、4 步返回 501 `not_simulated`：第 3 步改用 `archives/list` 查客户、存货、部门的编码（下面第 3 步末尾），跳过第 4 步。模拟桥没有销售类型档案：以下请求的 `head` 都去掉 `cstcode`。

## 1. 确认连接目标

`GET /v1/co/health` 检查连通性和是否为模拟桥；`GET /v1/co/meta/accounts` 查看账套名称和是否只读，由用户确认 `801` 为测试账套。两个请求均不带正文。

## 2. 登录检查

```json POST /v1/co/login-check
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026"}
```

## 3. 名称换编码

```json POST /v1/co/archives/resolve
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026",
 "items": [{"archive": "customer", "q": "示例客户甲"},
           {"archive": "inventory", "q": "示例存货一"},
           {"archive": "department", "q": "示例部门一"},
           {"archive": "sale_type", "q": "普通销售"}]}
```

```json 响应
{"ok": true, "results": [
  {"archive": "customer", "q": "示例客户甲", "status": "exact", "match": {"code": "C900001", "name": "示例客户甲", "match": "name"}},
  {"archive": "inventory", "q": "示例存货一", "status": "exact", "match": {"code": "I0001", "name": "示例存货一", "match": "name"}},
  {"archive": "department", "q": "示例部门一", "status": "exact", "match": {"code": "D901", "name": "示例部门一", "match": "name"}},
  {"archive": "sale_type", "q": "普通销售", "status": "exact", "match": {"code": "01", "name": "普通销售", "match": "name"}}]}
```

销售类型用户没说就问，不要自己选。用户给的是名称，所以每一项都是 `exact` 且 `match.match` 是 `name` 才继续；给的是编码时要求 `code`。其他情况（编码恰好等于这个名称、命中简称或助记码）给用户确认。`partial` 也带 `match`，仍要用户确认。

模拟桥上每种档案查一次，只自动采用名称全字相同且唯一的那一条（`name_like` 只匹配名称，不匹配简称）：

```json POST /v1/co/archives/list
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026", "archive": "customer", "name_like": "示例客户甲"}
```

```json 响应
{"ok": true, "archive": "customer", "items": [{"code": "C900001", "name": "示例客户甲", "ufts": "101"}], "watermark": "1013"}
```

## 4. 字段清单

```json POST /v1/co/meta/fields
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026", "type": "sale_order", "op": "create"}
```

```json 响应
{"ok": true, "type": "sale_order", "op": "create",
 "head": [{"name": "ccuscode", "label": "客户编码", "type": "string", "required": false}],
 "lines": [{"name": "iquantity", "label": "数量", "type": "decimal", "required": true}]}
```

`head`、`lines` 里 `required: true` 的字段都要给值。缺的问用户；`enum` 字段只用列出的 `code`。可写字段的全集和「字段对应哪种档案」看 `GET /v1/co/meta`。

## 5. 查重

```json POST /v1/co/vouchers/search
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026", "type": "sale_order",
 "partner": "C900001", "date_from": "2026-01-15", "date_to": "2026-01-15"}
```

```json 响应
{"ok": true, "type": "sale_order",
 "items": [{"id": 1000001, "code": "0000000001", "doc_date": "2026-01-15", "cus_code": "C900001", "verified": true}],
 "next": null}
```

`next` 有值时带上 `after` 继续读，读完为止。有结果就给用户看，确认不是重复下单。记下这些 `id`：每次发送前（含重发）再查一次，多出来的要停下核对。

## 6. 预演

```json POST /v1/co/vouchers/create
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026", "type": "sale_order", "dry_run": true,
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxunitprice": "1.13"}]}
```

```json 响应
{"ok": true, "dry_run": true, "mode": "rollback", "route": "vouchers/create", "type": "sale_order", "action": "create",
 "docs": [{"type": "sale_order", "id": 1000010, "code": "0000000010", "state": "exists",
           "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "ddate": "2026-01-15"},
           "lines": [{"cinvcode": "I0001", "iquantity": 10.0, "itaxunitprice": 1.13}], "lines_total": 1}],
 "warnings": ["number_may_skip", "locks_held"], "message": "预演完成，已回滚，未写入"}
```

数量和单价带小数时以字符串传递，避免浮点误差。将 `docs` 中的客户、存货、数量、单价和金额呈现给用户（模拟桥不计算金额）。预演中的单号和主键不生效。

应答要有 `dry_run: true`、类型相符、`docs` 恰好一张、`lines_total` 和 `lines` 的行数都等于订单行数、没有 `detail.truncated`，才能进入写入。预演超时或 504 时也可能已经写入：停下核对，所以发送预演前先存一个「预演中」的标记。

## 7. 写入

正文同第 6 步去掉 `dry_run`，加请求头 `Idempotency-Key: <新的随机值>`。**发送前**将键、正文、环境（地址、账套、年度、日期、操作员）和时间存盘。

```json POST /v1/co/vouchers/create
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026", "type": "sale_order",
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxunitprice": "1.13"}]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000012, "code": "0000000012",
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

未收到该响应（超时、断线、504）时，先查询第一次的结果：

```json POST /v1/co/idempotency/get
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026",
 "path": "/v1/co/vouchers/create", "key": "6f1c2a0e-3b7d-4c52-9a55-0d8f3e1b2a47"}
```

各种应答的处理见 [errors-and-retry.md](errors-and-retry.md#unknown)。

## 8. 读回核对

```json POST /v1/co/vouchers/load
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026", "type": "sale_order", "id": 1000012}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000012, "code": "0000000012",
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": "10", "itaxunitprice": "1.13"}],
 "state": {"verified": false, "verifier": "", "verified_at": "", "closed": false}}
```

先把主键和单号告诉用户，再逐项与请求比对客户、日期、部门、销售类型、存货、数量、单价（值是字符串，数字按定点小数比）。`masked_fields` 里的字段和读回没有的值是「没有核对」：不能算核对完成，要告诉用户。读回失败时订单已经保存，只差核对。第 7 步的应答带 `parity_warnings` 时一并给用户看。

## 9. 审核（用户要求时）

审核是另一次写入：先预演，再带**新的**幂等键执行。

```json POST /v1/co/vouchers/verify
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-15", "year": "2026", "type": "sale_order", "id": 1000012,
 "action": "verify", "dry_run": true}
```

返回 409 `workflow_enabled` 说明账套给这种单据启用了审批流：停下，请用户在 U8 里提交和审批。审批流接口只接四种质量单据，不接销售订单，见 <https://12dora.github.io/U8-ERP-CO-API/ref/quality/workflow.md>。
