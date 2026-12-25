---
title: 存货与计量单位
summary: 存货、存货分类、计量单位、计量单位组、客户存货对照和批次档案。
types:
archives: inventory, inventory_class, unit, unit_group, customer_inventory, vendor_inventory, batch_property
---

本页的档案共用 [档案通用操作](overview.md) 的路由和规则。存货、存货分类、计量单位、计量单位组、客户存货对照都经 U8 EAI 写入；客户存货对照的修改、删除例外，走受控 SQL。

## 读取与列表 {#read}

| `archive` | 编码 | `class_code` | `changed_since` | 说明 |
| --- | --- | --- | --- | --- |
| `inventory` | 存货编码 | 存货分类 | 支持 | EAI 标签加扩展属性；整行另有 `end_date`、`disabled`、`batch_managed`、`shelf_life_managed` |
| `inventory_class` | 分类编码 | 无 | 支持 | EAI 标签 |
| `unit` | 计量单位编码 `cComunitCode`，1 到 35 个字符 | 计量单位组 | 支持 | 表列名 |
| `unit_group` | 计量单位组编码 `cGroupCode`，1 到 35 个字符 | 无 | 支持 | 表列名 |
| `customer_inventory` | `<客户编码>:<存货编码>`（20、60） | 客户 | 支持 | 表列名；读取权限 `AS1204Q` 或 `AS1204E`，按客户和存货的记录权限（`get` 分别判断两段） |
| `vendor_inventory` | `<供应商编码>:<存货编码>:<供应类型>`（20、60、1） | 供应商 | 支持 | 表列名；读取权限 `AS120102` 或 `AS120101`，按供应商和存货的记录权限（`get` 分别判断两段） |

按编码读取一条存货、存货分类、计量单位、计量单位组、客户存货对照或供应商存货对照档案。

```op
POST archives/get
archive: inventory, inventory_class, unit, unit_group, customer_inventory, vendor_inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "inventory", "code": "I0001"}
```

```json 响应
{"ok": true, "archive": "inventory", "code": "I0001",
 "fields": {"name": "示例存货", "fbuyexcess": "5", "bbatchcreate": "0"}}
```

