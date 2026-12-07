---
title: U8 权限
summary: 接口按调用的 U8 操作员检查功能、数据、字段三类权限；被遮蔽的字段为 null 并列在 masked_fields。
---

每次请求都用请求体里的操作员登录 U8，效果与该操作员在 U8 客户端里一致：先查功能权限，再按数据权限（记录级）过滤，最后按字段权限把不可见的列置空。令牌层面的权限见 [认证与令牌](auth.md)。

- `meta`、健康检查、`login-check` 不查权限。
- 账套主管的功能权限与数据权限都不受限。
- 请求字段不合法（缺类型、档案类型写错等）返回 400，不会变成 403：校验先于权限。
- 写路由的权限各有规则，写在各接口页上：总账写、生产订单关闭和打开、销售订单和采购订单锁定解锁、应收应付核销与制单、物料清单写入、档案写入。
- 需要事先知道某个操作员能看什么时，用 [权限查询](../ref/system/perm.md)。

## 功能权限 {#function-permission}

读路由（单据类型、档案、报表）按功能 id 检查，读取和列表用同一组 id，任一即可。没有时 403 `no_permission`「没有<功能名>权限」（如「没有销售订单查询权限」）。

- 不带 `type` 的 `workflow/tasks` 只列操作员自己的待办，登录成功即可。
- 授权来自操作员本人或所属角色（不做角色继承）。
- 请求的 `year` 落在年度库启用年度之后（例如省略 `year` 时取登录日期的年份）也按启用年度的授权判断；登录日期不参与。

## 数据权限 {#data-permission}

记录级权限，只对账套里打开了「数据权限控制」的业务对象生效。开关打开时，账套主管和该对象的数据权限管理员不受限；其他人只能看到授了查询权限的编码，一个都没授就什么都看不到。

受控对象：客户、供应商、部门、人员、仓库、存货、会计科目、项目（大类 + 编码）、销售类型、采购类型、收发类别、凭证类别。

- 存货分类、客户分类、供应商分类等按分类授权的对象：档案的分类与某个已授分类完全相同才可见，不按前缀匹配。同一对象登记了多个授权维度时按没有授权处理（一行都看不到）。
- 会计科目只在总账选项「明细账查询权限控制到科目」打开时生效，管科目余额表、辅助余额表、明细账、经营管理损益，以及总账凭证的 `gl/vouchers/load`、`list`、`digest`、`attachments/list`：整张凭证的全部分录科目都在授权内才可见。
- 总账凭证不按「查询他人凭证控制到操作员」过滤；科目档案、应收应付单上的科目不按科目权限过滤。
- 制单人（`user` 对象）不影响读取。

读取行为：

| 情形 | 列表（`vouchers/list`、`archives/list`、`stock/current`、`gl/vouchers/list`、报表） | 读取单张（`vouchers/load`、`archives/get`、`gl/vouchers/load`、`workflow/state`、`history`） |
| --- | --- | --- |
| 表头对象不在授权内 | 这一行不出现，200 | 403 `no_permission`「没有该单据的数据权限」（档案是「没有该档案的数据权限」） |
| 受控列为空 | 这一行不出现（本来可为空的列除外：如采购入库单上的客户，采购、库存单据的业务员，收付款单与应收应付单的部门和业务员） | 403 |
| 存货、表体仓库：表体一行都不在授权内 | 单据不出现 | 403 |
| 存货、表体仓库：部分行在授权内 | 单据出现 | 整张返回全部行（同 U8 卡片） |
| 调拨单 | 调出、调入两个仓库都要在授权内 | 同左，否则 403 |
| 单据不存在 | — | 404 |

- 两列主键的只读档案按两段过滤：客户收货地址（`customer_address`）按客户段，客户存货对照（`customer_inventory`）按客户段和存货段。自定义项（`user_define`）不按档案值过滤。
- 列表因数据权限变少或变空时照常 200；游标和 `watermark` 的语义不变。
- `workflow/tasks` 去掉操作员没有查询功能权限的单据类型的待办，不按档案对象过滤。
- 经营管理报表：`reports/mgmt/pnl` 的 `dims` 含 `dept` 时，部门受控则聚合前去掉部门不在授权内的分录（没有部门的分录照常计入）；含 `item` 时同样按项目过滤；不按部门时只按科目过滤。`reports/mgmt/meta` 只查结账类功能权限、不按记录过滤。
- 各报表的过滤对象见各报表页。

