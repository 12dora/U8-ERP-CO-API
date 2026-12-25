---
title: 对照表、发运方式与付款条件
summary: 发运方式、付款条件、单据类型与收发类别对照、仓库存货对照、存货货位对照。
types:
archives: shipping_choice, pay_condition, voucher_rd_style, warehouse_inventory, inventory_position
---

本页的档案共用 [档案通用操作](overview.md) 的路由和规则，写入经 U8 EAI（预演为 `validate` 模式）。开放哪些操作取决于 U8 档案接口：

| `archive` | 新增 | 修改 | 删除 |
| --- | --- | --- | --- |
| `shipping_choice`、`pay_condition` | 支持 | 支持 | 支持 |
| `voucher_rd_style`、`inventory_position` | 支持 | 不支持：U8 回错误，改法是删除后重新新增 | 支持 |
| `warehouse_inventory` | 不支持：U8 档案接口的新增回运行时错误 | 不支持 | 不支持 |

## 读取与列表 {#read}

| `archive` | U8 表 | 编码 | 列表的 `name` | 读取权限 | 写入权限 | 记录级数据权限 |
| --- | --- | --- | --- | --- | --- | --- |
| `shipping_choice` | `ShippingChoice` | 发运方式编码 `cSCCode`，1 到 2 个字符 | 发运方式名称 | `AS006Q` 或 `AS006` | `AS006` | 无 |
| `pay_condition` | `PayCondition` | 付款条件编码 `cPayCode`，1 到 3 个字符 | 付款条件名称 | `AS003Q` 或 `AS003` | `AS003` | 无 |
| `voucher_rd_style` | `VouchRdContrapose` | 单据业务类型 `cVBTID`（U8 字典 `VouchTypeDic`），1 到 4 个字符 | 单据业务类型 | `AS1205Q` 或 `AS1205E` | `AS1205E` | 无 |
| `warehouse_inventory` | `WhInvContrapose` | `<仓库编码>:<存货编码>`（10、60） | 存货编码 | `AS120202` 或 `AS120201` | 无（只读） | 仓库和存货 |
| `inventory_position` | `InvPosContrapose` | `<存货编码>:<货位编码>`（60、20） | 货位编码 | `AS120302` 或 `AS120301` | `AS120301` | 存货 |

`get` 的 `fields` 键是表列名，有 rowversion，`list` 支持 `changed_since`。两段编码的档案，`class_code` 是第一段。
`warehouse_inventory`、`inventory_position` 的编码各段内，冒号写成 `\:`，反斜杠写成 `\\`（如存货 `A:1` 写成 `A\:1`）；列表返回的编码、`after`、`code_prefix` 按同一写法。
发运方式、付款条件支持 [名称解析](overview.md#resolve)；三张对照表没有名称，不支持。

按编码读取一条发运方式、付款条件或对照记录。

```op
POST archives/get
archive: shipping_choice, pay_condition, voucher_rd_style, warehouse_inventory, inventory_position
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "warehouse_inventory", "code": "W01:INV001"}
```

```json 响应
{"ok": true, "archive": "warehouse_inventory", "code": "W01:INV001", "ufts": "1234567",
 "fields": {"CWhCode": "W01", "cInvCode": "INV001", "iTopSum": "100", "iLowSum": "10"}}
```

按编码排序分页列出发运方式、付款条件或对照记录。

```op
POST archives/list
archive: shipping_choice, pay_condition, voucher_rd_style, warehouse_inventory, inventory_position
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "warehouse_inventory", "code_prefix": "W01:"}
```

```json 响应
{"ok": true, "archive": "warehouse_inventory",
 "items": [{"code": "W01:INV001", "name": "INV001", "class_code": "W01", "ufts": "1234567"}],
 "watermark": "1234567"}
```

批量读取见 [批量读取](overview.md#get-many)。

## 新增 {#create}

新增发运方式、付款条件或对照记录。

```op
POST archives/create
archive: shipping_choice, pay_condition, voucher_rd_style, inventory_position
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "pay_condition", "code": "001",
 "fields": {"creditdays": 30, "discountdays1": 10, "discountrate1": 2}}
```

```json 响应
{"ok": true, "archive": "pay_condition", "code": "001"}
```

`fields` 用下列标签。编码由 `code` 给出，不能写在 `fields` 里。

| `archive` | 标签（表列） | 说明 |
| --- | --- | --- |
| `shipping_choice` | `name`（`cSCName`）、`cscenname`（`cSCEnName`） | `name` 必填 |
| `pay_condition` | `creditdays`、`discountdays1`–`4`、`discountrate1`–`4`、`maxdiscountdays` | 信用天数 `creditdays` 缺省 0；名称 `cPayName` 由 U8 按这些值生成（如 `2/10,n/30`），不能设置 |
| `voucher_rd_style` | `cvrrcode`（收类别）、`cvrscode`（发类别） | 至少给一个；U8 要求是收发方向相符的末级收发类别；不收 `template` |
| `inventory_position` | `iprior`（优先顺序） | `iprior` 必填，同一存货内不能重复；货位由 U8 要求是末级；不收 `template` |

## 修改 {#update}

修改发运方式或付款条件，只改 `fields` 里列出的标签，其余当前值由桥补发。付款条件的名称随之由 U8 重新生成。

```op
POST archives/update
archive: shipping_choice, pay_condition
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "pay_condition", "code": "001",
 "fields": {"creditdays": 45}}
```

```json 响应
{"ok": true, "archive": "pay_condition", "code": "001"}
```

## 删除 {#delete}

删除发运方式、付款条件或对照记录。

```op
POST archives/delete
archive: shipping_choice, pay_condition, voucher_rd_style, inventory_position
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "inventory_position", "code": "INV001:P01"}
```

```json 响应
{"ok": true, "archive": "inventory_position", "code": "INV001:P01", "deleted": true}
```

- 发运方式、付款条件被客户、供应商档案或单据引用时 409 `state_mismatch`。