- 存货的 `fields` 含全部扩展属性（见 [扩展属性](#inventory-sub)），值都是字符串（bit 为 `"0"` / `"1"`），NULL 的列不返回。

按编码排序分页列出存货、存货分类、计量单位、计量单位组、客户存货对照或供应商存货对照档案，可按前缀、名称、增量过滤。

```op
POST archives/list
archive: inventory, inventory_class, unit, unit_group, customer_inventory, vendor_inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "unit", "code_prefix": "0"}
```

```json 响应
{"ok": true, "archive": "unit",
 "items": [{"code": "01", "name": "示例单位", "class_code": "01", "ufts": "1234567"}],
 "watermark": "1234567"}
```

- 列表项的键、翻页和增量见 [列表](overview.md#list)。`customer_inventory` 的 `code_prefix` 按整串匹配，例如 `C900001:` 只列这个客户的对照。
- 已知限制：U8 的唯一索引是（客户、存货、客户存货编码），同一客户同一存货可以有几条客户存货编码不同的对照，而 API 的编码只有两段。有重复时 `get` 只返回其中一条，`list` 都列出但编码相同，恰好落在页边界时下一页会跳过同编码的另一条。

批量读取同一类存货、存货分类、计量单位、计量单位组、客户存货对照或供应商存货对照档案的 1 到 20 条。

```op
POST archives/get_many
archive: inventory, inventory_class, unit, unit_group, customer_inventory, vendor_inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "unit", "codes": ["01", "99"]}
```

```json 响应
{"ok": true, "archive": "unit", "items": [{"ok": true, "archive": "unit", "code": "01", "fields": {"cComunitName": "示例单位"}}, {"code": "99", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

- 请求、响应和错误规则见 [批量读取](overview.md#get-many)。

## 存货 {#inventory}

### 新增 {#inventory-create}

新增一个存货，必须带 `template`。

```op
POST archives/create
archive: inventory
```

<!-- archive-fields inventory -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "inventory", "code": "I0002",
 "template": "I0001", "fields": {"name": "示例存货乙", "start_date": "2026-01-01"}}
```

```json 响应
{"ok": true, "archive": "inventory", "code": "I0002"}
```

- 功能权限「存货档案编辑」`AS009`（U8 里新增和修改是同一个权限），没有 403 `no_permission`「没有存货档案新增权限」；预演同样检查。
- 存货编码和 `template` 最长 60 个字符。
- `template` 是已有存货编码：桥先按它读出全部表头，再用 `code`、`name`、`start_date` 和 `fields` 覆盖。必须有 `name`。
- 成功后桥在新连接上核对调用方给的每个扩展标签都已落库；没写进去的返回 502 `u8_fields_ignored`，见 [扩展属性](#inventory-sub)。
- 编码已存在 409「档案编码已存在」。

### 修改 {#inventory-update}

修改存货，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "inventory", "code": "I0002",
 "fields": {"name": "示例存货丙", "fbuyexcess": 10}}
```

```json 响应
{"ok": true, "archive": "inventory", "code": "I0002"}
```

- 至少改一个字段，不能改编码。桥发整条记录（当前值打底，再用 `fields` 覆盖）。可写标签同新增。
- 扩展标签的校验和 502 `u8_fields_ignored` 同新增。

### 删除 {#inventory-delete}

删除存货。

```op
POST archives/delete
archive: inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "inventory", "code": "I0002"}
```

```json 响应
{"ok": true, "archive": "inventory", "code": "I0002", "deleted": true}
```

- 已被单据使用的存货由 U8 拒绝，409 `u8_rejected`。

### 扩展属性 {#inventory-sub}

存货的采购、批次、质量、定价自由项、标准成本等属性是扩展属性，标签与 U8 列名相同（不分大小写，桥按小写发送和返回）。

- `get` 的 `fields` 返回全部 113 个扩展属性（其中 78 个可写，35 个只读），值都是字符串，值为 NULL 的不返回。
- 可写的扩展标签就在 [新增](#inventory-create) 的字段表里，含成组的批次属性（`bbatchproperty1`–`10`）、可控自由项范围（`bcontrolfreerange1`–`10`）和各类价格自由项（`bpurpricefree1`–`10` 等）。
- 扩展标签只发调用方给出的，不从 `template`、不从当前值带。
- 值按列类型校验，不收空串，不符返回 400：
  - bit 收布尔或 0 / 1。
  - 整数、smallint（-32768 到 32767）收十进制整数。
  - 浮点收十进制小数，最多 15 位有效数字。
- 批次档案标志 `bbatchcreate` 和批次属性只在存货启用批次管理时写入，`iexpiratdatecalcu` 只在启用保质期管理时写入。
- U8 的存货 EAI 对不认的标签、被其他列压住的值不报错也不写入（例如 `bbatchcreate` 为 0 时批次属性恒为 0）。

只读的扩展属性共 35 个（含 8 个标准成本列和部分 U8 内部控制列），写入 400「不能设置字段 x」；完整名单见页末「U8 实现」或 `meta` 的 `archives`。

没写进去的字段返回 502 `u8_fields_ignored`「档案已保存，但 U8 未写入以下字段：…」，`error.detail.fields` 是 `{标签: {"sent": 请求值, "stored": 库里的值}}`：

```json
{"error": {"code": "u8_fields_ignored", "message": "档案已保存，但 U8 未写入以下字段：bbatchproperty1", "retryable": false,
 "detail": {"fields": {"bbatchproperty1": {"sent": 1, "stored": 0}}}}}
```

此时存货已经保存：新增请求不要重发，用 `get` 核对；需要撤销时调用 `archives/delete`。

## 存货分类 {#inventory-class}

存货分类经 U8 EAI 写入，规则同 [通用操作](overview.md#create)。

### 新增 {#inventory-class-create}

新增存货分类。

```op
POST archives/create
archive: inventory_class
```

<!-- archive-fields inventory_class -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "inventory_class", "code": "01",
 "fields": {"name": "示例分类"}}
```

```json 响应
{"ok": true, "archive": "inventory_class", "code": "01"}
```

- 必须有 `name`；编码已存在 409「档案编码已存在」。

### 修改 {#inventory-class-update}

修改存货分类，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: inventory_class
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "inventory_class", "code": "01",
 "fields": {"name": "示例分类乙"}}
