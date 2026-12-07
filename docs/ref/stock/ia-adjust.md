---
title: 出入库调整单
summary: 存货核算生成的入库调整、出库调整单据，只读。
types: ia_adjust
---

出入库调整单（`ia_adjust`）是存货核算的调整单据：入库调整（单据类型 20，卡片 0401）、出库调整（21，卡片 0402），以及发出商品等其他调整类型。它们在同一张表里，接口不按类型拆分。

调整单只记存货核算明细账，不改现存量和货位。接口只读，写路由一律 `400`。

调整单没有审核。记账和期末处理（会生成、删除出库调整单）见 [存货核算](../period/ia.md)。

## 读取 {#load}

按主键读取一张出入库调整单。

```op
POST vouchers/load
type: ia_adjust
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ia_adjust", "id": 1000123}
```

```json 响应
{"ok": true, "type": "ia_adjust", "id": 1000123, "code": "0000000123",
 "head": {"cJVCode": "0000000123", "cVouchType": "21", "wh_name": "示例仓库", "dep_name": "生产部", "rd_name": "调整出库"},
 "lines": [{"cJVCode": "0000000123", "iJVPrice": "-120.00", "cbAccounter": "op001", "inv_name": "样品A", "inv_std": "规格1"}],
 "state": {"verified": true, "posted": true, "verifier": "op001", "verified_at": "",
           "line_count": 1, "posted_lines": 1, "vouch_type": "21", "vouch_name": "出库调整单", "auto": false}}
```

| 项 | 说明 |
| --- | --- |
| `id`、`code` | 表头自增列 `id`；单号 `cJVCode` |
| `head` | 表头原列，另加 `wh_name`、`dep_name`、`rd_name` |
| `lines` | 表体原列（按单号 `cJVCode` 关联），如 `iJVPrice` 调整金额、`cbAccounter` 记账人、`CorID` / `cCorCode` 被调整单据；另加 `inv_name`、`inv_std` |

`state` 没有审核含义：

| 字段 | 说明 |
| --- | --- |
| `verified`（同 `posted`） | 表体每行都已记账 |
| `verifier` | 表头记账人 `cAccounter`；为空时取表体的记账人 |
| `verified_at` | 恒为空串 |
| `line_count`、`posted_lines` | 表体行数、已记账行数 |
| `vouch_type`、`vouch_name` | `20` 入库调整单、`21` 出库调整单；其他类型 `vouch_name` 为空串 |
| `auto` | `cAuto=TRUE`，期末处理自动生成的出库调整单 |

- 数据权限按存货（表体），仓库、部门、业务员为可空列。见 [U8 权限](../../guide/permissions.md)。
- 响应通用结构见 [读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出出入库调整单。

```op
POST vouchers/list
type: ia_adjust
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ia_adjust", "filter": {"verified": false}, "limit": 50}
```

```json 响应
{"ok": true, "type": "ia_adjust",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-31", "verified": false, "vouch_type": "21",
            "auto": false, "line_count": 1, "posted_lines": 0, "amount": -120.0}],
 "next": 1000123, "watermark": "0000000000a1b2c3"}
```

- 不按单据类型过滤；`doc_date` 是 `dJVDate`。没有 `cus_code`、`ven_code`、`closed`、`red`，按它们筛选 `400`。
- `verified`（`filter.verified` 同此）表示表体每行都已记账；`verifier` 是表头记账人，为空时取第一个有记账人的表体行，`verified_at` 为 null。
- 附加列：`vouch_type`（`20` 入库调整、`21` 出库调整等）、`rd_flag`、`rd_code`、`auto`（`TRUE` 为期末处理自动生成）、`bus_type`、`unit_code`（客户或供应商编码）、`vendor_code`、`handler`（经手人）、`memo`，按表体汇总的 `line_count`、`posted_lines`、`amount`，以及 `created_at`、`modified_at`。
- 增量只按表头：只改表体记账人的记账不出现在增量里。`vouchers/search` 按部门、业务员、仓库、存货和表头自定义项查找。筛选、分页见 [列表](../../guide/vouchers.md#list)。

<details markdown="1"><summary>U8 实现</summary>

- 读取表：表头 `JustInVouch`，表体 `JustInVouchs`（按单号 `cJVCode` 关联）。

</details>
