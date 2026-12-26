---
title: 仓库、货位与收发类别
summary: 仓库、货位和收发类别档案。
types:
archives: warehouse, position, rd_style
---

本页的档案共用 [档案通用操作](overview.md) 的路由和规则，都经 U8 EAI 写入。货位、收发类别按 U8 编码方案分级。

## 读取与列表 {#read}

| `archive` | 编码 | `class_code` | `changed_since` | 读取权限 | 说明 |
| --- | --- | --- | --- | --- | --- |
| `warehouse` | 仓库编码 | 所属部门 | 支持 | — | EAI 标签；整行另有 `end_date`、`disabled`、`bin_managed`（启用货位管理） |
| `position` | 货位编码 `cPosCode`，1 到 20 个字符 | 所属仓库 | 支持 | `AS030Q` 或 `AS030` | 表列名；整行另有 `leaf`（末级货位）；货位数据权限不展开，也不按仓库的数据权限过滤 |
| `rd_style` | 收发类别编码 `cRdCode`，1 到 5 个字符 | 无 | 支持 | `AS016Q` 或 `AS016`；按收发类别的记录权限 | 表列名 |

按编码读取一条仓库、货位、收发类别。

```op
POST archives/get
archive: warehouse, position, rd_style
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "position", "code": "01"}
```

```json 响应
{"ok": true, "archive": "position", "code": "01", "ufts": "1234567",
 "fields": {"cPosCode": "01", "cPosName": "示例货位", "cWhCode": "W01"}}
```

按编码排序分页列出仓库、货位、收发类别，可按前缀、名称、增量过滤。

```op
POST archives/list
archive: warehouse, position, rd_style
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "position", "code_prefix": "0", "limit": 2}
```

```json 响应
{"ok": true, "archive": "position",
 "items": [{"code": "01", "name": "示例货位", "class_code": "W01", "ufts": "1234567", "leaf": true}],
 "watermark": "1234567"}
```

- 列表项的键、翻页和增量见 [列表](overview.md#list)。

批量读取同一类仓库、货位、收发类别的 1 到 20 条。

```op
POST archives/get_many
archive: warehouse, position, rd_style
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "warehouse", "codes": ["W01", "W99"]}
```

```json 响应
{"ok": true, "archive": "warehouse", "items": [{"ok": true, "archive": "warehouse", "code": "W01", "fields": {"name": "示例仓库"}}, {"code": "W99", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

- 请求、响应和错误规则见 [批量读取](overview.md#get-many)。

## 仓库 {#warehouse}

仓库经 U8 EAI 写入，规则同 [通用操作](overview.md#create)。

### 新增 {#warehouse-create}

新增仓库。

```op
POST archives/create
archive: warehouse
```

<!-- archive-fields warehouse -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "warehouse", "code": "W01",
 "fields": {"name": "示例仓库"}}
```

```json 响应
{"ok": true, "archive": "warehouse", "code": "W01"}
```

- 必须有 `name`；编码已存在 409「档案编码已存在」。

### 修改 {#warehouse-update}

修改仓库，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: warehouse
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "warehouse", "code": "W01",
 "fields": {"name": "示例仓库乙"}}
```

```json 响应
{"ok": true, "archive": "warehouse", "code": "W01"}
```

- 至少改一个字段，不能改编码。

### 删除 {#warehouse-delete}

删除仓库。

```op
POST archives/delete
archive: warehouse
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "warehouse", "code": "W02"}
```

```json 响应
{"ok": true, "archive": "warehouse", "code": "W02", "deleted": true}
```

- 已被单据使用的仓库由 U8 拒绝，409 `u8_rejected`。

## 货位 {#position}

分级档案，编码按 U8 编码方案（例如 `2222`、`122`）分级：

- 编码长度须落在某一级末尾（否则 400）；第 2 级起上级必须存在（400）。
- 上级是末级且已被使用时 409。
- 级次、末级标志按编码计算；新增下级后上级的末级标志由 U8 维护。
- 功能权限 `AS030`（新增、修改、删除），没有 403 `no_permission`。
- 校验在调用 U8 之前做：请求无效 400，库里的状态不允许 409 `state_mismatch`。

### 新增 {#position-create}

新增货位。

```op
POST archives/create
archive: position
```

<!-- archive-fields position -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "position", "code": "01",
 "fields": {"name": "示例货位", "warehouse_code": "W01"}}
```