```

```json 响应
{"ok": true, "archive": "inventory_class", "code": "01"}
```

- 不能改编码。

### 删除 {#inventory-class-delete}

删除存货分类。

```op
POST archives/delete
archive: inventory_class
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "inventory_class", "code": "01"}
```

```json 响应
{"ok": true, "archive": "inventory_class", "code": "01", "deleted": true}
```

- 已被引用的由 U8 拒绝，409 `u8_rejected`。

## 计量单位 {#unit}

计量单位 `unit` 属于某个计量单位组。写入的校验都在调用 U8 之前做：请求不对 400，库里的状态不允许 409 `state_mismatch`；U8 自己拒绝 409 `u8_rejected` 带原文。功能权限 `AS032M`（新增、修改、删除），没有 403 `no_permission`。

### 新增 {#unit-create}

新增计量单位。

```op
POST archives/create
archive: unit
```

<!-- archive-fields unit -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "unit", "code": "02",
 "fields": {"name": "示例单位二", "group_code": "01", "changerate": 12}}
```

```json 响应
{"ok": true, "archive": "unit", "code": "02"}
```

- 编码 `cComunitCode`，最长 35；必填 `name`、`group_code`（计量单位组必须存在）。`SerialNum` 缺省取组里最大序号 + 1。
- 无换算组的单位都是主计量单位，不能给 `changerate`、`main_flag=0`（400），桥补 `main_flag=1`。
- 固定 / 浮动换算组，组里还没有主计量单位：新单位即主计量单位（`main_flag=1`、`changerate=1`，给了别的值 400）。
- 固定 / 浮动换算组，组里已有主计量单位：新单位只能是辅计量单位，`changerate` 必填且大于 0；给 `main_flag=1` 返回 400。
- 可选 `template`（已有计量单位编码），不复制主计量单位标志、序号、条码、对应存货。

### 修改 {#unit-update}

修改计量单位，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: unit
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "unit", "code": "02",
 "fields": {"changerate": 10}}
```

```json 响应
{"ok": true, "archive": "unit", "code": "02"}
```

- 不能改 `group_code`、`main_flag`（400）；只有换算组的辅计量单位能改 `changerate`，已被存货使用时 409。

### 删除 {#unit-delete}

删除计量单位。

```op
POST archives/delete
archive: unit
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "unit", "code": "02"}
```

```json 响应
{"ok": true, "archive": "unit", "code": "02", "deleted": true}
```

- 被存货的任一计量单位列（主计量、辅计量、采购、销售、库存、成本、生产、零售）引用时 409；换算组的主计量单位在组里还有其他单位时 409。

## 计量单位组 {#unit-group}

功能权限 `AS032M`。校验分层同 [计量单位](#unit)。

### 新增 {#unit-group-create}

新增计量单位组。

```op
POST archives/create
archive: unit_group
```

<!-- archive-fields unit_group -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "unit_group", "code": "02",
 "fields": {"name": "示例单位组", "type": 1}}
```

```json 响应
{"ok": true, "archive": "unit_group", "code": "02"}
```

- 编码 `cGroupCode`，最长 35；必填 `name`、`type`（0 无换算、1 固定换算、2 浮动换算，其他 400）。
- U8 只允许一个无换算组：新增或改成 `type=0` 而已有别的无换算组时 409 `state_mismatch`「计量单位分组最多只能有一个无换算单位组！」。

### 修改 {#unit-group-update}

修改计量单位组，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: unit_group
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "unit_group", "code": "02",
 "fields": {"name": "示例单位组乙"}}
