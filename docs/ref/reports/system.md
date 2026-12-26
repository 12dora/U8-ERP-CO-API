---
title: 账套与结账检查
summary: 读取系统选项、各模块月结状态、月末结账前检查和账套体检。
---

本页报表说明账套的设置与状态：系统选项、各期间各模块是否已结账、阻塞结账的单据，以及新账套能否用于写操作。通用规则见 [报表通用参数](overview.md)。

结账动作本身用 `periods/close`，见 [月末结账](../period/close.md)；本页只读。

## 系统选项 {#options}

按子系统读取 U8 系统选项：选项名、标题、类型、原始值和缺省值。

```op
POST reports/options
```

<!-- params -->

**输出**：`{"ok", "sys_id", "fiscal_year", "items"}`。`items` 按选项编号、选项名排序：

| 列 | 含义 |
| --- | --- |
| `name`、`id` | 选项名、选项编号 |
| `caption` | U8 的选项标题 |
| `type` | 选项类型 |
| `value` | 选项值（库里的原始文本） |
| `default` | 缺省值 |
| `visible`、`enabled` | 界面是否显示、是否可用 |
| `redacted` | 口令、密钥类选项为 `true`，此时 `value`、`default` 为 `null` |

`sys_id` 为 `AR`、`AP` 时另给 `writeoff_by_line`，按当前选项取值，不受 `fiscal_year`、`names` 影响：

- `true`：核销方式（应收 `iGatherVertStyle`、应付 `iDealVertStyle`）为 3（按行核销），[`arap/writeoff`](../arap/writeoff.md#writeoff) 的 `line_id` 按行落账。
- `false`：只收与按行先后分摊相同的按行项。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "sys_id": "GL", "names": ["bExampleOption"]}
```

```json 响应
{"ok": true, "sys_id": "GL", "fiscal_year": null, "items": [
  {"name": "bExampleOption", "id": "101", "caption": "示例选项", "type": "bool", "value": "True", "default": "False", "visible": true, "enabled": true}]}
```

- `value`、`default` 不做类型转换：布尔值写法不统一（`True`、`false`、`1`、`0` 等），`value` 为空时 U8 界面按 `default` 显示；库里为 NULL 的为 `null`。
- 选项名含 `pwd`、`password`、`passwd`、`psw`、`secret`、`key`（不分大小写）的按口令、密钥处理。
- 界面上隐藏的选项（`visible` 为 `false`）也返回。
- 一次返回全部结果，不收 `after`、`limit`。给出 `fiscal_year` 时只读该年度的分年度选项，不与当前选项合并。

**权限**：功能权限按 `sys_id` 的选项查询：总账 `GL010801`、应收 `AR0808`、应付 `AP0808`、销售 `SA0201`、采购 `PU0205`、库存 `ST0000001`、存货核算 `IA000001`、成本 `CA010101`。没有记录级和字段级权限。

## 月结状态 {#close_status}

按期间列出各模块是否已结账。

```op
POST reports/close_status
```

<!-- params -->

**输出**：`{"ok", "fiscal_year", "modules", "periods"}`。

| 列 | 含义 |
| --- | --- |
| `modules` | 固定为 `SA` 销售、`PU` 采购、`ST` 库存、`IA` 存货核算、`GL` 总账、`AR` 应收、`AP` 应付、`CA` 成本、`FA` 固定资产 |
| `periods[].period` | 该年度已建立的期间（1 到 12，升序） |
| `periods[].closed` | `{模块: 布尔}`，该期间各模块是否已结账 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "modules": ["SA", "PU", "ST", "IA", "GL", "AR", "AP", "CA", "FA"],
 "periods": [{"period": 1, "closed": {"SA": true, "PU": true, "ST": true, "IA": true, "GL": true, "AR": true, "AP": true, "CA": false, "FA": false}}]}
```

- 年度没有建立期间时 `periods` 为空数组，不返回 404。

**权限**：功能权限 总账「结账」`GL1512`、「反结账」`GL1520`、余额表 `GL030301`、明细账 `GL0305` 任一。

## 月末结账检查 {#close_check}

查询指定会计期间各模块是否已结账，以及未结账模块阻塞结账的单据数量，每项最多返回 5 个示例单号。

