---
title: 供应商存货调价单
summary: 新增、变更、删除供应商存货价格，审核后写入供应商存货价格表。
types: vendor_price_adjust
---

供应商存货调价单（`vendor_price_adjust`）是改供应商存货价格表的唯一途径，U8 采购管理不能直接改价格表。价格表用[价格表报表](../reports/sales.md#price_list)读取（`kind=vendor`）。

修改用的行主键 `line_id` 是 `PU_PriceJustDetail.autoid`。通用规则见[单据通用规则](../../guide/vouchers.md)。启用审批流时写入一律 409 `workflow_enabled`。

## 调价方式 {#operation}

`operationtype` 指定每行的调价方式：

| 值 | 含义 | 必填 |
| --- | --- | --- |
| 0（缺省） | 新增一条价格 | `cvencode`、`cinvcode`，以及 `iunitprice` 或 `itaxunitprice`；不能带 `ipriceid`（400） |
| 1 | 变更一条已有价格，没给的字段保持原价格的值 | `ipriceid` |
| 2 | 删除一条已有价格，只能再带 `cbodymemo` 和自定义项 | `ipriceid` |

`ipriceid` 是价格表报表里的 `id`。所指价格不存在时 409 `state_mismatch`。

## 权限 {#permission}

读取、列表需 `PU061502` 或 `PU0620`；新增、修改需 `PU061501`，删除 `PU061506`，审核 `PU061503`，弃审 `PU061504`。缺少功能权限 403 `no_permission`。读取另按部门、业务员、供应商和存货的数据权限过滤。

## 价格已存在时 {#overwrite}

U8 在保存和审核前检查同样的价格是否已存在，客户端会问「是否覆盖」。接口对应的做法：

- 缺省返回 409 `u8_rejected`，`message` 是 U8 原文，`detail.reason` 是 `price_exists`。
- 确认覆盖时在新增、修改、审核请求里带 `overwrite: true`。审核时该行改为变更已有价格，不会多出一条。
- U8 客户端也不允许继续的情形，带 `overwrite` 仍然 409 `u8_rejected`。

## 读取 {#load}

按主键读取表头、表体和审核状态。

```op
POST vouchers/load
type: vendor_price_adjust
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "vendor_price_adjust", "id": 1000123}
```

```json 响应
{"ok": true, "type": "vendor_price_adjust", "id": 1000123, "code": "0000000123",
 "head": {"ddate": "2026-01-15", "isupplytype": "1", "btaxcost": "1"},
 "lines": [{"autoid": "2000456", "operationtype": "0", "cvencode": "S900001", "cinvcode": "I0001", "itaxunitprice": "11.3"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

## 列表 {#list}

按条件分页列出调价单表头。供应商在表体上，表头列表不能按供应商过滤。

```op
POST vouchers/list
type: vendor_price_adjust
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "vendor_price_adjust",
 "filter": {"date_from": "2026-01-01", "verified": false}, "limit": 100}
```

```json 响应
{"ok": true, "type": "vendor_price_adjust",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "verified": false}],
 "next": null, "watermark": "10597060"}