```

```json 响应
{"ok": true, "archive": "unit_group", "code": "02"}
```

- 组里已有计量单位时不能改 `type`（409）。

### 删除 {#unit-group-delete}

删除计量单位组。

```op
POST archives/delete
archive: unit_group
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "unit_group", "code": "02"}
```

```json 响应
{"ok": true, "archive": "unit_group", "code": "02", "deleted": true}
```

- 组里有计量单位、或被存货档案引用时 409 `state_mismatch`「档案 X 已被…使用，不能删除」。

## 客户存货对照 {#customer-inventory}

客户存货对照 `customer_inventory` 的编码是 `<客户编码>:<存货编码>`（20、60）。新增走 EAI；修改、删除由桥直接写表：U8 的 EAI 不提供修改（`edit` 回「…不提供修改功能！」），它的删除会把同一客户、存货的各条对照一起删掉。不收 `template`。

功能权限（没有 403 `no_permission`）：新增 `AS1204A`，修改 `AS1204E`，删除 `AS1204D`；另按客户、存货的数据权限判断编码的两段。

### 新增 {#customer-inventory-create}

新增客户存货对照。

```op
POST archives/create
archive: customer_inventory
```

<!-- archive-fields customer_inventory -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_inventory", "code": "C900001:I0001",
 "fields": {"ccusinvname": "示例客户存货名称", "ccusinvcode": "CI-001"}}
```

```json 响应
{"ok": true, "archive": "customer_inventory", "code": "C900001:I0001"}
```

- 必填 `ccusinvname`；客户、存货必须存在（400）。同一（客户、存货）已有任一条对照 409「档案编码已存在」。
- 同一客户的不同存货可以用同一个客户存货编码 `ccusinvcode`（U8 的 EAI 新增也接受，桥不另查）。

### 修改 {#customer-inventory-update}

修改客户存货对照，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: customer_inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_inventory", "code": "C900001:I0001",
 "fields": {"ccusinvname": "示例客户存货名称乙", "cdtaql": ""}}
```

```json 响应
{"ok": true, "archive": "customer_inventory", "code": "C900001:I0001"}
```

- `fields` 只收下列标签，其他标签（含编码两段 `ccuscode`、`cinvcode`）400：
  - 文本：`ccusinvcode`（最长 40）、`ccusinvname`（最长 100）、`cdtunit`（最长 35）、`cdtaql`（最长 20）、`crulecode`（最长 20）。
  - smallint：`iteststyle`、`idtmethod`、`idtstyle`、`idtlevel`。
  - 小数：`fdtrate`、`fdtnum`；布尔：`boutinvdt`。
- 文本、数值列可空，传空串清为 NULL；`ccusinvname` 和 `boutinvdt` 不能清。
- 同一（客户、存货）有几条客户存货编码不同的对照时 409 `state_mismatch`，请在 U8 客户端维护。预演 `rollback`。

### 删除 {#customer-inventory-delete}

删除客户存货对照。

```op
POST archives/delete
archive: customer_inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_inventory", "code": "C900001:I0001"}
```

```json 响应
{"ok": true, "archive": "customer_inventory", "code": "C900001:I0001", "deleted": true}
```

- 同一（客户、存货）有几条客户存货编码不同的对照时 409 `state_mismatch`，一条也不删，请在 U8 客户端维护。记录不存在 404 `not_found`。预演 `rollback`。

<details markdown="1"><summary>U8 实现</summary>

- 扩展属性存在表 `Inventory_Sub`；`bas_part`（物料档案的自由项组合行）不写。
- 35 个只读列（含 U8 导入样式表里有、但存货 EAI 不写的列）：`bCheckSubitemCost`、`bConsiderFreeStock`、`bCoupon`、`bFeatureMatch`、`bImport`、`bIsAttachFile`、`bMaintenance`、`bProcessMaterial`、`bProcessProduct`、`bProduceByFeatureAllocate`、`bStoreCard`、`bSuitRetail`、`bX64`、`cInvAppDocNo`、`fMaterialCost`、`fProcessCost`、`fRoundFactor`、`iCalcStartingPoint`、`iMaintenanceCycle`、`iMaintenanceCycleUnit`、`iNearRejectDays`、`dInvCreateDatetime`、`iPlanCheckDay`、`iMaterialsCycle`、`iTimeBucketId`、`bSCkeyProjections`、`iRequireTrackStyle`，以及 8 个标准成本列（`fCurLLaborCost`、`fCurLVarManuCost`、`fCurLFixManuCost`、`fCurLOMCost`、`fNextLLaborCost`、`fNextLVarManuCost`、`fNextLFixManuCost`、`fNextLOMCost`）。
- `Inventory_Sub` 的 113 列由 RsXml 表头里的 14 列、导入样式表里的 64 个可写列和 35 个只读列组成。
- EAI 对照文件（RsXml）与根标签：存货 `inventoryxmlrs.xml`（`inventory`，表 `Inventory`、`Inventory_Sub`）、存货分类 `InventoryClassXmlRs.xml`（`inventoryclass`）、计量单位 `UnitXmlRs.xml`（`unit`，表 `ComputationUnit`）、计量单位组 `UnitGroupXmlRs.xml`（`unitgroup`，表 `ComputationGroup`）、客户存货对照 `CusInvContraposeXmlRs.xml`（`cusinvcontrapose`，表 `CusInvContrapose`）。经 `U8SrvTrans.IClsCommon.Transact` 提交，修改发整条记录（`proc=diffedit`）。
- 可写标签：计量单位 `name`、`group_code`、`main_flag`、`changerate`、`portion`、`SerialNum`、`barcode`、`censingular`、`cenplural`、`cunitrefinvcode`；计量单位组 `name`、`type`、`cgrprelinvcode`；客户存货对照 `ccusinvcode`、`ccusinvname` 和检验相关标签。客户存货对照的编码新增时拆成 `ccuscode`、`cinvcode` 发送。
- 存货新增、修改成功后，桥在新连接上核对调用方给的每个 `Inventory_Sub` 标签都已落库（数值按数值比，float 列按双精度比）。
- 客户存货对照的修改、删除是受控 SQL。修改：一个事务里 `UPDLOCK, HOLDLOCK` 数出该编码的行（0 行 404），只 `UPDATE` 调用方给的非主键列，事务内读回核对、提交后新连接再读回核对，不符 504 `outcome_unknown`。`meta` 的 `updatable` 为 true。
- 引用检查：计量单位组查计量单位、存货档案；计量单位查存货的各计量单位列。

</details>

## 供应商存货对照 {#vendor-inventory}

供应商存货对照 `vendor_inventory` 的编码是 `<供应商编码>:<存货编码>:<供应类型>`（20、60、1）。供应类型：`1` 采购、`2` 委外、`3` 进口；U8 按供应商档案的货物、委外、国外属性限定可用的供应类型。新增走 EAI；修改、删除由桥直接写表：U8 的 EAI 不提供修改，它的删除会把同一供应商、存货的各供应类型一起删掉。不收 `template`。

功能权限（没有 403 `no_permission`）：新增、修改、删除都是 `AS120101`；另按供应商、存货的数据权限判断编码的前两段。

### 新增 {#vendor-inventory-create}

新增供应商存货对照。

```op
POST archives/create
archive: vendor_inventory
```

<!-- archive-fields vendor_inventory -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "vendor_inventory", "code": "S900001:I0001:1",
 "fields": {"cveninvname": "示例供应商存货名称", "cveninvcode": "VI-001", "fmaxsuppnum": 100}}
```