```json 响应
{"ok": true, "archive": "position", "code": "01"}
```

- 必填 `name`、`warehouse_code`；仓库必须启用货位管理（400）。`grade`、`end_flag` 不能写。
- 上级货位必须在同一仓库（400）；上级已有存货记录（货位存量、货位出入库记录、存货的默认货位、存货货位对照）时不能建下级（409）。
- 可选 `template`（已有货位编码），不复制条码和备注。

### 修改 {#position-update}

修改货位，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: position
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "position", "code": "01",
 "fields": {"remark": "示例备注"}}
```

```json 响应
{"ok": true, "archive": "position", "code": "01"}
```

- 修改不能换仓库（400）。

### 删除 {#position-delete}

删除货位。

```op
POST archives/delete
archive: position
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "position", "code": "01"}
```

```json 响应
{"ok": true, "archive": "position", "code": "01", "deleted": true}
```

- 有下级、或有存货记录时不能删除（409）。

## 收发类别 {#rd-style}

分级档案，规则同 [货位](#position) 的分级部分。功能权限 `AS016`（新增、修改、删除，只查功能权限）。

### 新增 {#rd-style-create}

新增收发类别。

```op
POST archives/create
archive: rd_style
```

<!-- archive-fields rd_style -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "rd_style", "code": "1",
 "fields": {"name": "示例入库", "rsflag": 1}}
```

```json 响应
{"ok": true, "archive": "rd_style", "code": "1"}
```

- 编码最长 5，按编码方案分级。必填 `name`；一级须另传 `rsflag`（1 收、0 发）。`sort`、`end_flag` 不能写。
- `rsflag` 下级没给时取上级的，给了必须与上级相同（400）；一级必须给（400）。

### 修改 {#rd-style-update}

修改收发类别，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: rd_style
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "rd_style", "code": "1",
 "fields": {"name": "示例入库乙", "oppsubject_code": "1001"}}
```

```json 响应
{"ok": true, "archive": "rd_style", "code": "1"}
```

- 至少改一个字段，不能改编码。

### 删除 {#rd-style-delete}

删除收发类别。

```op
POST archives/delete
archive: rd_style
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "rd_style", "code": "1"}
```

```json 响应
{"ok": true, "archive": "rd_style", "code": "1", "deleted": true}
```

- 有下级时不能删除（409）。被引用时 409 `state_mismatch`「档案 X 已被…使用，不能删除」：采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库单，发货单、销售发票、领料申请单，采购类型、销售类型。U8 自身亦可能拒绝更多引用（409 `u8_rejected`）。

<details markdown="1"><summary>U8 实现</summary>

- EAI 对照文件与根标签：仓库 `WarehouseXmlRs.xml`（`warehouse`，表 `Warehouse`），货位 `PositionXmlRs.xml`（`position`，表 `Position`），收发类别 `ReceiveSendTypeXmlRs.xml`（`receivesendtype`，表 `Rd_Style`）。经 `U8SrvTrans.IClsCommon.Transact` 提交，修改发整条记录（`proc=diffedit`）。
- 货位可写标签：`name`、`warehouse_code`、`maxcubage`、`maxweight`、`remark`、`barcode`。收发类别可写标签：`name`、`rsflag`、`oppsubject_code`。
- 货位引用检查：货位存量、货位出入库记录、存货的默认货位、存货货位对照。

</details>
