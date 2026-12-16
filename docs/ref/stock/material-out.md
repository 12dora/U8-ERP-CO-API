---
title: 材料出库单
summary: 生产领料出库，参照生产订单或领料申请单生成，账套允许时可无来源录入。
types: material_out
---

材料出库单记录生产领料出库，登录子系统为库存（`ST`）。参照生产订单生成时按子件领料；也可参照已审核的[领料申请单](material-app.md)生成，见[参照生单（来源：领料申请单）](#generate-app)；库存选项「领料必有订单」关闭的账套还可以无来源新增。

参照生产订单生成的单据只能缩减数量；无来源（来源为库存）的材料出库单在「领料必有订单」关闭时可自由修改，规则见[修改](#update)。已指定货位的单据可[取消货位](position-adjust.md#position-clear)。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

读取一张材料出库单的表头、表体和审核状态。

```op
POST vouchers/load
type: material_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_out", "id": 1000123}
```

```json 响应
{"ok": true, "type": "material_out", "id": 1000123, "code": "0000000123",
 "head": {"cwhcode": "W01", "crdcode": "202"},
 "lines": [{"cinvcode": "I0001", "iquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见[读取](../../guide/vouchers.md#load)。该类型没有额外响应键。
- 序列号管理的存货每行另带 `serials`，见[序列号](../../guide/vouchers.md#serials)。

## 列表 {#list}

按条件分页列出材料出库单。

```op
POST vouchers/list
type: material_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_out", "limit": 20}
```

```json 响应
{"ok": true, "items": [{"id": 1000123, "code": "0000000123"}], "next": null, "watermark": "…"}
```

- 过滤条件、分页和增量读取见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

无来源新增一张未审核的材料出库单（来源为库存，业务类型「领料」）。

```op
POST vouchers/create
type: material_out
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_out",
 "head": {"cwhcode": "W01", "crdcode": "202"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "cbatch": "B001"}]}