```json 响应
{"ok": true, "archive": "vendor_inventory", "code": "S900001:I0001:1"}
```

- 供应商、存货必须存在（400）。同一供应商、存货、供应类型已有对照 409「档案编码已存在」；供应类型与供应商属性不符时 409 `u8_rejected`，带 U8 原文。

### 修改 {#vendor-inventory-update}

修改供应商存货对照，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: vendor_inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "vendor_inventory", "code": "S900001:I0001:1",
 "fields": {"cveninvname": "示例供应商存货名称乙", "fquota": 40, "cdtaql": ""}}
```

```json 响应
{"ok": true, "archive": "vendor_inventory", "code": "S900001:I0001:1"}
```

- `fields` 只收下列标签，其他标签（含编码三段 `cvencode`、`cinvcode`、`isuppproperty`）400：
  - 文本：`cveninvcode`（最长 40）、`cveninvname`（最长 100）、`cquanlity`（最长 255）、`cdepcode`（末级部门）、`cpersoncode`、`cdtunit`（最长 35）、`cdtaql`（最长 20）、`crulecode`（最长 20）。
  - 整数：`fadvdate`、`iqtmethod`、`iteststyle`、`idtmethod`、`idtstyle`、`idtlevel`。
  - 小数：`fquota`、`ftotalquota`、`ffinishrateup`、`fmaxsuppnum`、`fminsuppnum`、`fsupplybatch`、`ftopcost`、`fdtrate`、`fdtnum`。
- 各列可空，传空串清为 NULL。预演 `rollback`。

### 删除 {#vendor-inventory-delete}

删除供应商存货对照。

```op
POST archives/delete
archive: vendor_inventory
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "vendor_inventory", "code": "S900001:I0001:1"}
```

```json 响应
{"ok": true, "archive": "vendor_inventory", "code": "S900001:I0001:1", "deleted": true}
```

- 只删编码指定的那一条，同一供应商、存货的其他供应类型保留。记录不存在 404 `not_found`。预演 `rollback`。

## 批次档案 {#batch-property}

`batch_property` 是批次档案（`AA_BatchProperty`），每条对应一个存货、批号和自由项组合。只能修改批次属性，不能新增、删除。

- 编码：`<存货编码>:<批号>[:<自由项1>…:<自由项n>]`，末尾的空自由项省略；段内的冒号写成 `\:`，反斜杠写成 `\\`。
- `fields` 的键为表列名，值均为字符串。数据库 NULL 不返回，空字符串保留。批次属性 `cBatchProperty1`–`5` 为数值属性，`6`–`9` 为文本属性，`10` 为日期属性；另有 `cInvCode`、`cBatch`、`cFree1`–`10`。属性名称按账套的自定义项设置取，用 `meta/fields`（`archive` 为 `batch_property`）查询。
- 列表项的 `name` 是批号，`class_code` 是存货编码。`code_prefix` 写 `<存货编码前缀>` 或 `<存货编码>:<批号前缀>`（冒号前的存货编码不能空，冒号后可空），`name_like` 按批号匹配。`changed_since` 按本表的 `pubufts`。
- 读取权限「批次档案查询」`AS703Q`，修改权限 `AS703E`，都按存货的记录权限。

修改批次属性（经 U8 的档案组件，与 U8「批次档案」界面相同；修改记录按账套的日志设置写）。

```op
POST archives/update
archive: batch_property
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "batch_property", "code": "I0001:DEMO-001",
 "fields": {"cBatchProperty6": "文本B"}}
