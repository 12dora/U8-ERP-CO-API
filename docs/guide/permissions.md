---
title: U8 权限
summary: 接口按调用的 U8 操作员检查功能、数据、字段三类权限；被遮蔽的字段为 null 并列在 masked_fields。
---

每次请求均使用请求体中的操作员登录 U8。读取时先查功能权限，再按数据权限（记录级）过滤，最后按字段权限将不可见的列置空。写入的功能权限见下文「写入的功能权限」。令牌层面的权限见 [认证与令牌](auth.md)。

- `meta`、健康检查、`login-check` 不查权限。
- 账套主管的功能权限与数据权限都不受限。
- 请求字段不合法（缺类型、档案类型写错等）返回 400，不会变成 403：校验先于权限。
- 写路由的权限各有规则，写在各接口页上：总账写、生产订单关闭和打开、销售订单和采购订单锁定解锁、应收应付核销与制单、物料清单写入、档案写入。
- 需要预先了解操作员的可见范围时，使用 [权限查询](../ref/system/perm.md)。

## 功能权限 {#function-permission}

读路由（单据类型、档案、报表）按功能 id 检查，读取和列表用同一组 id，任一即可。没有时 403 `no_permission`「没有<功能名>权限」（如「没有销售订单查询权限」）。

- 不带 `type` 的 `workflow/tasks` 仅列出该操作员本人的待办，登录成功即可。
- 授权来自操作员本人或所属角色（不做角色继承）。
- 请求的 `year` 落在年度库启用年度之后（例如省略 `year` 时取登录日期的年份）也按启用年度的授权判断；登录日期不参与。

### 写入的功能权限 {#write-function-permission}

U8 客户端在窗体上检查「录入」「审核」等按钮的权限。业务组件中仅库存组件自行检查；销售、采购、应收应付、生产订单和多数档案的组件不检查，因此由桥检查：

