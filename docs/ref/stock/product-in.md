---
title: 产成品入库单
summary: 生产完工产品入库，参照生产订单、产品检验单或产品不良品处理单生成，也可无来源录入。
types: product_in
---

产成品入库单记录生产完工产品入库，登录子系统为库存（`ST`）。可[参照生单](#generate)，也可[无来源新增](#create)。

可改的内容按来源区分，见[修改](#update)。已指定货位的单据可[取消货位](position-adjust.md#position-clear)。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

读取一张产成品入库单的表头、表体和审核状态。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: product_in
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "product_in", "id": 1000123}
```

```json 响应
{"ok": true, "type": "product_in", "id": 1000123, "code": "0000000123",
 "head": {"cwhcode": "W01", "crdcode": "101"},
 "lines": [{"cinvcode": "I0001", "iquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见[读取](../../guide/vouchers.md#load)。该类型没有额外响应键。
- 参照合并检验的产品检验单入库时，来源行 id 取自检验单读取响应的 `merge_sources`，见[检验单读取](../quality/check.md#load)。
- 序列号管理的存货每行另带 `serials`，见[序列号](../../guide/vouchers.md#serials)。
- 表头另带总账凭证号 `cpzid`，表体另带行版本 `rowufts`（账套表里有供应商列时另带 `chvencode`），见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出产成品入库单。

```op
POST vouchers/list
type: product_in
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "product_in", "limit": 20}
```

```json 响应
{"ok": true, "items": [{"id": 1000123, "code": "0000000123"}], "next": null, "watermark": "…"}
```

- 过滤条件、分页和增量读取见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

无来源新增一张未审核的产成品入库单（来源为库存，业务类型「成品入库」）。表头 `red: true` 新增红字单（退回），行数量填正数，接口写负数。

```op
POST vouchers/create
type: product_in
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "product_in",
 "head": {"cwhcode": "W01", "crdcode": "101"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "cbatch": "B001"}]}
```

```json 响应
{"ok": true, "type": "product_in", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 必填：表头 `cwhcode`、`crdcode`（入库类末级收发类别）；每行 `cinvcode`、`iquantity`。
- 批次、货位、项目的规则同[无来源材料出库](material-out.md#create)；保质期管理的存货 `409`。
- 存货须有「自制」属性，否则 U8 拒绝：`409 u8_rejected`「存货[…]不是自制属性存货，不能录入」。
- 不关联生产订单，不回写订单行合格入库量。
- 序列号管理的存货可在行上填 `serials`（个数等于数量；红字的须在库），见[序列号](../../guide/vouchers.md#serials)。

## 修改 {#update}

修改未审核的产成品入库单，支持改备注、项目、自定义项、增减数量、新增来源行与删行（至少留一行）。来源为库存的单据可自由修改，规则同[无来源材料出库](material-out.md#update)，没有「必有订单」限制。库存选项 `ST.bOverMPIn` 关闭时增加后不能超过来源剩余，打开时由 U8 判断。来源为产品不良品处理单的，数量不能改，也不能删行。

```op
POST vouchers/update
type: product_in
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "product_in", "id": 1000123,
 "head": {"cmemo": "补录"},
 "lines": [{"op": "update", "line_id": 900000011, "iquantity": 8}]}
```

```json 响应
{"ok": true, "type": "product_in", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

行操作、`line_id` 和通用拒绝条件见[修改](../../guide/vouchers.md#update)、[行操作](../../guide/vouchers.md#lines)。

| 来源 | 能否修改 |
| --- | --- |
| 产品检验单（普通或合并检验） | 可增减数量（`ST.bOverMPIn` 关闭时不超过检验单 / 合并来源剩余，超限 `409`）、删行（至少留一行）；保存后核对检验单 `FsumQuantity`、合并来源 `FSUMQUANTITY`（如有）与订单行 `QualifiedInQty` |
| 生产订单 | 可增减数量（`ST.bOverMPIn` 关闭时不超过订单行剩余，超限 `409`）、删行（至少留一行）；保存后核对订单行 `QualifiedInQty` |
| 产品不良品处理单 | 可改备注、项目、自定义项和序列号；改数量或删行 `400` 参照不良品处理单的入库单不能改数量（给与现在相同的数量不算修改） |

- 新增行：行 `{"op": "add", "source_line_id": …, "iquantity": 5}`，另可带 `cbatch`、`cposition`（或 `positions`）、`cbmemo`、项目和 `cdefine22`–`cdefine37`。来源可以是本单还没有引用的单据，校验同[参照生单](#generate)。
  - 来源为生产订单：`source_line_id` 是订单行 `MoDId`。
  - 来源为产品检验单：非合并检验填检验单 `ID`；合并检验填合并来源 `AUTOID`，并用 `source_id` 填检验单 `ID`（没填或不是有效主键时 `400`，`field` 为 `lines.<i>.source_id`）。同一来源行只能新增一次。
  - 新增或删除行后，表头订单号按修改后的行重算：各行不再是同一张订单时清空，只剩一张订单时补上。
  - 来源为产品不良品处理单的不能新增行（`400`）。
- 库存选项「允许超生产订单入库」（`ST.bOverMPIn`）关闭时，合并检验的行同时核对该来源和整张检验单的剩余可入库数量，与参照生单相同，超过时 `409`。
- 数量必须大于 0（`400`）。存货、来源行关联、仓库、单价不能改。
- 已记账、期初 `409`。红字行按绝对值修改，请求填正数。有货位记录的行只能改备注、项目和自定义项，带 `positions` 时可以同时改数量（[一行分到多个货位](../../guide/vouchers.md#positions)）。各行对应的生产订单行都须仍为审核状态。
- 改了数量的行，金额按单价 × 数量重算。行可带 `serials`（保存后的全部序列号，`[]` 为清空），已录入序列号的行改数量时必填，见[修改序列号](../../guide/vouchers.md#serials-update)。
- 保存后接口核对上述来源累计数按每行数量差变化；不符回滚 `409 u8_rejected`。

## 删除 {#delete}

删除一张未审核的产成品入库单。

```op
POST vouchers/delete
type: product_in
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "product_in", "id": 1000123}
```

```json 响应
{"ok": true, "type": "product_in", "id": 1000123, "deleted": true}
```

- 只删来源为生产订单、产品检验单或产品不良品处理单（对应订单行须仍为审核状态）或库存的单据。U8 回退合格入库量和检验单累计入库量。
- 产成品入库使合格入库量达到订单数量时，U8 自动关闭订单行。此时删除 `409` 生产订单行已关闭（入库完成时 U8 自动关闭），请先在 U8 打开生产订单行再删除（打开见[生产订单](../production/production-order.md)）。
- 来源为不良品处理单的，接口核对合格入库量和已入库标记已回退；参照产品检验单、生产订单的，逐行核对合并来源累计入库数（如有）、检验单累计入库数（如有）、订单行合格入库量都减回本单数量；不符回滚 `409 u8_rejected`。
- 有货位记录时，接口先让 U8 清除该单据的货位记录再删除；只清货位见[取消货位](position-adjust.md#position-clear)。通用规则见[删除](../../guide/vouchers.md#delete)。
- 有序列号的单据，接口先让 U8 删除它的序列号，再删除单据。

## 审核与弃审 {#verify}

审核或弃审产成品入库单。

```op
POST vouchers/verify
type: product_in
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "product_in", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "product_in", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- 状态判定和 `409 state_mismatch` 见[审核](../../guide/vouchers.md#verify)。已审核的单据不能修改，要改先弃审。

## 参照生单 {#generate}

参照一张或多张产品检验单、产品不良品处理单或生产订单，生成未审核的产成品入库单。一次请求的来源须是同一种单据。

```op
POST vouchers/generate
type: product_in
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "product_in", "source_type": "qm_product_check", "id": 5,
 "head": {"cwhcode": "W01", "crdcode": "101"},
 "lines": [{"source_line_id": 5, "quantity": 10}]}
```

```json 响应
{"ok": true, "type": "product_in", "id": 1000124, "code": "0000000124", "source_type": "qm_product_check", "source_id": 5, "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

来源须已审核、未关闭。`source_type` 省略取产品检验单。表头 `cwhcode`、`crdcode` 必填，`cdepcode` 缺省取订单部门；可写字段见各来源下的字段表。来源行重复 `400` 来源明细重复。

- 多张来源：用 `sources`（每项 `id`、`lines`）代替 `id` 和 `lines`，张数 1 到 200，合计行数上限随桥 `maxLines`。响应另有 `source_ids`，出错的 `field` 为 `sources.<i>.lines.<j>.…`。
- 数量超过剩余：库存选项 `ST.bOverMPIn`（允许超生产订单入库）关闭时 `409` 超过可生单数量；打开时接口不拦，由 U8 按存货的入库超额上限判断（超过时 `409 u8_rejected`「超过入库上限比例控制,不能保存」）。产品检验单、合并来源、生产订单口径相同。
- 红字（退回）：表头 `red: true`，数量填正数，接口写负数，来源累计入库数相应减少。只用于产品检验单和生产订单来源。退回数量不能大于已入库数量，订单行须未关闭（U8 拒绝，`409`）。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "product_in", "source_type": "qm_product_check",
 "head": {"cwhcode": "W01", "crdcode": "101"},
 "sources": [{"id": 5, "lines": [{"source_line_id": 5, "quantity": 10}]},
             {"id": 6, "lines": [{"source_line_id": 6, "quantity": 8}]}]}
```

| 来源 | `source_type` | `id` | `lines` | 剩余数量 |
| --- | --- | --- | --- | --- |
| 产品检验单（缺省） | `qm_product_check` | 检验单 `ID` | 非合并检验恰好 1 行，`source_line_id` 等于检验单 ID；合并检验 1 到 20 行，每个来源一行，`source_line_id` 是合并来源 `AUTOID` | 合格 + 让步接收 − 累计入库；合并检验按来源 |
| 产品不良品处理单 | `qm_product_reject` | 处理单 `ID` | 1 行或多行，`source_line_id` 是处理单表体 `AUTOID` | 处理后数量（`FDIMQUANTITY`，为空取不良品数量）− 已入库数；`quantity` 须等于剩余数 |
| 生产订单 | `production_order` | `MoId` | 1 行或多行，`source_line_id` 是 `MoDId` | `Qty − isnull(QualifiedInQty,0)` |

### 参照产品检验单 {#generate-qm-product-check}

<!-- fields generate qm_product_check -->

- 有换算率的存货，入库行带检验单的辅计量单位；浮动换算另带检验单的换算率（检验数量 / 件数），件数 = 本次数量 × 检验单件数 / 检验数量，保留 6 位小数。
- 检验单须已审核、来源是生产订单。蓝字还要求未入库完毕（否则 `409` 检验单已入库完毕），红字不要求。
- 非合并检验每张检验单只能 1 行（多行 `400` 非合并检验的检验单只能有 1 行）。
- 合并检验每个来源一行，生成一张入库单。合并来源见[检验单读取](../quality/check.md#load)的 `merge_sources`。
- `source_line_id` 不是该检验单的合并来源 `400` 明细行不存在（`field` 为 `lines.<i>.source_line_id`）；蓝字的来源已入库完毕 `409` 该合并来源已入库完毕，红字不要求。
- 来源的生产订单行须已审核未关闭、存货与检验单相同。

### 参照产品不良品处理单 {#generate-qm-product-reject}

<!-- fields generate qm_product_reject -->

- 处理单须已审核（受审批流控制的须审批完成），来源是生产订单，订单行已审核未关闭。
- 只接处理流程为「降级、让步接收、升级」的行，否则 `409` 该不良品处理方式不能入库；已入库完毕（`BFLAG=1`）`409` 不良品处理单已入库完毕。
- `quantity` 须等于剩余数，否则 `409` 参照不良品处理单须一次入库全部处理后数量，本行应为 …。
- 入库存货是处理后存货（`CDIMINVCODE`）。`cbatch` 缺省取处理后批号。

### 参照生产订单 {#generate-production-order}

<!-- fields generate production_order -->

- 订单行须已审核未关闭。库存选项 `ST.bQuality` 为真且订单行 `QcFlag=1`（需要检验）时 `409` 生产订单行需要检验（QcFlag=1，库存选项 ST.bQuality），请参照产品检验单入库。
- 入库单 `csource` 写「生产订单」，不写检验单。未审核时可经[修改](#update)修改数量和备注。

### 收发类别、货位与项目

- 收发类别：U8 没有缺省，须给入库类的末级收发类别；缺少 `400` 必须指定收发类别（`field` 为 `head.crdcode`），不存在、非末级或方向不对 `400` 收发类别无效。接口不写死任何收发类别编码。
- 货位：仓库启用货位管理时每行须填该仓库的末级货位 `cposition`，或用 `positions` 分到多个货位（[一行分到多个货位](../../guide/vouchers.md#positions)），否则 `400` 仓库有货位管理，必须指定货位 cposition；未启用的仓库填了 `400` 仓库未启用货位管理，不能填货位 cposition。`field` 为 `lines.<i>.cposition`。
- 项目：行可填 `citem_class`、`citemcode`，见[出入库单的项目](../../guide/vouchers.md#stock-project)。

生单的行可带序列号 `serials`（个数等于 `quantity`），见[序列号](../../guide/vouchers.md#serials)。通用规则见[参照生单](../../guide/vouchers.md#generate)；检验单见[检验单](../quality/check.md)，不良品处理单见[不良品处理单](../quality/reject.md)。

<details markdown="1"><summary>U8 实现</summary>

**参照产品检验单**

- 合并检验：表体每行 `iMPoIds`、`cmocode`、`imoseq` 取该来源的订单行，`iNQuantity` 是该来源合格数，`imergecheckautoid` 是来源 `AUTOID`，`iCheckIdBaks` 仍是检验单 ID；表头不写 `cMPoCode`（同 U8 客户端）。
- 各行不属于同一张生产订单时，表头 `cMPoCode` 为空；参照产品不良品处理单的取第一行的订单号（同 U8 客户端）。
- 提交前在同一事务里核对来源累计入库数、检验单累计入库数、各订单行合格入库量都加了本次数量，不符回滚 `409 u8_rejected`。

**参照生产订单**

- 表体 `iMPoIds` 是 `MoDId`。提交前在同一事务里核对 `QualifiedInQty` 加了本次数量，删除时核对减回；不符 `409 u8_rejected` 并回滚。

**参照产品不良品处理单**

- 保存后在同一事务里核对本行已入库数、生产订单行合格入库量 `QualifiedInQty` 都加了本次数量、入库满额时 `BFLAG` 为 1，不符回滚 `409 u8_rejected`。
- 不良品处理单的已入库数按 `rdrecords10.iRejectIds` 汇总。

**修改与删除的核对**

- 修改：生产订单行 `QualifiedInQty`、检验单 `FsumQuantity`、合并检验来源 `FSUMQUANTITY`（如有）的回写核对；来源为不良品处理单的可改备注、项目、自定义项和序列号。
- 删除：U8 回退合格入库量和检验单累计入库量；来源为不良品处理单的，接口核对合格入库量和已入库标记已回退。
- 检验单入库完毕标记：表头 `BPROINFLAG`（合并来源同名列）。

**序列号**

- 读取：按单据主键查序列号明细表 `ST_SNDetail_PROIN`（`iVouchID` 表头主键、`iVouchsID` 表体主键），按 `iVouchsID` 并到各行。
- 生单：单据保存之后、提交之前，同一连接同一事务调序列号组件 `UFSTSNCO.clsUFSTSNCO`：`Init`，`Load(bAddew=true)` 取 U8 按数量排好的空行，填 `cinvsn`，`Save(bSelfTran=false)`；再逐行回读明细行数。
- 修改：同一事务里先 `Save_Batch(…, "del", …)` 清掉整单的序列号，再 `USERPCO.VoucherCO.Update`，然后按新增的办法写回各行最终的序列号（没改的行连同备注、序列号自定义项原样写回），核对各行个数和总数。
- 删除：单据有序列号明细时，先 `Save_Batch(…, "del", …)` 再 `Delete`（否则 `Delete` 卡在模态界面）。详见 [U8 行为说明](../../u8-notes.md)「序列号」。

</details>
