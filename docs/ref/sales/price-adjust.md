---
title: 存货调价单
summary: 销售管理的存货调价记录，只读。
types: inventory_price_adjust
---

存货调价单（`inventory_price_adjust`，销售管理卡片 SA18）记录存货销售价格的调整，审核后 U8 把新价写进存货价格表，可用 [`reports/price_list`](../reports/sales.md)（`kind=inventory`）查询。

本类型只读：读取、列表、查询可用，所有写路由（新增、修改、删除、审核、关闭、生单）一律 400。行主键是 `SA_InvPriceJustDetail.autoid`，主键是 `SA_InvPriceJustMain.id`。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取存货调价单的表头、表体和审核状态。

```op
POST vouchers/load
type: inventory_price_adjust
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "inventory_price_adjust", "id": 1000501}
```

```json 响应
{"ok": true, "type": "inventory_price_adjust", "id": 1000501, "code": "0000000501",
 "head": {"ddate": "2026-01-10", "cdepcode": "D901", "dep_name": "示例部门"},
 "lines": [{"autoid": "1000801", "cinvcode": "I0001", "inv_name": "示例存货", "inv_std": "示例规格"}],
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-10"}}
```

- `head`、`lines` 是表的原列，另加 `dep_name`、`inv_name`、`inv_std`。
- `state.verified` 按审核人 `cverifier` 非空，`verified_at` 是审核日期 `dverifydate`（未审核为空串）。
- 列名取自 U8 数据字典，未在 U8 V18.0 上用实际数据验证，使用前请核对。返回结构见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出存货调价单表头。

```op
POST vouchers/list
type: inventory_price_adjust
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "inventory_price_adjust",
 "filter": {"date_from": "2026-01-01"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "inventory_price_adjust",
 "items": [{"id": 1000501, "code": "0000000501", "doc_date": "2026-01-10", "dep_code": "D901",
            "verified": true, "verifier": "op001", "verified_at": "2026-01-10", "memo": ""}],
 "next": null, "watermark": "1234567"}
```

- `doc_date` 是 `ddate`，`verifier` 是 `cverifier`，`verified_at` 是 `dverifydate`；附加列 `memo`。增量按表头。
- 没有往来单位、仓库、`closed`、`red`，用这些筛选返回 400。
- [查询](../../guide/vouchers.md#search)按部门、业务员、存货查找，不支持表头自定义项。过滤、增量和续读见[列表](../../guide/vouchers.md#list)。

<details markdown="1"><summary>U8 实现</summary>

**读取**

读取直接查表 `SA_InvPriceJustMain`、`SA_InvPriceJustDetail`，不调用业务组件，登录子系统 `SA`。

</details>