```

列表另返回 `supply_type`（供应类型）、`tax_included`（是否含税）、`wf`（是否受审批流控制）、`memo`（表头备注）、`created_at`、`modified_at`。

## 新增 {#create}

新增一张未审核的调价单，价格表要到审核时才变。

```op
POST vouchers/create
type: vendor_price_adjust
```

<!-- fields create -->

| 字段 | 规则 |
| --- | --- |
| `head.ddate` | `yyyy-MM-dd`，缺省登录日期 |
| `head.isupplytype` | 供应类型：1 采购、2 委外、3 生产、4 进口。审核时写到本单全部价格上。缺省取第一条所指价格的值，没有时为 1 |
| `head.btaxcost` | 价格标识：1 含税价、0 无税价。缺省同上 |
| `lines[].iunitprice`、`itaxunitprice` | 无税单价、含税单价，只能给一个，另一个按税率换算 |
| `lines[].itaxrate` | 税率（百分数）。新增价格缺省取存货档案税率，没有时取账套采购缺省税率 |
| `lines[].dstartdate`、`denddate` | 生效日期、失效日期。新增价格的生效日期缺省为单据日期 |
| `lines[].fminquantity` | 数量下限，缺省 0。同一存货的多档数量价格分多行录入 |
| `lines[].cexch_name` | 币种名称，新增价格缺省本位币 |
| `lines[].bsales` | 是否促销价，0 或 1，新增价格缺省 0 |
| `lines[].ctermcode` | 贸易术语，供应类型 4（进口）时 U8 要求必填 |
| `lines[].cfree1` – `cfree10` | 自由项。存货须启用该自由项并设为报价自由项，否则 U8 拒绝，409 `u8_rejected` |
| `lines[].bendpricelist` | 1 时审核后自动结束同供应商、存货、币种、供应类型的旧价格，失效日期为新价格的生效日期。只对新增价格起作用，缺省取账套选项 `PU.bNewPriceJustAutoEndPriceList` |

取值范围（超出或类型不符 400）：`ipriceid` 为 1 到 2147483647 的整数，单价和数量下限 0 到 1000000000000，税率 0 到 999.999999。数值字段中只有 `btaxcost`、`bsales`、`bendpricelist` 收布尔值。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "vendor_price_adjust",
 "head": {"ddate": "2026-01-15", "isupplytype": 1},
 "lines": [{"cvencode": "S900001", "cinvcode": "I0001", "itaxunitprice": 11.3, "itaxrate": 13, "fminquantity": 100},
           {"operationtype": 1, "ipriceid": 3000789, "itaxunitprice": 12.43}]}
```

```json 响应
{"ok": true, "type": "vendor_price_adjust", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

## 修改 {#update}

修改未审核的调价单，行可增、改、删。已审核 409 `state_mismatch`。

```op
POST vouchers/update
type: vendor_price_adjust
```

<!-- fields update -->

- 已有行不能改 `operationtype`、`ipriceid`，请删除该行后新增。
- 只改 `itaxrate` 时，按表头 `btaxcost` 保留含税单价或无税单价，重算另一个。
- 没给的字段保持原值；`denddate`、`cbodymemo`、`ctermcode` 传空串清空（存为 NULL）。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "vendor_price_adjust", "id": 1000123,
 "lines": [{"op": "update", "line_id": 2000456, "itaxunitprice": 10.17}, {"op": "delete", "line_id": 2000457}]}
```

```json 响应
{"ok": true, "type": "vendor_price_adjust", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

## 审核与弃审 {#verify}

审核把各行写进供应商存货价格表；弃审只把单据退回未审核，**价格表不变**。

```op
POST vouchers/verify
type: vendor_price_adjust
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "vendor_price_adjust", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "acc": "801", "id": 1000123, "action": "verify", "type": "vendor_price_adjust",
 "verified_by": "张三", "verified_at": "2026-01-15 10:20:30",
 "prices": [{"line_id": 2000456, "price_id": 3000790, "effect": "added"}], "ended_price_ids": [3000701]}
```

- `prices` 每行一项：`effect` 为 `added` 新增、`updated` 变更、`deleted` 删除，`price_id` 是价格表的行 id。
- `ended_price_ids` 是被自动结束的旧价格。
- 弃审响应带 `prices_kept: true`：已写入的价格保留，已删除的价格不恢复。要撤回价格，另录一张调价单变更或删除。
- 弃审后再审核时重新检查价格表：新增行命中已有价格且 U8 允许覆盖时须带 `overwrite: true`，结果是更新该价格；原价格已删除时重新新增。
- 变价、删除行所指的价格已不在价格表时，审核 409 `state_mismatch`。

## 删除 {#delete}

删除未审核的调价单，不影响价格表。已审核 409 `state_mismatch`。

```op
POST vouchers/delete
type: vendor_price_adjust
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "vendor_price_adjust", "id": 1000123}
```

```json 响应
{"ok": true, "type": "vendor_price_adjust", "id": 1000123, "deleted": true}
```