```op
POST reports/close_check
```

<!-- params -->

**输出**：`{"ok", "fiscal_year", "period", "closed", "checks"}`。

| 列 | 含义 |
| --- | --- |
| `closed` | `{SA, PU, ST, IA, GL, AR, AP, CA, FA}` 布尔；该期间没有结账记录时均为 `false` |
| `checks[].module`、`checks[].item` | 模块与检查项，见下表 |
| `checks[].count` | 挡着结账的单据张数（0 也列出） |
| `checks[].samples` | 最多 5 个示例单号，按单号排序 |

`checks` 只列未结账模块相关的检查项；模块全部结账时为空数组。

| `module` | `item` | 内容 |
| --- | --- | --- |
| SA | `unaudited_dispatch` | 本期未审核的发货单（退货单） |
| SA | `unaudited_sale_invoice` | 本期未复核的销售发票 |
| PU | `unaudited_purchase_invoice` | 日期在本期末及以前、未复核的采购发票 |
| ST | `unverified_purchase_in`、`unverified_product_in`、`unverified_material_out`、`unverified_sale_out`、`unverified_other_in`、`unverified_other_out` | 本期未审核的采购入库、产成品入库、材料出库、销售出库、其他入库、其他出库单 |
| GL | `unposted_vouchers` | 本期未记账的凭证（作废的不算，`samples` 如「记-0001」） |
| GL | `pl_not_transferred` | 本期没有期间损益结转凭证时，借贷尚未结平的损益类末级科目个数（`samples` 是科目编码）；已有结转凭证时为 0 |
| IA | `unbooked_ia` | 本期已审核、存货核算未记账的库存单据（口径同 [`ia_anomalies`](stock.md#ia_anomalies) 的 `unbooked`，不含不参与成本核算的仓库，按单据算） |
| AR、AP | `unvouchered_ar`、`unvouchered_ap` | 本期审核登记、未制单的应收、应付单据（单据类型加单号算一张；`samples` 是单号） |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period": 1}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period": 1,
 "closed": {"SA": true, "PU": true, "ST": false, "IA": false, "GL": false, "AR": true, "AP": true, "CA": false, "FA": false},
 "checks": [
  {"module": "ST", "item": "unverified_sale_out", "count": 1, "samples": ["0000000123"]},
  {"module": "GL", "item": "unposted_vouchers", "count": 0, "samples": []}]}
```

- 检查条件与月末结账（`periods/close`）的结账前检查共用，此处统计数量。
- 库存单据按单据日期在本期数，采购发票按日期在本期末及以前数。
- 应收、应付的未制单只有往来选项要求月末结账前全部制单时才挡结账，本报表一律列出个数。
- 盘点单、调拨单、组装拆卸单、货位调整单、报废单和库存期初单据也会挡库存结账，本报表不列。

**权限**：功能权限同 [`close_status`](#close_status)；无数据权限、字段权限。

## 账套体检 {#account_readiness}

检查新建或引入的账套能否用于写操作、缺失项及补救方式。

```op
POST reports/account_readiness
```

<!-- params -->

十项检查只读目录、配置表和小表，不扫单据表，正式账套上也可运行。补齐流程见 [部署](../../getting-started.md)。

请求只收公共字段和 `as_of`，其他字段（含 `fiscal_year`、`after`、`limit`）一律 `400 bad_request`。

**输出**：登录和权限通过即返回 200，问题都在 `checks` 里，不报 409。

| 列 | 含义 |
| --- | --- |
| `overall` | 各项中最差的一个：`fail` > `unknown` > `warn` > `ok` |
| `as_of` | 实际检查的日期（请求的 `as_of`，缺省为登录日期） |
| `server_today` | 数据库服务器的当天 |
| `acc` | 账套号 |
| `checks[].id` | 检查项，也是 `getting-started.md` 中对应小节的锚点 |
| `checks[].title` | 检查项名称 |
| `checks[].status` | `ok`；`warn` 能用，但有缺省值或余量不足；`fail` 会让写操作失败；`unknown` 查不了，例如桥的 SQL 登录读不到 `UFSYSTEM` |
| `checks[].detail` | 只有计数、日期、缺的编号，不含业务数据 |
| `checks[].fix_hint` | 修复建议（中文一句）；`ok` 时为 `null` |
| `checks[].docs_anchor` | `getting-started.md#<id>` |
| `checks[].safe` | 恒为 `true`：检查只读 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "as_of": "2026-06-15"}
```

```json 响应
{"ok": true, "overall": "fail", "as_of": "2026-06-15", "server_today": "2026-06-15", "acc": "801",
 "checks": [
  {"id": "patches", "title": "账套补丁", "status": "warn", "detail": "账套库补丁记录 10 条，系统库 12 条",
   "fix_hint": "用 DBEnginSys.exe -all 只勾本账套重放补丁…", "docs_anchor": "getting-started.md#patches", "safe": true},
  {"id": "years", "title": "年度账", "status": "ok", "detail": "已建年度 2026–2026",
   "fix_hint": null, "docs_anchor": "getting-started.md#years", "safe": true},
  {"id": "calendar", "title": "工作日历", "status": "fail", "detail": "SYSTEM 日历没有日子",
   "fix_hint": "在基础档案中延长工作日历…", "docs_anchor": "getting-started.md#calendar", "safe": true}]}