- 桥的 [`writePermission`](../configuration.md#write-permission) 为 `enforce` 时，写入前按 U8 的按钮权限检查，缺少时 403 `no_permission`，如「没有发货单审核（SA03020102）权限」。新安装缺省为 `enforce`。
- 为 `off`（没有这个键时相同）或 `log` 时，这些写入不因缺功能权限被拒绝，能调用写接口的操作员都能执行。
- 总账、核销制单、关闭打开、质检等接口自带检查，不受这个设置影响，所需权限写在各接口页上。
- 账套主管不受限。启用前用 [`perm/check_operations`](../ref/system/perm.md#check-operations) 核对各操作员的授权。

## 数据权限 {#data-permission}

记录级权限与 U8 客户端保持一致：某一业务对象在某类单据或报表上是否受控，须同时满足三条：

1. **账套开关打开**：`AA_BusObject_base` 中该对象记录级控制已开启（`bAuthControl=1`、`iAuthType=0`）。
2. **所属模块的选项打开**：单据、报表所属模块在 `AccInformation` 里对应的权限选项为真（选项名见下面的对照表）。
   - 模块没有该对象的选项时不按该对象过滤。例如库存管理 `ST`、存货核算 `IA` 不控制业务员，采购 `PU` 不控制仓库，清单 `BO` 不控制存货，成本 `CA` 无记录级选项（成本报表不按存货过滤）。
   - 基础档案（`archives/*`）不经模块选项，只按账套开关过滤。
   - 以下项不看模块选项，只按账套开关过滤：固定资产 `FA.bControlByDept`、总账辅助核算 `GL.bPZFZCtlFZ`、质量 `QM` 的客户 / 供应商 / 仓库、生产 `MO` 的存货 / 仓库。
3. **非豁免身份**：操作员既不是账套主管，也不是该对象的数据权限管理员（`AA_holdBusobject.iAdmin=1`）。

上述三条同时成立时，操作员仅可查看已授予查询权限（`R`）的编码，未授予任何权限时无可见数据。涉记录级权限的写路由（锁定、变更、表头修正、税额修正、自定义项写入、应收应付审核与核销制单、采购结算、质检、生产订单、固定资产卡片、总账结转等）与对应单据读路由使用同一套模块门控。

受控对象：客户、供应商、部门、人员、仓库、存货、会计科目、项目（大类 + 编码）、销售类型、采购类型、收发类别、凭证类别。

- 存货分类、客户分类、供应商分类等按分类授权的对象：档案的分类与某个已授分类完全相同才可见，不按前缀匹配。同一对象登记了多个授权维度时按没有授权处理（一行都看不到）。
- 会计科目只在总账选项「明细账查询权限控制到科目」（`GL.bQryCtlSubj`）打开时生效。
  - 范围：科目余额表、辅助余额表、明细账、经营管理损益，以及总账凭证的 `gl/vouchers/load`、`list`、`digest`、`attachments/list`。
  - 整张凭证的全部分录科目都在授权内才可见。
- 总账凭证不按「查询他人凭证控制到操作员」（`bFindVouchCtrl`）过滤；科目档案、应收应付单上的科目不按科目权限过滤。
- 制单人（`user` 对象）不影响读取。

**单据与报表所属模块**（多模块卡片取卡片首个 `cSub_Id`）：

| 模块 | 单据类型与报表 |
| --- | --- |
| `ST`（库存） | 单据：`purchase_in`、`other_in`、`other_out`、`product_in`、`material_out`、`sale_out`、`stock_opening`、`transfer`、`shape_change`、`assembly`、`disassembly`、`transfer_request`、`stock_check`、`position_adjust`、`material_app`、`scrap_record`、`scrap_disposal`、`limit_issue` |
| `ST`（库存） | 报表：现存量、库存台账 / 汇总 / 货位 / 批次 / 库龄 / 展望、库存期初、产成品入库日报、经营管理产量段 |
| `SA`（销售） | `sale_order`、`dispatch`、`sale_invoice`、`sale_return`、`sale_return_apply`、`sale_quote`、`inventory_price_adjust`；销售统计与毛利 / 信用 / 价格表 / 订单执行 / 经营管理销售分析 |
| `PU`（采购） | `purchase_order`、`arrival`、`purchase_invoice`、`purchase_return`、`arrival_reject`、`purchase_requisition`、`purchase_settle`、`vendor_price_adjust`；采购综合统计、到货时效、价格历史、未开票入库、采购入库日报（后三张的入库行仓库按 `ST` 的仓库选项，同 `purchase_in`） |
| `AR` / `AP`（应收 / 应付） | `ar_receipt`、`ar_bill`、`ar_refund`、`ar_note` / `ap_payment`、`ap_bill`、`ap_refund`、`ap_note`；应收 / 应付余额、账龄、明细、核销记录、收付款、到期票据、待制单清单、经营管理往来账期 |
| `IA`（存货核算） | `ia_adjust`；存货流水账 / 明细账 / 发出商品汇总 / 存货核算异常、暂估成本录入 |
| `QM`（质量） | 各类报检单、检验单、不良品处理单、质量统计表及待检队列（按阶段沿用报检单、检验单的规则；客户 / 供应商 / 仓库只按账套开关过滤） |
| `MO` / `BO`（生产 / 清单） | `production_order` 及生产订单报表（`MO`，存货与仓库只按账套开关过滤）；`bom` 及物料清单展开（`BO`，不控存货） |
| `FA`（固定资产） | `fa_card`、固定资产变动单与折旧报表（部门只按账套开关过滤） |
| `GL`（总账） | 总账凭证、科目余额表按 `bQryCtlSubj` 过滤；辅助余额表、明细账、现金流量明细 / 凭证、出纳日记账、经营管理损益、总账结转的辅助项只按账套开关过滤 |
| `CA`（成本） | 完工产品成本汇总 / 明细、在产品成本明细、成本核算期间数据（`CA` 无记录级选项，成本报表不按存货过滤） |
| 无（档案） | `archives/*` 基础档案及档案写入（只看账套开关；`fa_card` 归入 `FA`，当前同样只看账套开关） |

**模块选项对照（`AccInformation.cName`）**：

| 模块 | 对象 → 选项名 |
| --- | --- |
| `ST` | 部门 `bDepartmentCheck`、仓库 `bWarehouseCheck`、存货 `bInventoryCheck`、客户 `bCustomerCheck`、供应商 `bVendorCheck`、收发类别 `bRdFlagCheck`、货位 `bPostionCheck`、制单人 `bOperatorCheck`（不控业务员） |
| `SA` | 部门 `bAuth_Dep`、客户 `bAuth_Cus`、人员 `bAuth_Per`、存货 `bAuth_Inv`、仓库 `bAuth_Wh`、销售类型 `bauth_ST`、供应商 `bAuth_Ven`、制单人 `bMaker`（取反：`True` 表示不控制） |
| `PU` | 部门 `bCheckDepartAuth`、供应商 `bCheckVendorAuth`、存货 `bCheckInvAuth`、人员 `bCheckPersonAuth`、采购类型 `bCheckPurchaseTypeAuth`、制单人 `bCheckMakerAuth`（不控仓库） |
| `AR` / `AP` | 客户 `bCustAuthCtrl` / 供应商 `bVendAuthCtrl`、部门 `bDeptAuthCtrl`、人员 `PersonAuthCtrl`、制单人 `UserAuthCtrl` |
| `IA` | 部门 `bDepartmentCheck`、仓库 `bWarehouseCheck`、存货 `bInventoryCheck`、制单人 `bOperatorCheck`（不控业务员、客户、供应商） |
| `QM` | 主开关 `bAuthControl` 须同时打开；部门 `bDepAuthControl`、存货 `bInvAuthControl`（与主开关做与）；客户 / 供应商 / 仓库只按账套开关 |
| `MO` / `BO` | 部门 `bCheckDepartAuth`、制单人 `bCheckMakerAuth`；`BO` 不控存货；`MO` 存货与仓库只按账套开关 |
| `FA` | 部门 `bControlByDept` 不参与门控，只按账套开关 |
| `GL` | 科目 `bQryCtlSubj`；辅助核算（部门 / 人员 / 客户 / 供应商 / 项目）`bPZFZCtlFZ` 不参与门控，只按账套开关 |

读取行为：

| 情形 | 列表（`vouchers/list`、`archives/list`、`stock/current`、`stock/position_moves`、`stock/serials`、`stock/serial_history`、`gl/vouchers/list`、报表） | 读取单张（`vouchers/load`、`archives/get`、`gl/vouchers/load`、`workflow/state`、`history`） |
| --- | --- | --- |
| 表头对象不在授权内 | 这一行不出现，200 | 403 `no_permission`「没有该单据的数据权限」（档案是「没有该档案的数据权限」） |
| 受控列为空 | 这一行不出现（本来可为空的列除外：如采购入库单上的客户，采购、库存单据的业务员，收付款单与应收应付单的部门和业务员） | 403 |
| 存货、表体仓库：表体一行都不在授权内 | 单据不出现 | 403 |
| 存货、表体仓库：部分行在授权内 | 单据出现 | 整张返回全部行（同 U8 卡片） |
| 调拨单 | 调出、调入两个仓库都要在授权内 | 同左，否则 403 |
| 单据不存在 | — | 404 |

- 模块选项打开时，桥与 U8 客户端有两处差异（选项关闭时结果一致）：

  | 项目 | U8 客户端 | 桥 |
  | --- | --- | --- |
  | 表头部门、业务员、销售类型为空 | 放行 | 必控的表头列拒绝空值 |
  | 卡片表体仓库、存货 | 要求全部非空行都在授权内 | 任一行在授权内即放行 |
- 客户收货地址（`customer_address`）按客户过滤；客户、供应商存货对照（`customer_inventory`、`vendor_inventory`）按往来单位和存货过滤（供应商存货对照的编码另含供应类型）。自定义项（`user_define`）不按档案值过滤。
- 列表因数据权限变少或变空时照常 200；游标和 `watermark` 的语义不变。
- `workflow/tasks` 去掉操作员没有查询功能权限的单据类型的待办，不按档案对象过滤。
- `stock/serial_history` 里发货单、退货单、发票、拣货单、生产订单上的行按各自单据的查询权限和数据权限过滤，见[序列号查询](../ref/stock/serials.md#history)。
- 经营管理报表：
  - `reports/mgmt/pnl` 的 `dims` 含 `dept` 时，聚合前按部门数据权限去掉部门不在授权内的分录（没有部门的分录照常计入）。
  - `dims` 含 `item` 时按项目同样过滤（只看账套开关，不看 `GL.bPZFZCtlFZ`）。
  - 不按部门、项目时只按科目过滤。
  - `reports/mgmt/meta` 只查结账类功能权限，不按记录过滤。
- 各报表的过滤对象见各报表页。

## 字段权限与 masked_fields {#field-permission}

操作员对某个字段没有查看权限时，读路由成功（200）后统一遮一次：

- 被拒绝的字段置为 `null`，行、单据照给，不返回 403。
- 响应体加 `masked_fields`：本次响应里出现并被置空的字段名，排序去重；没有则不带。
- 字段名不分大小写比对。

各处的表现：

- `vouchers/load` 的 `head`、`lines`、`positions` 的值可以是 `null`，顶层带 `masked_fields`。单号、审核人、审核日期列被拒绝时，顶层 `code`、`state` 和 `wf` 的 `verifier`、`verified_at` 同样是 `null`；发票 `state` 的 `arap_verifier`、`arap_verified_at` 按应收、应付审核人和日期列遮。
- `load_many` 每个条目带各自的 `masked_fields`，信封上为其并集；未读到的条目（带 `error`）不遮蔽。
- 库存单据的货位列无权查看时，`lines[].positions[].cposcode` 和 `lines[].serials[]` 的 `position`、`in_position` 一并置空。
- `list`、`search` 按列表键对应的物理列遮，与 `load` 一致：例如 `cWhCode` 被拒绝时 `load` 的 `cwhcode` 和列表的 `wh_code` 都是 `null`。`id`、`verified`、`closed`、`red`、`ufts` 是主键、状态和行版本，不遮。
- `vouchers/parity` 的 `code` 按单号列遮；违规项的 `expected`、`actual` 在 `column` 所指的列无权查看时置空。
- 单据追溯（`reports/doc_trace`）的每个节点为一张单据，`code`、`date` 按节点对应的单据类型遮蔽。
- 单据类型的字段权限仅用于单据。报表、库存流水和序列号查询非单据（U8 报表另有独立的字段权限对象），仅遮蔽金额和单价，通用键名及累计、相减得到的数量照常返回。
- 无权查看的列不能当查询条件，见 [查询条件](#field-permission-query)；其他请求列出的行不因字段权限变化。
- `fields` 投影时 `items[].masked_fields` 总是保留；`compact=true` 去掉值为 `null` 的键，被遮的字段名仍在 `masked_fields` 里。
- 预演响应的 `docs` 映像（含顶层 `code`）同样按字段权限遮蔽，见 [写入](writes.md#dry-run-response)。

### 查询条件 {#field-permission-query}

`vouchers/list`、`vouchers/search` 的筛选、排序落在操作员无权查看的列上时，整个请求返回 403 `no_permission`，`field` 为该请求字段。是否可见与遮蔽采用同一判断（含金额组）。

- 筛选：单号、来源单号、往来单位、部门、业务员、仓库、制单人、存货、日期、核销状态、表头自定义项。已审核、已关闭、主键（`source_id`）和不按单据列的条件不受限。
- 排序：`order` 为 `desc`（按单据日期降序，`next` 含日期）时单据日期无权查看即 403，`field` 为 `order`。
- 报表的条件不受字段权限限制，只有 `reports/dispatch_match` 的 `open_only` 按未收款金额计算，金额无权查看时 403。

**金额组（从严）。** 某对象上拒绝了任一金额列（单价、成本、金额、税额、价税合计等），该范围内响应里的全部金额列一起置空，以免由同行其他金额反推。

- 连同桥起的金额别名一起置空：`amount`、`amt`、`nat_amount`、`*_amount`、`cogs`、`gross`、`open_amount`、`settled` 等（含 `vouchers/load` 的 `state.settled`）。
- 数量只在本身被拒绝时置空。
- 因此可能比 U8 界面多遮。

**排序不泄露金额。** 字段权限遮蔽金额时，报表不再按金额排序或截断，改按键或数量排序，并在响应中回显实际使用的排序：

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

- 读路由缓存权限快照（含字段权限）`permCacheSeconds` 秒（缺省 60，0 到 3600，0 不缓存），最多 256 条。写路由每次重新读取。缓存键是账套、请求年度、登录年度、模块选项摘要、操作员；该操作员登录失败时清掉。
- 在 U8 里修改模块数据权限选项后立即生效（每次读请求查一次 `AccInformation` 选项）。
- 账套开关（`AA_BusObject_base`）与授权行的变更，最长 `permCacheSeconds`（缺省 60 秒）后生效。
- 写路由的权限检查（总账写、生产订单关闭和打开、销售订单和采购订单锁定解锁、档案写入）每次现读。
- 某个对象的授权超过 100 个编码时，列表改用实时条件，单张读取、档案读取和物料清单也实时查。

<details markdown="1"><summary>U8 实现</summary>

**数据来源。**

- 功能权限读 `UFSYSTEM..UA_HoldAuth`：操作员本人（`iIsUser=1`）或所属角色（`UA_Role`，不做角色继承）持有该功能 id。
- 年度窗口：请求的 `year`（账套库年度）或服务该年度的年度库的启用年度（`UFSYSTEM..UA_AccountDatabase` 中不晚于 `year` 的最大 `iBeginYear`，读不到取 `year`）。U8 的授权挂在年度库的启用年度下。
- 账套主管：本人或所属角色在这两个年度之一持有 `admin` / `Admin`。
- 数据权限：
  - 开关 `AA_BusObject_base.bAuthControl=1`；数据权限管理员 `AA_holdBusobject.iAdmin=1`。
  - 授权行 `AA_HoldAuth`，`cFuncId` 含 `R` 为查询权限；人员的授权行在 `person` 或 `hr_hi_person`。
- 按分类授权的对象登记在 `AA_AuthClassSet`。
  - 档案表上的分类列取自 `AA_AuthClassDic_Base.cBusObCCode`（存货 `cInvCCode`、客户 `cCCCode`、供应商 `cVCCode`）。
  - U8 授整个分类子树时上级和每个下级分类都各写一行，档案只挂在末级分类上。
  - 账套里没有这两张表时按档案编码比。
- 模块选项映射表是随桥内嵌的版本化数据文件 `co/bridge/res/perm-module-options.json`。
  - 启动时加载并做标识符白名单校验，非法文件拒绝启动。
  - `PermModuleOptions` 从 `AccInformation` 一次读出（含 `GL.bQryCtlSubj`）；标为 `verified: false` 的选项不参与门控。
  - 「查询他人凭证控制到操作员」为 `bFindVouchCtrl`。
  - 总账凭证按整张凭证的全部分录科目判断（从严口径）。
- 字段权限读 `AA_ColumnAuth`。
  - 只认字段权限开关已打开的对象（`AA_BusObject_base` 里 `iAuthType=1`、`bAuthControl=1`；记录级是 `iAuthType=0`），`cFuncID` 含 `N` 的行是「不能查看」。
  - U8 是拒绝清单：没有行即可见。本人的拒绝与所属角色的拒绝取并集。
  - 本人在同一对象、同一字段上有不含 `N` 的行时角色的拒绝不算；本人已拒绝时角色放不开。
  - 账套主管不受限；对象的数据权限管理员（`iAdmin`，只管记录级）不免遮。
- 字段名比对时去掉 `B;`、`T;` 这类前缀，报表对象的中文列名（如「原币无税金额」）换成物理列名。
- 单据读取先按列表同一套条件在表头表上探一次：越权直接 403，不读单据；读完再核对一次，读取期间被改到权限之外的也是 403，期间被删除的是 404。
- 审计 `detail` 只记置空的字段个数（`masked=<n>`），不记字段名。
- 每个读路由可接受的功能 id 登记在桥的 `PermRegistry*.cs`，对应 U8 授权目录（`UA_Auth`、`UA_Menu`）。
- 物理列与响应键名的对应由列表定义得出（`ListSql.ColumnKeys`、`PermColumnKeys`），新增列表类型或附加列不用另登记。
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
| 供应商存货调价单 | 查询 `PU061502`、列表 `PU0620`；录入 `PU061501`、审核 `PU061503`、弃审 `PU061504`、删除 `PU061506` |
| 供应商存货价格表（`reports/price_list` 的 `kind=vendor`） | `PU060102`、`PU060105`、`PU060106` |

**字段权限对象（`cKey`）按范围。**

| 范围 | U8 字段权限对象 |
| --- | --- |
| `purchase_in`、`purchase_settle` | `24`（采购入库单列表）及采购入库明细报表对象 |
| `arrival`、`purchase_return` | `26`（到货单列表） |
| `purchase_order`、`purchase_requisition`；`reports/order_execution` 的 `type=purchase_order` | `88`（采购订单列表） |
| `other_in`、`other_out`、`sale_out`、`product_in`、`material_out` | `0301`、`0302`、`0303`、`0411`、`0412` |
| `transfer`、`transfer_request`；`shape_change` | `0304`；`0305` |
| `scrap_record`；`scrap_disposal` | `0314`；`0315` |
| `limit_issue` | `0310` |
| `dispatch`、`sale_return`、`sale_return_apply` | `01`、`VCH_01`、`dispatchpriceref`、`SARefDispB` |
| `sale_quote` | `16`（销售报价单列表）、`VCH_16`（销售报价单）、`quotepriceref`（参照报价单） |
| `stock_opening`、`stock_check`、`ia_adjust`、`inventory_price_adjust`；`reports/opening_balance` 的 `module=stock` | 出入库单列表的并集（`24`、`0301`、`0302`、`0303`、`0411`、`0412`） |
| `reports/mgmt/sales` | `0303`：遮 `cogs`、`gross`、`gross_pct`，收入、数量照给 |
| `reports/mgmt/cash_stock` | 只遮 `purchases` 段（`24`）和 `inventory` 段（出入库单并集） |
| `reports/doc_trace` | 随每个节点的单据类型 |
| `reports/order_execution` 的 `type=sale_order` | 销售订单的对象（遮金额） |
| `reports/dispatch_match` | 发货单的对象（`01` 等），遮 `*_amount`、`open_receipt` |
| `reports/open_orders` | 销售订单 `17`、`VCH_17`、`solist`，加销售订单执行统计表（遮 `open_amount` 等金额） |
| `reports/sales_price_history` | 销售发票 `07`、`VCH_07`、`VCH_13`、`invoicepriceref`（遮 `amount`、`amount_tax`、`unit_price`、`unit_price_tax`） |
| `reports/customer_churn` | 销售发票对象加销售统计表（遮 `revenue_current`、`revenue_baseline`） |
| `reports/receipts_payments` | `side=ar` 为收款单 `VCH_AR48`、`VCH_AR49`，`side=ap` 为付款单 `VCH_AP48`、`VCH_AP49`（遮 `amount`、`refund_amount`、`net_amount`） |
| `reports/purchase_analysis` | `source=invoice` 为采购发票 `25`，`source=receipt` 为 `24`，另加采购综合统计表 |
| `reports/ia_anomalies` | 只遮 `unbilled` 段（`est_amount`），对象 `24`；`unbooked` 段没有金额 |
| `reports/purchase_price_history` | 随来源单据：订单 `88`，入库单 `24`，发票 `25`（遮 `amount`、`amount_tax`、`unit_price`、`unit_price_tax`） |
| `reports/unbilled_receipts` | 对象 `24`（遮 `est_amount`） |
| `reports/purchase_receipts_daily` | 对象 `24` 加采购综合统计表（遮 `amount`） |
| `reports/ia_journal`、`ia_ledger`、`ia_en_summary` | 各自的报表视图对象（流水账 `IA[__]流水账`；明细账 `5a981275-…`、`e41f8866-…`；发出商品汇总表 `463aeba9-…`）加出入库单列表的并集（遮 `*_amt`、`amt`、`unit_cost`）；报表对象上的任何拒绝都按金额组处理 |
| `reports/stock_summary`（`include_amount`）、`reports/stock_age` | 各自的报表对象加出入库单列表的并集（遮 `*_amt`、`unit_cost`、`amount`）；另外没有 `IA3011_01` 时按功能权限遮（`masked_fields: ["amount"]`），两者并集 |
| `reports/stock_ledger`、`sales_otif`、`arrival_otif`、`inspection_pending`、`stock/position_moves`、`stock/serials`、`stock/serial_history` | 不遮（没有金额） |
| `reports/qm_*`、`production_daily`、`mo_*`、`notes_due`、`cash_flow`、`cash_flow_detail`、`cash_flow_vouchers`、`close_check`、`cost_unit`、`ca_inputs`、`cost_finished`、`cost_wip` | 不遮（只有数量，或 U8 没有对应的字段权限对象） |
| 其余应收应付、票据、总账、档案、`perm/*`、写路由 | 不遮（U8 没有对应的字段权限对象） |
| `sale_order` | `17`、`VCH_17`、`solist` |
| `sale_invoice` | `07`、`VCH_07`、`VCH_13`、`invoicepriceref` |
| `purchase_invoice` | `25` |
| `vendor_price_adjust`（表头按部门、业务员过滤，表体按供应商、存货过滤） | `pu03` |
| `ar_receipt`、`ar_refund`；`ap_payment`、`ap_refund` | `VCH_AR48`、`VCH_AR49`；`VCH_AP48`、`VCH_AP49` |
| `bom` | `BO26`（物料清单资料查询）。子件存货 `InvCode` 被拒绝时行的 `inv_code` 和替代料的 `inv_code` 一起置空，`Define22`–`37` 对应替代料 `defines` 里的 `define22`–`define37`；物理列名与行键不同的其他列（如 `BaseQtyN` 与 `base_qty_n`）对不上，不遮 |
| 上表没有的单据类型（如生产、质量单据） | 从严：操作员在任一对象上拒绝的字段名，出现在响应里就置空（不展开金额组） |

报表自己的对象上，被拒绝的是栏目标题（未发货金额、本币金额、价税合计、`Price1`……），对不上响应里的键。

- 这些对象上的任何拒绝都按金额组处理，该范围内的全部金额一起置空。
- 例如销售订单执行统计表 `SA[__]订单执行统计表`、销售统计表 `SA[__]销售统计表`、采购综合统计表 `PU[__]综合统计表`、收发存汇总表、库龄分析 `STInventoryAge`。

金额组里的金额列举例：`iPrice`、`iUnitCost`、`iSum`、`iOrderAmt`、发货单行的累计开票金额 `iSettleNum`，收付款单的 `iAmount`、`iAmount_f`、`iAmt`、`iRAmt`（列表键 `amount_fc`）。

`reports/mgmt/meta` 的数据水位给 `gl_content_checksum`（不给金额），并带权限指纹 `perm_fingerprint`（同 `perm/snapshot` 的 `fingerprint`）；权限一变，按 meta 定的缓存键随之失效。

</details>