## 字段权限与 masked_fields {#field-permission}

操作员对某个字段没有查看权限时，读路由成功（200）后统一遮一次：

- 被拒绝的字段置为 `null`，行、单据照给，不返回 403。
- 响应体加 `masked_fields`：本次响应里出现并被置空的字段名，排序去重；没有则不带。
- 字段名不分大小写比对。

各处的表现：

- `vouchers/load` 的 `head`、`lines`、`positions` 的值可以是 `null`，顶层带 `masked_fields`；`load_many` 每个条目带自己的 `masked_fields`，信封上是并集；`list`、`search` 和报表的条目同样带 `null`。
- `fields` 投影时 `items[].masked_fields` 总是保留；`compact=true` 去掉值为 `null` 的键，被遮的字段名仍在 `masked_fields` 里。
- 预演响应的 `docs` 映像同样按字段权限遮蔽，见 [写入](writes.md#dry-run-response)。

**金额组（从严）。** 某对象上拒绝了任一金额列（单价、成本、金额、税额、价税合计等），该范围内响应里的全部金额列一起置空，连同桥起的金额别名（`amount`、`amt`、`nat_amount`、`*_amount`、`cogs`、`gross`、`open_amount`、`settled` 等，含 `vouchers/load` 的 `state.settled`），以免由同行其他金额反推。数量只在本身被拒绝时置空。因此可能比 U8 界面多遮。

**排序不泄露金额。** 字段权限会把金额遮掉时，报表不再按金额排序、截断，改按键或数量，并在响应里回显实际用的排序：

| 报表 | 回显字段 | 取值 |
| --- | --- | --- |
| `stock_age` | `sort` | `age`（没有存货核算查询权限时同样） |
| `purchase_analysis` | `order` | `amount` 或 `key` |
| `receipts_payments` | `order` | `amount` 或 `docs` |
| `open_orders` | `order` | `open_amount`、`code` 或逐单的 `due_date` |
| `customer_churn` | `order` | `revenue` 或 `code` |
| `ia_anomalies` | `unbilled.order` | `est_amount` 或 `date` |

**经营管理合并时被遮的金额不当 0。**

- `mgmt/sales` 任一账套 `cogs` 为 `null` 时，合并的 `cogs`、`gross`、`gross_pct` 都是 `null`。
- `mgmt/cash_stock` 任一账套的存货金额或采购金额为 `null` 时，合并的 `inventory.amount`、`purchases.external_amount` 为 `null`。
- `consolidated.masked_fields` 是各账套 `masked_fields` 与合并时置空字段的并集，`by_account` 各账套照带。
- `mgmt/overview` 取自被遮部分的指标（如 `inventory_value`）为 `null`，指标名列在 `masked_fields`。

## 缓存 {#cache}

- 读路由按（账套、请求年度、登录年度、操作员）缓存权限快照（含字段权限）60 秒，最多 256 条；该操作员登录失败时清掉。U8 里改了授权或开关，读路由最多 60 秒后生效。
- 写路由的权限检查（总账写、生产订单关闭和打开、销售订单和采购订单锁定解锁、档案写入）每次现读。
- 某个对象的授权超过 100 个编码时，列表改用实时条件，单张读取、档案读取和物料清单也实时查。

<details markdown="1"><summary>U8 实现</summary>

**数据来源。**

- 功能权限读 `UFSYSTEM..UA_HoldAuth`：操作员本人（`iIsUser=1`）或所属角色（`UA_Role`，不做角色继承）持有该功能 id。
- 年度窗口：请求的 `year`（账套库年度）或服务该年度的年度库的启用年度（`UFSYSTEM..UA_AccountDatabase` 中不晚于 `year` 的最大 `iBeginYear`，读不到取 `year`）。U8 的授权挂在年度库的启用年度下。
- 账套主管：本人或所属角色在这两个年度之一持有 `admin` / `Admin`。
- 数据权限开关：`AA_BusObject_base.bAuthControl=1`；数据权限管理员：`AA_holdBusobject.iAdmin=1`；授权行：`AA_HoldAuth`，`cFuncId` 含 `R` 为查询权限。人员的授权行在 `person` 或 `hr_hi_person`。
- 按分类授权的对象登记在 `AA_AuthClassSet`；档案表上的分类列取自 `AA_AuthClassDic_Base.cBusObCCode`（存货 `cInvCCode`、客户 `cCCCode`、供应商 `cVCCode`）。U8 授整个分类子树时上级和每个下级分类都各写一行，档案只挂在末级分类上。账套里没有这两张表时照旧按档案编码比。
- 科目权限开关 `bQryCtlSubj`；「查询他人凭证控制到操作员」为 `bFindVouchCtrl`。U8 客户端是否逐张按科目控制未核对，取较严口径。
- 字段权限读 `AA_ColumnAuth`：只认字段权限开关已打开的对象（`AA_BusObject_base` 里 `iAuthType=1`、`bAuthControl=1`；记录级是 `iAuthType=0`），`cFuncID` 含 `N` 的行是「不能查看」。U8 是拒绝清单：没有行即可见。本人的拒绝与所属角色的拒绝取并集；本人在同一对象、同一字段上有不含 `N` 的行时角色的拒绝不算；本人已拒绝时角色放不开。账套主管不受限；对象的数据权限管理员（`iAdmin`，只管记录级）不免遮。
- 字段名比对时去掉 `B;`、`T;` 这类前缀，报表对象的中文列名（如「原币无税金额」）换成物理列名。
- 单据读取先按列表同一套条件在表头表上探一次：越权直接 403，不走 COM 读取；按类型条件探不到时照常读取，读到后再核对。
- 审计 `detail` 只记置空的字段个数（`masked=<n>`），不记字段名。
- 每个读路由可接受的功能 id 登记在桥的 `PermRegistry*.cs`，登记的 id 已与 U8 授权目录（`UA_Auth`、`UA_Menu`）逐个核对含义，未在 U8 客户端逐个授权点验。
- 字段权限遮蔽用 `PermMask`；字段权限会遮金额时由 `PermMask.WillMaskAmounts` 在查询前判断。
- 超过 100 个编码时快照标 `live`，列表改用 `AA_HoldAuth` 的实时条件。

**功能 id 示例。**

| 范围 | 功能 id（任一） |
| --- | --- |
| 销售订单 | `SA03010104`（查询）、`SA03010201`（列表） |
| 现存量 | `ST020107_01` |
| 总账凭证 | `GL0202`、`GL0201` |
| 客户档案 | `AS011Q`、`AS011` |
| 会计科目 | 任一总账功能 |
| 物料清单 | `BO01001Q` |
| 其他报检单 | `QM02060101`、`QM030601` |
| 其他检验单 | `QM02060201`、`QM030603` |
| 采购结算单 | `PU040305` |
| 出入库调整单（`ia_adjust`） | 入库调整单 `IA1001`、`IA02040201`；出库调整单 `IA1004`、`IA02040301` |
| 存货调价单 | `SA03120202`、`SA0312020301` |

**字段权限对象（`cKey`）按范围。**

| 范围 | U8 字段权限对象 |
| --- | --- |
| `purchase_in`、`purchase_settle` | `24`（采购入库单列表）及采购入库明细报表对象 |
| `arrival`、`purchase_return` | `26`（到货单列表） |
| `purchase_order`、`purchase_requisition`；`reports/order_execution` 的 `type=purchase_order` | `88`（采购订单列表） |
| `other_in`、`other_out`、`sale_out`、`product_in`、`material_out` | `0301`、`0302`、`0303`、`0411`、`0412` |
| `transfer`、`transfer_request`；`shape_change` | `0304`；`0305` |
| `dispatch`、`sale_return`、`sale_return_apply` | `01`、`VCH_01`、`dispatchpriceref`、`SARefDispB` |
| `sale_quote` | `16`（销售报价单列表）、`VCH_16`（销售报价单）、`quotepriceref`（参照报价单） |
| `stock_opening`、`stock_check`、`ia_adjust`、`inventory_price_adjust`；`reports/opening_balance` 的 `module=stock` | 出入库单列表的并集（`24`、`0301`、`0302`、`0303`、`0411`、`0412`） |
| `reports/mgmt/sales` | `0303`：遮 `cogs`、`gross`、`gross_pct`，收入、数量照给 |
| `reports/mgmt/cash_stock` | 只遮 `purchases` 段（`24`）和 `inventory` 段（出入库单并集） |
| `reports/open_orders` | 销售订单 `17`、`VCH_17`、`solist`，加销售订单执行统计表（遮 `open_amount` 等金额） |
| `reports/sales_price_history` | 销售发票 `07`、`VCH_07`、`VCH_13`、`invoicepriceref`（遮 `amount`、`amount_tax`、`unit_price`、`unit_price_tax`） |
| `reports/customer_churn` | 销售发票对象加销售统计表（遮 `revenue_current`、`revenue_baseline`） |
| `reports/receipts_payments` | `side=ar` 为收款单 `VCH_AR48`、`VCH_AR49`，`side=ap` 为付款单 `VCH_AP48`、`VCH_AP49`（遮 `amount`、`refund_amount`、`net_amount`） |
| `reports/purchase_analysis` | `source=invoice` 为采购发票 `25`，`source=receipt` 为 `24`，另加采购综合统计表 |
| `reports/ia_anomalies` | 只遮 `unbilled` 段（`est_amount`），对象 `24` |
| `reports/ia_journal`、`ia_ledger`、`ia_en_summary` | 各自的报表视图对象（流水账 `IA[__]流水账`；明细账 `5a981275-…`、`e41f8866-…`；发出商品汇总表 `463aeba9-…`）加出入库单列表的并集（遮 `*_amt`、`amt`、`unit_cost`）；报表对象上的任何拒绝都按金额组处理 |
| `reports/stock_summary`（`include_amount`）、`reports/stock_age` | 各自的报表对象加出入库单列表的并集（遮 `*_amt`、`unit_cost`、`amount`）；另外没有 `IA3011_01` 时按功能权限遮（`masked_fields: ["amount"]`），两者并集 |
| `reports/qm_*`、`production_daily`、`mo_*`、`arrival_otif`、`sales_otif`、`notes_due`、`cash_flow`、`cash_flow_detail`、`cash_flow_vouchers`、`close_check`、`cost_unit`、`ca_inputs`、`cost_finished`、`cost_wip` | 不遮（只有数量，或 U8 没有对应的字段权限对象） |
| 其余应收应付、票据、总账、档案、`perm/*`、写路由 | 不遮（U8 没有对应的字段权限对象） |
| `sale_order` | `17`、`VCH_17`、`solist` |
| `sale_invoice` | `07`、`VCH_07`、`VCH_13`、`invoicepriceref` |
| `purchase_invoice` | `25` |
| `ar_receipt`、`ar_refund`；`ap_payment`、`ap_refund` | `VCH_AR48`、`VCH_AR49`；`VCH_AP48`、`VCH_AP49` |
| `bom` | `BO26`（物料清单资料查询）。子件存货 `InvCode` 被拒绝时行的 `inv_code` 和替代料的 `inv_code` 一起置空，`Define22`–`37` 对应替代料 `defines` 里的 `define22`–`define37`；物理列名与行键不同的其他列（如 `BaseQtyN` 与 `base_qty_n`）对不上，不遮 |
| 上表没有的单据类型（如生产、质量单据） | 从严：操作员在任一对象上拒绝的字段名，出现在响应里就置空（不展开金额组） |

报表自己的对象（销售订单执行统计表 `SA[__]订单执行统计表`、销售统计表 `SA[__]销售统计表`、采购综合统计表 `PU[__]综合统计表`、收发存汇总表、库龄分析 `STInventoryAge` 等）上被拒绝的是栏目标题（未发货金额、本币金额、价税合计、`Price1`……），对不上响应里的键：这些对象上的任何拒绝都按金额组处理，该范围内的全部金额一起置空。

金额组里的金额列举例：`iPrice`、`iUnitCost`、`iSum`、`iOrderAmt`。`reports/mgmt/meta` 的数据水位给 `gl_content_checksum`（不给金额），并带权限指纹 `perm_fingerprint`（同 `perm/snapshot` 的 `fingerprint`），权限一变按 meta 定的缓存键随之失效。

</details>
