---
title: 报表通用参数
summary: 所有只读报表共用的登录参数、会计期间、翻页、金额、权限与截断规则。
---

报表接口 `POST /v1/co/reports/<名称>` 只读数据库，不写数据。除[公共参数](../../guide/conventions.md#common-params)外，各报表的参数和输出列见各自页面。本页只说明各报表共有的规则，页面里不再重复。

`reports/aggregate`、`reports/consolidation`、`reports/intercompany_match` 和 `mgmt/*` 跨多个账套，要经营管理权限，见 [多账套与公司间](group.md) 与 [经营分析](mgmt.md)。

## 报表页面 {#pages}

| 页面 | 报表 |
| --- | --- |
| [总账与资金报表](gl.md) | `gl_balance`、`gl_aux_balance`、`gl_detail`、`bank_diary`、`cash_diary`、`funds_daily`、`receipts_payments`、`cash_flow`、`cash_flow_detail`、`cash_flow_vouchers`、`opening_balance` |
| [往来报表](arap.md) | `arap_balance`、`arap_aging`、`arap_detail`、`arap_writeoffs`、`arap_pending_vouchers`、`notes_due`、`customer_credit` |
| [库存与存货核算报表](stock.md) | `stock_ledger`、`stock_summary`、`position_stock`、`batch_stock`、`stock_age`、`stock_forecast`、`ia_ledger`、`ia_journal`、`ia_en_summary`、`ia_anomalies` |
| [销售报表](sales.md) | `open_orders`、`sales_price_history`、`customer_churn`、`sales_otif`、`sales_margin`、`dispatch_match`、`price_list`、`order_execution`、`doc_trace` |
| [采购报表](purchase.md) | `purchase_analysis`、`arrival_otif`、`purchase_price_history`、`inspection_pending`、`unbilled_receipts`、`purchase_receipts_daily` |
| [生产、成本与质量报表](production.md) | `bom`、`mo_progress`、`mo_consumption`、`mo_lines`、`mo_allocations`、`material_check`、`production_daily`、`cost_finished`、`cost_unit`、`cost_wip`、`ca_inputs`、`qm_indicators`、`qm_pass_rate` |
| [固定资产报表](fa.md) | `fa_changes`、`fa_depreciation` |
| [账套与结账检查](system.md) | `options`、`close_status`、`close_check`、`account_readiness` |
| [U8 自带报表](uap.md) | `reports/uap/catalog`、`reports/uap/describe`、`reports/uap/run` |
| [经营分析](mgmt.md) | `mgmt/*` |
| [多账套与公司间](group.md) | `reports/aggregate`、`reports/consolidation`、`reports/intercompany_match`、`intercompany/generate_buyer` |

## 参数校验 {#params-validation}

参数在登录 U8 之前全部校验。不合法返回 `400 bad_request`，`field` 指出出错的字段：

- 整数必须是 JSON 整数，布尔必须是 `true` 或 `false`。
- 未知字段一律拒绝。
- 报表只收文档列出的字段；不支持的字段（例如 `account_readiness` 带 `limit`）同样 400。

## 会计年度与期间 {#period}

| 项 | 规则 |
| --- | --- |
| `fiscal_year` | 可选，2000 到 2099。缺省取登录日期 `date` 的年份，与总账凭证相同。响应原样带回。库存与销售类报表不带 `fiscal_year` |
| `year` | 账套库年度，只用来选库，不参与会计年度判断 |
| 期间 | `period`、`period_from`、`period_to` 为 1 到 12，`period_from` 不大于 `period_to`。缺省截止期间：会计年度是登录年度时取登录日期的月份，否则取 12 |
| 日期范围 | 含起止两日。`date_to` 通常缺省为登录日期 `date`；`arrival_otif`、`inspection_pending`、[`mo_allocations`](production.md#mo_allocations) 缺省不设截止日期，`mo_allocations` 的起始日期也可省略。两个日期均给出时，截止日期不得早于起始日期 |
| 期间与日期 | 同时支持两种写法的报表二选一，日期须在同一会计年度 |

## 翻页 {#paging}

- `limit` 控制每页条数，`after` 填上一页响应的 `next`。
- `next` 是不透明游标（1 到 512 个可见 ASCII 字符），翻页时原样传给 `after`。普通报表经 API 返回的末页省略 `next`，直连桥时为 `null`；`reports/uap/*` 经 API 也保留 `next: null`。`next` 缺失或为 `null` 均表示读取结束。
- 翻页时保持筛选条件和排序不变。改变条件后请从第一页重新读取。`mo_lines`、`mo_allocations` 的游标只校验 `date_field`，`stock_forecast` 的游标不校验筛选条件。`inspection_pending`、`unbilled_receipts` 更换筛选条件后使用原游标返回 400。
- 带期初、合计或滚动余额的报表（`gl_detail`、`stock_summary`、`stock_ledger`、`arap_detail` 等）每页都重新汇总，不缓存，翻页越多总开销越大。数据量大时缩小范围或加大 `limit`。
- 滚动余额（`balance`、`carry`）在翻页后由服务按游标重算，接续上一页。
- `bom` 等聚合类报表不分页，见 [截断](#truncation)。

## 金额与余额方向 {#amounts}

| 项 | 规则 |
| --- | --- |
| 金额 | JSON 数字，本币，两位小数，与 `gl/vouchers/load` 的 `debit`、`credit` 一致 |
| 数量、用量 | 六位小数；单位成本、单价通常也是六位小数，以各报表说明为准 |
| 余额方向 | 余额按方向拆成借方、贷方两列（其中一列为 0）；方向字段取 `借`、`贷`、`平` |
| 上级科目 | 余额表中的上级科目已含下级，请勿跨级相加 |

## 截断与合计 {#truncation}

不翻页的聚合类报表用 `limit` 限制返回行数：

- `count` 是本次返回的行数（个别报表是全部行数，见各报表）。
- `truncated` 为 `true` 表示存在未返回的行；缩小条件或加大 `limit`。
- `totals` 覆盖全部符合条件的记录，不受 `limit` 影响。

## 权限 {#permissions}

报表按 U8 操作员的权限过滤，详见 [U8 权限](../../guide/permissions.md)。

| 层级 | 规则 |
| --- | --- |
| 功能权限 | 各报表页的「权限」行列出功能 id，满足任一即可，账套主管不受限。缺少时 `403 no_permission`。需要多项同时具备的报表在其页面单独说明 |
| 数据权限 | 过滤对象（科目、客户、存货、仓库等）见各报表。无权的记录不出现，结果变少仍返回 200 |
| 字段权限 | 无权的金额等字段置为 `null`，响应带 `masked_fields`（字段名列表），不返回 403 |

## 只读与审计 {#readonly}

- 报表路由只查数据库（读线程池），不写数据；除 [U8 自带报表](uap.md) 外也不调用 U8 组件。
- 审计动作为 `report_<名称>`。
- 只读账套上可正常使用。

<details markdown="1"><summary>U8 实现</summary>

**登录的子系统**：桥按报表登录下列子系统。

| 报表 | 子系统 |
| --- | --- |
| `close_status`、`bom`、`account_readiness`、`fa_changes`、`fa_depreciation`、`customer_credit` | SA |
| `gl_balance`、`gl_aux_balance`、`gl_detail` | GL |
| `arap_balance`、`arap_aging`、`arap_detail` | 按 `side`：AR 或 AP |
| `arap_writeoffs`、`arap_pending_vouchers` | 按 `flag`：AR 或 AP |
| `options` | GL |
| `order_execution` | 销售订单 SA，采购订单 PU |
| `doc_trace` | 同起点单据的 `vouchers/load` |
| `stock_ledger`、`stock_summary`、`position_stock`、`batch_stock`、`stock_forecast` | ST |
| `price_list` | `kind=vendor` 为 PU，其余 SA |
| `opening_balance` | `module=stock` 为 ST，`module=arap` 按 `side` 为 AR 或 AP，`module=gl` 为 GL |
| `qm_indicators`、`qm_pass_rate` | 同 `kind` 对应的检验单列表（来料检验单、产品检验单） |
| `production_daily`、`stock_age` | ST |
| `mo_progress`、`mo_consumption` | 同生产订单的 `vouchers/load` |
| `purchase_analysis`、`arrival_otif`、`purchase_price_history`、`unbilled_receipts`、`purchase_receipts_daily` | PU |
| `inspection_pending` | QM |
| `open_orders`、`sales_price_history`、`customer_churn`、`dispatch_match`、`sales_otif`、`sales_margin` | SA |
| `mo_lines`、`mo_allocations`、`material_check` | MO |
| `receipts_payments`、`notes_due` | 按 `side`：AR 或 AP |
| `cash_flow`、`cash_flow_detail`、`cash_flow_vouchers`、`close_check`、`cost_unit`、`ca_inputs`、`cost_finished`、`cost_wip` | GL |
| `bank_diary`、`cash_diary`、`funds_daily` | GL |
| `ia_anomalies`、`ia_journal`、`ia_ledger`、`ia_en_summary` | IA |

</details>