```

```json 响应
{"ok": true, "type": "material_out", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

必填：表头仓库 `cwhcode`、收发类别 `crdcode`（出库类末级收发类别，接口不补缺省）；每行 `cinvcode`、`iquantity`。

| 条件 | 拒绝 |
| --- | --- |
| 库存选项「领料必有订单」打开 | `409 state_mismatch` 账套设置了领料必有订单，不能无来源录入材料出库单 |
| 缺收发类别 | `400` 必须指定收发类别（`field` 为 `head.crdcode`） |
| 批次管理的存货没有批号 | `400` |
| 保质期管理的存货 | `409` |
| 货位管理的仓库缺货位 | `400` 仓库有货位管理，必须指定货位 cposition（`field` 为 `lines.<i>.cposition`）；货位规则同[无来源采购入库](purchase-in.md#create) |
| 字段不在允许名单 | `400` 不能设置字段 x |
| 字段不在 U8 模板 | `400` 未知字段 x |
| 缺必填、数量不大于 0 | `400` 必须填写 x |

- 业务类型固定「领料」，制单人写登录操作员姓名。
- 部门 `cdepcode` 可选。
- 无来源的单据没有子件回写。
- 行可带序列号 `serials`（个数等于数量，须在该仓库在库），见[序列号](../../guide/vouchers.md#serials)。

## 修改 {#update}

修改未审核的材料出库单。规则按来源区分：

- **来源为库存（无来源）**：库存选项「领料必有订单」（`ST.ballowAddnewVouch`）关闭时可自由修改，支持改表头（`cwhcode`、`crdcode`、`cdepcode`、`cpersoncode`、`ddate`、`cmemo`、`cdefine1`–`cdefine16`）、增减数量、新增行（`op: "add"`）、删行与原位换存货（组件实测；无货位记录的行，按统一校验检查存在、未停用、非劳务、非序列号、非保质期及批次规则，并清空旧批次、日期与辅计量）；选项打开时 `409 state_mismatch`。表体没有生产订单子件关联，不回写子件已领量。
- **来源为生产订单**：只能缩减——不能新增行，数量只能减少（`400` 修改只能减少数量），至少留一行；可改表头 `cmemo`、`cdefine1`–`cdefine16` 与表体 `iquantity`、`cbmemo`、`cdefine22`–`cdefine37`；保存后核对子件已领量按数量差变化。
- **来源为领料申请单**：不能修改（`409 state_mismatch`「只能修改来源为生产订单的单据」），要改请删除后重新生成。

```op
POST vouchers/update
type: material_out
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_out", "id": 1000123,
 "head": {"cmemo": "补录"},
 "lines": [{"op": "update", "line_id": 900000011, "iquantity": 8}]}
```

```json 响应
{"ok": true, "type": "material_out", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

行操作、`line_id` 和通用拒绝条件见[修改](../../guide/vouchers.md#update)、[行操作](../../guide/vouchers.md#lines)。

- 已记账、红字、期初 `409`。有货位记录的单据不能换仓库，有货位记录的行只能改备注和自定义项。已录入序列号的单据不能修改（`409 state_mismatch`）。
- 参照生产订单的单据，对应生产订单行须仍为审核状态；改了数量的行，金额按单价 × 数量重算，保存后核对子件已领量按每行数量差变化，不符回滚 `409 u8_rejected`。

## 删除 {#delete}

删除一张未审核的材料出库单。

```op
POST vouchers/delete
type: material_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_out", "id": 1000123}
```

```json 响应
{"ok": true, "type": "material_out", "id": 1000123, "deleted": true}
```

- 只删来源为生产订单、产品检验单或产品不良品处理单、且对应订单行仍为审核状态的单据；来源为库存的无来源单据、参照领料申请单生成的单据也可删。
- U8 回退已领量；参照领料申请单的另回退申请单行的累计出库数量。有货位记录时，接口先让 U8 清除该单据的货位记录再删除；只清货位见[取消货位](position-adjust.md#position-clear)。有序列号的单据先让 U8 删除它的序列号（退回在库）。
- 通用规则见[删除](../../guide/vouchers.md#delete)。

## 审核与弃审 {#verify}

审核或弃审材料出库单。

```op
POST vouchers/verify
type: material_out
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_out", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "material_out", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- 状态判定和 `409 state_mismatch` 见[审核](../../guide/vouchers.md#verify)。已审核的单据不能修改，要改先弃审。

## 参照生单（来源：生产订单） {#generate}

参照生产订单，按子件生成未审核的材料出库单。

```op
POST vouchers/generate
type: material_out
```

<!-- params -->

<!-- fields generate production_order -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_out", "id": 1000045,
 "head": {"cwhcode": "W01", "crdcode": "202"},
 "lines": [{"source_line_id": 1000046, "quantity": 5}]}
```

```json 响应
{"ok": true, "type": "material_out", "id": 1000124, "code": "0000000124", "source_type": "production_order", "source_id": 1000045, "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 项 | 规则 |
| --- | --- |
| 来源 | 生产订单（`id` 是 `MoId`）；订单行须已审核、未关闭，否则 `409` 生产订单未审核 / 生产订单已关闭 |
| `lines` | 行数上限随桥 `maxLines`（缺省 500）；`source_line_id` 是子件 `AllocateId`，须属于同一订单行 |
| 子件 | 须是领料方式，否则 `409` 该子件不是领料方式，不能参照生成 |
| 剩余数量 | 不限，允许超领 |
| 表头 | `cwhcode`、`crdcode` 必填；`cdepcode` 缺省取订单部门 |

- 收发类别：U8 没有缺省，须给出库类的末级收发类别；缺少 `400` 必须指定收发类别（`field` 为 `head.crdcode`），不存在、非末级或方向不对 `400` 收发类别无效。接口不写死任何收发类别编码。
- 货位：仓库启用货位管理时每行须填该仓库的末级货位，否则 `400` 仓库有货位管理，必须指定货位 cposition；未启用的仓库填了 `400` 仓库未启用货位管理，不能填货位 cposition。`field` 为 `lines.<i>.cposition`。
- 批次管理的存货必须填 `cbatch`，保质期管理的存货 `409`（同无来源新增）。
- 来源行重复 `400` 来源明细重复。生单的行不收序列号，须在 U8 客户端补录后才能审核。通用规则见[参照生单](../../guide/vouchers.md#generate)；生产订单见[生产订单](../production/production-order.md)。

## 参照生单（来源：领料申请单） {#generate-app}

参照已审核的领料申请单生成未审核的材料出库单。

```op
POST vouchers/generate
type: material_out
```

<!-- fields generate material_app -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_out", "source_type": "material_app", "id": 1000123,
 "head": {"cwhcode": "W01", "crdcode": "202"},
 "lines": [{"source_line_id": 1000456, "quantity": 1}]}
```

```json 响应
{"ok": true, "type": "material_out", "id": 1000125, "code": "0000000125", "source_type": "material_app", "source_id": 1000123,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 项 | 规则 |
| --- | --- |
| 来源 | 领料申请单（`id` 是申请单 `ID`），须已审核（`409` 领料申请单未审核）、未关闭（`409` 领料申请单已关闭）；已启用审批流 `409 workflow_enabled` |
| `lines` | 行数上限随桥 `maxLines`（缺省 500）；`source_line_id` 是申请单行 `autoid`（取自领料申请单的[读取](material-app.md#load)响应），行已关闭 `409` 领料申请单行已关闭；行来自生产订单子件时订单行须仍为审核状态（`409` 生产订单已关闭 / 未审核）；收 `source_line_id`、`quantity`、`cbatch`、`cbmemo`、`cposition`，不给 `cbatch` 取申请单行的批号；自由项、辅计量单位随申请单行 |
| 可生单数量 | 申请数量减累计出库数量，超过 `409` 超过可生单数量；库存选项「允许超领料申请出库」打开时不限 |
| 表头 | `cwhcode`、`crdcode` 必填（规则同参照生产订单）；`cdepcode` 缺省取申请单部门 |

- U8 保存时累加申请单行的累计出库数量；申请单行来自生产订单时同时累加子件已领量。删除材料出库单时两者都退回。接口在同一事务里核对，没有回写时回滚并 `409 u8_rejected`。
- 申请单已有材料出库单参照时不能弃审、修改、删除。
- 货位、批号规则同参照生产订单。通用规则见[参照生单](../../guide/vouchers.md#generate)。

<details markdown="1"><summary>U8 实现</summary>

- 无来源新增走 `USERPCO.Insert("11")`：`csource=库存`、业务类型「领料」、`vt_id` 65，表体不写 `iMPoIds`。
- 接口只写表体 `cPosition`，货位台账 `InvPosition` 由 U8 保存时写；删除时先清货位再删。
- 修改回写核对：子件 `IssQty`（保存前先锁来源行读累计数，保存后按每行数量差核对）。金额按库存单据算法：单价 × 数量。
- 参照领料申请单走 `USERPCO.Insert("11")`：表头 `csource=领料申请单`、`cbuscode` 为申请单号（所有行来自同一生产订单行时另写 `cmpocode`、`iproorderid`、`cpspcode`、`imquantity`）；表体 `imaids` 是申请单行 `AutoID`，`corufts` 是申请单表头 `ufts`（不写时 U8 报「记录已经被其他人员删除或更新」）；`applydid` / `applycode` 属于补料申请，不写。申请单行带子件时另写 `impoids` 等订单关联。U8 回写 `MaterialAppVouchs.fOutQuantity`（子件行另回写 `mom_moallocate.IssQty`），删除时退回；桥在事务里加锁重读申请单行（`updlock, holdlock`）并核对回写、新行的 `iMaIDs`，删除时核对 `fOutQuantity` 退回。材料出库单删除另持 `new:material_out` 锁，与生单串行。

**序列号**

- 读取：按单据主键查序列号明细表 `ST_SNDetail_MaOut`（`iVouchID` 表头主键、`iVouchsID` 表体主键），按 `iVouchsID` 并到各行。
- 新增：`USERPCO.VoucherCO.Insert` 之后、提交之前，同一连接同一事务调序列号组件 `UFSTSNCO.clsUFSTSNCO`：`Init`，`Load(bAddew=true)` 取 U8 按数量排好的空行，填 `cinvsn`，`Save(bSelfTran=false)`；再回读明细行数。不直接写 `ST_SNDetail_*` / `ST_SNState`。
- 删除：单据有序列号明细时，先 `Save_Batch(…, "del", …)` 再 `Delete`（否则 `Delete` 卡在模态界面）。详见 [U8 行为说明](../../u8-notes.md)「序列号」。

</details>