```

```json 响应
{"ok": true, "archive": "batch_property", "code": "I0001:DEMO-001"}
```

- 只能写文本属性 `cBatchProperty6`–`9`，且存货启用了该属性（否则 400，清空不受限）。长度、必输和合法性检查按账套「批次属性」自定义项设置。空串清空。数值属性 `1`–`5` 和日期属性 `10` 只读：U8 的档案组件回成功但不保存，写这些属性回 400。
- 行不存在 404（批次属性行由 U8 在单据保存时生成）；同一编码多行 409。
- U8 组件明确拒绝 409 `u8_rejected`；组件执行出错，或提交后回读十个批次属性与预期不一致，504 `outcome_unknown`（先读取核对）。预演 `validate`。
- 报文带当前行的批次属性打底，修改执行期间在 U8 客户端对同一行其他批次属性的改动可能被覆盖。

按编码读取一条批次档案。

```op
POST archives/get
archive: batch_property
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "batch_property", "code": "I0001:DEMO-001"}
```

```json 响应
{"ok": true, "archive": "batch_property", "code": "I0001:DEMO-001",
 "fields": {"cInvCode": "I0001", "cBatch": "DEMO-001", "cBatchProperty6": "文本A"}, "ufts": "1234567"}
```

按存货、批号、自由项排序分页列出批次档案。

```op
POST archives/list
archive: batch_property
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "batch_property", "code_prefix": "I0001:", "changed_since": "1234000"}
```

```json 响应
{"ok": true, "archive": "batch_property",
 "items": [{"code": "I0001:DEMO-001", "name": "DEMO-001", "class_code": "I0001", "ufts": "1234567"}],
 "next": null, "watermark": "1234600"}
```

批量读取 1 到 20 条批次档案。

```op
POST archives/get_many
archive: batch_property
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "batch_property", "codes": ["I0001:DEMO-001", "I0001:DEMO-002"]}
```

```json 响应
{"ok": true, "archive": "batch_property", "items": [{"ok": true, "archive": "batch_property", "code": "I0001:DEMO-001", "fields": {"cBatch": "DEMO-001"}}, {"code": "I0001:DEMO-002", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

