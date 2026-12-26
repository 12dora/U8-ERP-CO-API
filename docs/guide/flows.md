---
title: 采购、生产与仓储流程
summary: 五条常用流程：每一步的路由、单据类型和传给下一步的主键。
---

下面的路由都是 `/v1/co/` 之后的部分，`type` 是请求里的单据类型。字段、拒绝条件和权限见链接的接口页。

- 参照生单用 `vouchers/generate`：`id` 是来源单据主键，`lines[].source_line_id` 是来源行主键，规则见[参照生单](vouchers.md#generate)。
- 行主键用 `vouchers/load` 读取。
- 来源单据一般须已审核、未关闭。

## 请购到采购发票 {#purchase}

1. `vouchers/create`、`vouchers/verify`，`type: purchase_requisition`：建[请购单](../ref/purchase/requisition.md#create)并审核。交给下一步：请购单 `id`、行 `AutoID`。
2. `vouchers/generate`，`type: purchase_order`：参照请购单生成[采购订单](../ref/purchase/purchase-order.md#generate)，给 `head.cvencode`，审核。交给下一步：订单 `id`、行 `ID`。
3. `vouchers/generate`，`type: arrival`：参照订单生成[到货单](../ref/purchase/arrival.md#generate)，审核。交给下一步：到货单 `id`、行 `Autoid`。
4. `vouchers/generate`，`type: qm_incoming_inspect`：参照到货单生成[来料报检单](../ref/quality/inspect.md#generate)。报检单由 U8 按质量选项自动审核。交给下一步：报检单 `id`、行 `AUTOID`。
5. `vouchers/generate`，`type: qm_incoming_check`：生成[来料检验单](../ref/quality/check.md#generate)。再用 `workflow/submit`、`workflow/approve` 经[审批流](../ref/quality/workflow.md#submit)审核。交给下一步：检验单 `id`。
6. `vouchers/generate`，`type: purchase_in`，`source_type: qm_incoming_check`：生成[采购入库单](../ref/stock/purchase-in.md#generate-qm-incoming-check)，`id` 填检验单 `id`；`source_line_id` 在非合并检验时也填检验单 `id`，合并检验时填合并明细 `AUTOID`（`vouchers/load` 的 `merge_sources[].source_line_id`）。审核后交给下一步：入库单 `id`、行 `AutoID`。
7. `vouchers/generate`，`type: purchase_invoice`：参照入库单生成[采购发票](../ref/purchase/purchase-invoice.md#generate)，给 `head.cPBVCode`。

- 不需检验的存货跳过第 4、5 步，参照[到货单](../ref/stock/purchase-in.md#generate-arrival)或采购订单入库。
- [合并检验](../ref/quality/check.md#merge-check)的来料检验单按合并来源逐行入库，可以只入一部分来源、一部分数量；每张检验单最多 20 行（`maxLines` 更小时以它为准）。
- 关闭了自动审核的账套，接口生成的来料报检单是未审核的，不能用来生成检验单。

## 生产订单到产成品入库 {#production}

1. `vouchers/create`、`vouchers/verify`，`type: production_order`：建[生产订单](../ref/production/production-order.md#create)并审核。交给下一步：订单 `id`。
2. `vouchers/load`，`type: production_order`：[读取](../ref/production/production-order.md#load)订单行 `MoDId` 和子件 `AllocateId`。
3. `vouchers/generate`，`type: material_out`：参照生产订单[领料](../ref/stock/material-out.md#generate)，`source_line_id` 填 `AllocateId`，给 `head.cwhcode`、`head.crdcode`，审核。多张订单用 `sources`。
4. [替代领料](../ref/stock/material-out.md#generate-substitute)时行上填替代料 `cinvcode`。U8 为替代料新建子件行，重新读取订单取新的 `AllocateId`。
5. 退料：`type: material_out`，`head.red: true`，参照子件行生成红字材料出库单。替代料退料参照新子件行，不填 `cinvcode`。
6. `vouchers/generate`，`type: qm_product_inspect`：参照生产订单生成[产品报检单](../ref/quality/inspect.md#generate)，`source_line_id` 填 `MoDId`。交给下一步：报检单 `id`、行 `AUTOID`。
7. `vouchers/generate`，`type: qm_product_check`：生成[产品检验单](../ref/quality/check.md#generate)，再用 `workflow/submit`、`workflow/approve` 审核。交给下一步：检验单 `id`。
8. `vouchers/generate`，`type: product_in`，`source_type: qm_product_check`：生成[产成品入库单](../ref/stock/product-in.md#generate-qm-product-check)并审核。非合并检验的 `source_line_id` 填检验单 `id`，合并检验填 `merge_sources` 里的合并明细 `AUTOID`。

- 不需检验的订单行跳过第 6、7 步，参照[生产订单](../ref/stock/product-in.md#generate-production-order)入库。

## 带货位调拨 {#transfer}

1. `vouchers/create`，`type: transfer`：[调拨单](../ref/stock/transfer.md#create)行填调出货位 `coutposcode`、调入货位 `cinposcode`。填了调出货位的单据保存时就扣减该货位存量。
2. `vouchers/verify`，`type: transfer`：[审核](../ref/stock/transfer.md#verify)。响应 `generated` 列出生成的其他出库单和其他入库单，都未审核。交给下一步：这两张单据的 `type`、`id`。
3. 缺货位的行：`vouchers/load` 取行主键，`vouchers/update` [指定货位](../ref/stock/other-in-out.md#update) `cposition`。
4. `vouchers/verify`，`type: other_out`、`other_in`：[审核](../ref/stock/other-in-out.md#verify)生成单。

撤销：先弃审生成单，再弃审调拨单。弃审调拨单时 U8 删除生成单。

## 按货位盘点 {#stock-check}

1. `vouchers/create`，`type: stock_check`：[盘点单](../ref/stock/stock-check.md#create)行填货位 `cposition` 和实盘数量 `icvcquantity`。不给 `icvquantity` 时，账面数量取该货位结存。
2. `vouchers/verify`，`type: stock_check`：[审核](../ref/stock/stock-check.md#verify)。有盘盈生成其他入库单，有盘亏生成其他出库单。交给下一步：`generated` 的 `type`、`id`。
3. `vouchers/load`、`vouchers/update`：在生成单上按行主键重新[指定货位](../ref/stock/other-in-out.md#update)，填写同一货位。U8 仅将货位写入行，未写入货位记录。
4. `vouchers/verify`，`type: other_in`、`other_out`：审核生成单。

撤销：先弃审生成单，再弃审盘点单。

## 单据、现存量与货位的增量同步 {#sync}

1. `vouchers/list`：按 `type` 分别读取[单据列表](vouchers.md#list)。第一轮不带 `changed_since`，按 `next` 读完，保存第一页的 `watermark`，下一轮将其作为 `changed_since`。物料清单分两轮读取，分别传 `filter.bom_type=1`（标准 BOM）和 `2`（替代 BOM），各自保存游标和水位。
2. `stock/current`：同样读[现存量](../ref/stock/current.md#changes)，水位单独保存。同步副本时不传 `nonzero`。
3. `stock/position_moves`：同样读[货位流水](../ref/stock/position-moves.md#changes)，水位单独保存，按记录 `id` 更新。
4. 对账删除：单据用 `keys_only` 整轮比对主键。现存量定期整表读取。货位流水按 `doc_type`、`doc_id` 重读，或按相同范围整体比对。
5. `reports/position_stock`：用[货位存量](../ref/reports/stock.md#position_stock)核对货位结存。

- 无需自行轮询时，可使用[事件服务](../events.md)订阅单据（`vouchers`）和现存量（`stock`）变化。事件服务不提供货位流水。
