---
title: 销售订单
summary: 客户订货。
types: sale_order
archives: customer
---

销售订单的通用规则见[请求约定](../../guide/conventions.md#common-params)。

## 读取 {#load}

按主键读取销售订单。

```op
POST vouchers/load
type: sale_order
```

<!-- params -->

## 新增 {#create}

新增一张未审核的销售订单。

```op
POST vouchers/create
type: sale_order
```

<!-- fields create -->

<!-- params -->

```json 请求（示例）
{"acc": "801", "type": "sale_order"}
```

- 表体最多 200 行。

## 期初 {#opening}

新增期初结存单。

```op
POST vouchers/create
type: stock_opening
```

## 客户档案 {#customer}

<!-- archive-fields customer -->