```

示例只列三项；实际 `checks` 总是十项，顺序同下表。

| `id` | 检查项 |
| --- | --- |
| [`patches`](../../getting-started.md#patches) | 账套库有补丁记录表，审批流表有补丁加的 `signatureid` 列；补丁记录条数与系统库比较 |
| [`years`](../../getting-started.md#years) | 本账套未删除的年度覆盖 `as_of` 和服务器当天；`detail` 给出已建年度范围 |
| [`calendar`](../../getting-started.md#calendar) | 系统工作日历的最后一天 |
| [`yearly_config`](../../getting-started.md#yearly_config) | 按年度的配置表（现金流量取数、应收应付科目、结算方式科目、科目编码级次、年度选项等）在每个已建年度的行数 |
| [`pu_opening`](../../getting-started.md#pu_opening) | 采购管理启用日期与启用年度的期初记账标志，同 [`opening_balance`](gl.md#opening_balance) |
| [`vendor_extradefine`](../../getting-started.md#vendor_extradefine) | 账套库有供应商自定义项表 `Vendor_extradefine` |
| [`modules`](../../getting-started.md#modules) | SA、PU、ST、AR、AP、GL、QM、MO、BO 都有启用日期；IA 可选 |
| [`prior_gl_close`](../../getting-started.md#prior_gl_close) | 同记账闸门：取 `as_of` 与服务器当天中较晚那天的年、月，查该年 1 到 12 期第一个未结账期间，以及上年度和更早年度的未结账月份 |
| [`workflow`](../../getting-started.md#workflow) | 来料检验单（QM03）、产品检验单（QM04）各有启用的审批流；登录操作员在 U8 中对应了人员 |
| [`defaults`](../../getting-started.md#defaults) | 本位币、缺省采购类型、末级收发类别收和发各至少一个、单据编号规则 |

各项不通过的情形和修法：

| `id` | `fail` / `warn` | 修法 |
| --- | --- | --- |
| `patches` | `fail`：没有补丁表，或账套库 0 条而系统库有。<br>`warn`：缺 `signatureid` 列，或账套库条数少于系统库（可能没重放完；系统库也记录只改系统库的补丁） | 用 U8 的 `DBEnginSys.exe -all` 只勾本账套重放补丁 |
| `years` | `fail`：任一日期不在已建年度内 | 在系统管理建立年度账 |
| `calendar` | `fail`：表不存在、没有日子，或早于 `as_of` 或当天。<br>`warn`：离当天不到 30 天 | 在基础档案延长工作日历 |
| `yearly_config` | `fail`：起始年度有行、之后某个不晚于 `as_of` 和服务器当年的年度为 0（`detail` 列出「表 年度」）。<br>`warn`：为 0 的只有更晚的年度。只有一个年度时 `ok` | 见表后 |
| `pu_opening` | `fail`：没有启用日期，或期初未记账 | `openings/post`，参数 `{"module":"pu","action":"post"}`，见 [期初记账](../period/openings.md) |
| `vendor_extradefine` | `fail`：没有这张表时供应商档案写入失败 | 建空表 `Vendor_extradefine`（主键 `cVenCode`，先备份） |
| `modules` | `fail`：必需的子系统没启用。<br>`warn`：只缺 IA | 在系统管理或企业应用平台启用子系统（没有 API） |
| `prior_gl_close` | `fail`：第一个未结账期间早于上月（`detail` 如「本年 1–9 期总账未结账，本月凭证不能记账」）、本月已结账，或本月是 1 月而上年度有未结账月份。<br>`warn`：只差上月没结账（月初的正常时间差），或本月能记账但更早年度仍存在未结账月份，或没有该年度记录 | 见表后 |
| `workflow` | `fail`：缺任一项 | 在 U8 审批流设计器发布；在 U8 中为操作员关联人员 |
| `defaults` | `fail`：没有本位币。<br>`warn`：缺其余任一项 | 用档案接口 `currency`、`purchase_type`、`rd_style` 补；编号规则用 U8 单据编号设置 |

- `prior_gl_close` 的修法：按顺序在 U8 里结账，或在测试账套上用 `periods/close` 的 `through` 逐月结到上月（`fix_hint` 给出具体的 `fiscal_year`、`period`）。
- `yearly_config` 的修法：建立年度账会拷贝科目编码、级次和年度选项；应收应付科目、现金流量取数、结算方式科目在 U8 对应设置中补齐。
- `date` 不在任何已建年度内时 U8 登录失败（`422 login_failed`「不存在的年度」），到不了体检。
  - 此时用已有年度中的一天登录（例如起始年度的最后一天），体检仍按服务器当天检查缺的年度。
- `ok` 只说明这十项条件具备，不保证所有写操作均可成功。
- 读系统库的三项（`patches` 的系统库条数、`years`、`modules`）读不到时该项为 `unknown`，`fix_hint` 提示给桥的 SQL 登录授予系统库的 `SELECT`。
- 其他项查询出错同样只让该项 `unknown`。

- 整个体检约十几条小查询，与其他报表共用 75 秒的期限。

**权限**：账套主管，或有总账「结账」`GL1512`、「凭证整理」`GL0202` 的操作员；没有时 `403 no_permission`。不按记录过滤。

<details markdown="1"><summary>U8 实现</summary>

**close_status**：登录子系统 SA。结账状态取 `GL_mend`。

**close_check**：登录子系统 GL。发货单、销售发票、采购发票、总账、往来的条件在 `PeriodCloseSql`；库存单据取自库存结账逐条查的那份（`PeriodStockSql.Unaudited`）。`closed` 该期间在 `GL_mend` 里没有记录时均为 `false`。

**account_readiness**：登录子系统 SA。

- `patches`：补丁记录表 `UA_PatchList`（账套库与 `UFSYSTEM..UA_PatchList` 比条数），`WFAudit` 表的 `signatureid` 列。
- `years`：`UFSYSTEM..UA_Period`。
- `calendar`：`bas_calendardetail` 中 SYSTEM 日历（`CalendarId=1`）。
- `yearly_config`：`GL_CashItemDataSource`、`Ap_InputCode`、`AP_OppCodeSet`、`AP_CtrlCodeSet`、`Ap_SStyleCode`、`code`、`GradeDef_Base` 的科目编码级次、`AccInformation_Year`。年度名单取 `UA_Period`，读不到时取 `GL_mend`。
- `pu_opening`：`AccInformation` 的 `dPUStartDate` 与启用年度 `GL_mend` 第 0 期的 `bflag_PU`。
- `modules`：`UFSYSTEM..UA_Account_sub`（`iYear=9999`）。
- `prior_gl_close`：同记账闸门，查 `GL_mend` 各期。
- `workflow`：`Table_WorkFlowRelease` 中 `Status=0` 的启用审批流；操作员对应人员取 `UserHrPersonContro`。
- `defaults`：本位币 `foreigncurrency.iotherused=-1`、缺省采购类型 `PurchaseType.bDefault=1`、`Rd_Style` 末级收发类别、`VoucherNumber` 单据编号规则。
- 读 `UFSYSTEM` 的三项用请求连接的三段式名称，与权限快照（`UFSYSTEM..UA_HoldAuth`）同一个登录。服务器当天取 `GETDATE()`。

</details>
