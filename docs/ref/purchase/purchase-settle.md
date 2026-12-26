---
title: 采购结算
summary: 把采购入库单与采购发票配对结算，支持整张发票自动结算和手工结算。
types: purchase_settle
---

采购结算单（`purchase_settle`，U8 卡片 99）记录入库单与发票的配对结果。写入有两种：参照[采购发票](purchase-invoice.md)整张自动结算，或按调用方给的配对手工结算。结算单没有审核，只有制单人；修改和审核 400（U8 里也没有）。

手工结算和自动结算都按[写入策略](../../guide/writes.md)放行，不属于默认关闭的写入。行主键是结算行 `ID`。

## 读取 {#load}

按主键读取采购结算单。读取只查表。

```op
POST vouchers/load
type: purchase_settle
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_settle", "id": 1000150}
```

```json 响应
{"ok": true, "type": "purchase_settle", "id": 1000150, "code": "000000000000001",
 "head": {"cvencode": "V900001", "ven_name": "示例供应商"},
 "lines": [{"iSVQuantity": "10", "in_code": "0000000140", "invoice_code": "I0000001", "in_qty": "10", "invoice_qty": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": "", "line_count": 1, "accounted_lines": 0,
           "accounted": false, "invoice_count": 1, "receipt_count": 1}}
```

| 键 | 说明 |
| --- | --- |
| `id`、`code` | `id` 是结算单主键 `PSVID`，`code` 是结算号 `cSVCode` |
| `head` | 结算单表头的原列，另加供应商名称 `ven_name`、`ven_abbname` |
| `lines` | 结算单表体的原列，另加入库与发票对照列，见下表 |
| `state` | `verified` 恒为 false；`line_count`、`accounted_lines`（`bAccount=1` 的行数）、`accounted`（每行都已处理结算成本）、`invoice_count`、`receipt_count`（涉及的发票、入库单张数） |

`lines` 的常用原列：`iRdsID`（入库单行）、`iBsID`（发票行）、`iSVQuantity`（结算数量）、`iSVPrice`（结算金额）、`iSVAPrice`（暂估金额）、`bAccount`（存货核算已处理结算成本）。对照列：

| 列 | 说明 |
| --- | --- |
| `in_id`、`in_code`、`in_date`、`in_qty` | 采购入库单主键、单号、日期、数量 |
| `in_aprice` | 入库行暂估金额 |
| `in_price` | 入库行金额；同月结算时 U8 改成结算金额 |
| `invoice_id`、`invoice_code`、`invoice_date`、`invoice_qty` | 发票主键 `PBVID`、发票号、日期、数量 |
| `invoice_money` | 发票行本币无税金额 |

- `iBsID` 为 0 的行是红蓝入库对冲，发票对照为空；上游类型 `cUpSoType` 不是 `01`（入库单）的行入库对照为空。
- 数据权限按供应商、存货（表体）；部门、业务员、采购类型、表体仓库为可空列。功能权限认「结算单列表查询」`PU040305`（U8 没有单独的结算单查询功能）。返回结构见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出采购结算单表头。

```op
POST vouchers/list
type: purchase_settle
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_settle", "filter": {"ven_code": "V900001"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "purchase_settle",
 "items": [{"id": 1000150, "code": "000000000000001", "doc_date": "2026-01-31", "ven_code": "V900001",
            "verified": false, "line_count": 1, "quantity": "10", "amount": "1000"}],
 "next": null, "watermark": "10597060"}
```

| 列 | 说明 |
| --- | --- |
| `code`、`doc_date`、`ven_code`、`maker` | 结算号、结算日期、供应商、制单人 |
| `verifier`、`verified_at`、`verified` | 没有审核：前两者为 null，`verified` 恒为 false |
| 附加列 | `settle_type`（常为 `01`）、`bus_type`、`pt_code`、`opening`（期初）、`memo`；按表体汇总的 `line_count`、`accounted_lines`、`invoice_lines`（有发票的行数）、`receipt_count`（涉及的入库单号个数）、`first_invoice_code`、`first_in_code`（单号最小的发票号、入库单号）、`quantity`（结算数量合计）、`amount`（结算金额合计） |

- 没有 `cus_code`、`wh_code`、`closed`、`red`，对应的筛选 400。
- `vouchers/search` 按供应商（`partner`）、部门、业务员、存货查找，不支持表头自定义项。过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 手工结算（新增） {#create}

按调用方给的配对结算，同 U8「手工结算」界面。

```op
POST vouchers/create
type: purchase_settle
```

<!-- fields create -->

| 项 | 规则 |
| --- | --- |
| `head.settle_date` | 缺省为本次的登录日期；给了就替换登录日期，不能晚于今天 |
| `lines` | 行数上限取账套选项「结算单最多载入行数」（`PU.iSettleLoadRowCount`，出厂 400，最多 2000） |
| `lines[].in_line_id` | 采购入库行 `AutoID`；0 或省略表示没有 |
| `lines[].invoice_line_id` | 采购发票行 `ID`；0 或省略表示没有 |
| `lines[].quantity` | 带符号，红字为负，不能为 0 |
| `lines[].amount` | 可选，结算的本币无税金额（同发票行的本币金额），正负同 `quantity`；缺省按发票行无税金额 × 数量比例，结清的那一笔取余额；只给入库行时不能带 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_settle",
 "head": {"settle_date": "2026-01-31"},
 "lines": [{"in_line_id": 1000141, "invoice_line_id": 1000131, "quantity": 10}]}
```

```json 响应
{"ok": true, "type": "purchase_settle", "id": 1000150, "code": "000000000000001",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "settle_date": "2026-01-31"}
```

三种行：

| 给出 | 含义 |
| --- | --- |
| 入库行和发票行 | 入库与发票配对，可部分结算 |
| 只给入库行 | 红蓝入库对冲；对冲行同一存货的数量合计须为 0 |
| 只给发票行 | 红蓝发票对冲；对冲行同一存货的数量合计须为 0 |

门槛，不满足 409，消息带「第 n 行：」：

| 对象 | 条件 |
| --- | --- |
| 单据 | 只做普通采购、专用或普通发票；入库单已审核；发票已采购复核、未应付审核、非期初、非现付、参照入库单开具 |
| 配对 | 两行同一存货；只有一个供应商（发票行参照该入库行开具时，两者供应商可以不同，表头取发票的供应商）；数量正负与原行一致，不超过各自的未结算数量 |
| 日期 | 结算日期不早于入库和发票日期，所在期间采购未结账（U8 拒绝时 409 带原文） |
| 对冲与配对 | 同一发票行不能在一张结算单里既对冲又配对（税额无法分摊，400），与已有结算混用同样 409 |

- 币种、汇率不限，结算单只记本币金额：发票汇率与入库汇率不同造成的差额在结算行的结算金额与暂估金额之间，结算不记汇兑损益。配对和对冲只要求供应商、存货一致，币种可以不同（同 U8 自动结算）。
- 入库行汇率不为 1、与发票汇率不同且本币金额相差小于 0.06 时，U8 回写把发票的原币金额、价税合计抄给入库行，不看两边币种是否相同（发票是另一种币种时写的就是发票币种的数）。
- 发票行本币金额除以数量不等于本币单价时，整行结清的入库单价写平均单价（金额 ÷ 数量，同 U8 手工结算界面；自动结算写发票单价），外币入库行的税额、价税合计随单价重算，与发票可差几分。
- 委外、费用分摊等 U8 界面能做而接口不做的结算会被拒绝，请在 U8 客户端处理。
- 响应同新增，另带 `settle_date`；可预演。号被占用 409「结算单号冲突，请重试」；核对不符 409 并回滚；提交后回读不到 504 `outcome_unknown`。
- 功能权限「手工结算」`PU040302`；数据权限按供应商、存货，部门、业务员、采购类型、仓库为可空列；入库单供应商与开票供应商不同时两个供应商都要有权限。通用规则见[新增](../../guide/vouchers.md#create)。

## 参照生单：自动结算（来源：采购发票） {#generate}

参照一张采购发票自动结算：每个发票行按其 `RdsId` 与采购入库行配对，结算数量等于发票数量，一张发票生成一张结算单。

```op
POST vouchers/generate
type: purchase_settle
```

<!-- params -->

<!-- fields generate purchase_invoice -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_settle", "source_type": "purchase_invoice",
 "id": 1000130, "head": {"settle_date": "2026-01-31"}}
```

```json 响应
{"ok": true, "type": "purchase_settle", "id": 1000150, "code": "000000000000001", "source_type": "purchase_invoice",
 "source_id": 1000130, "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "settle_date": "2026-01-31"}
```

| 项 | 规则 |
| --- | --- |
| `lines` | 不能带（不支持按行结算，400） |
| `head.settle_date` | 可省，`yyyy-MM-dd`；给了即为本笔的 U8 登录日期（覆盖 `date`），不能晚于今天（400），不与 `year` 比较 |
| 发票 | 存在（404）、普通采购、非期初、蓝字、非现付、已采购复核；未结算（否则 409「发票已结算」）；行数不超过账套选项 `PU.iSettleLoadRowCount`（出厂 400） |
| 入库单 | 每行参照存在的采购入库单行；入库单已审核；供应商与发票相同（否则 409「采购入库单的供应商与发票不一致」） |
| 结算日期 | 不早于发票日期和各入库单日期（409）；所在期间（按 U8 会计期间，不在任何期间内 409）采购未结账（409「结算日期所在期间采购已结账」） |

- 所在月以前的各月采购须已结账，否则 U8 拒绝，409 `u8_rejected`「当前登录日期所在的会计月以前的月份未结账，不能结算」。上月尚未结账时，把 `settle_date` 设为上月最后一天。
- 运费发票（`03`）返回 409。
- 不检查也不做应付审核（`cPBVVerifier` 不变）；应付审核用[采购发票](purchase-invoice.md#verify)的 `arap_verify`。
- 提交前核对生成的结算单与发票一致（行数、数量、结算日期、应付审核人未变），不符回滚并 409 `u8_rejected`；提交后回读不到 504 `outcome_unknown`。
- 响应 `id` 是新结算单主键，`code` 是结算号，另有 `settle_date`；可预演。
- 功能权限「自动结算」`PU040301`（在状态检查之前查）。
- 数据权限（状态检查之后）按发票的供应商、部门、业务员、采购类型和每行的存货、入库仓库（可空列）。
- 通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 删除 {#delete}

删除一张采购结算单（自动结算和手工结算生成的都适用）。

```op
POST vouchers/delete
type: purchase_settle
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_settle", "id": 1000150}
```

```json 响应
{"ok": true, "type": "purchase_settle", "id": 1000150, "deleted": true}
```

| 前置条件 | 拒绝 |
| --- | --- |
| 普通采购；不超过 2000 行（与 `PU.iSettleLoadRowCount` 无关） | 否则 409 |
| 未制凭证、未被网络锁定 | 409 |
| 每行存货核算都未处理结算成本 | 409「存货核算已记账，先取消记账」 |
| 关联发票都未应付审核 | 409「发票已应付审核，请先取消应付审核」 |
| 结算日期所在期间采购未结账 | 409 |

- 先查功能权限「删除结算单」`PU040315`，再查状态；数据权限同生单；入库单供应商与结算单表头供应商不同时两个供应商都要有权限。
- U8 删除后清空关联发票的结算日期；接口核对结算单已不在、发票结算日期已清空，提交前再查一次关联发票仍未应付审核，否则回滚并 409。
- 登录日期所在月以前的月份采购未结账时 U8 拒绝（409 原文），可带 `date` 指定登录日期。

<details markdown="1"><summary>U8 实现</summary>

- 表 `PurSettleVouch` / `PurSettleVouchs`，登录子系统 `PU`；结算单表头、表体的 rowversion 是 `psufts` / `psdufts`。
- 自动结算的核对：恰好生成一张结算单，行数等于发票行数，每行（`iRdsID`、`iBsID`、`iSVQuantity`）等于发票行（`RdsId`、`ID`、`iPBVQuantity`），结算单 `dSVDate` 和发票表头、表体 `dSDate` 都等于结算日期，应付审核人（`cPBVVerifier`）未变，`@@TRANCOUNT` 未变。发票行必须 `UpSoType` 为 `rd` 且 `RdsId` 指向存在的入库行；结算期间按 `UA_Period`。
- 手工结算提交前核对行数、数量、入库行已结算数、发票结算日期。
- 自动结算：U8 采购组件 `VoucherCO_PU`，载入发票后 `CheckSettle`、`bRdBVAutoSettle`，在接口的事务里。U8 同时回写入库行的结算数量和成本（同月结算时入库行金额改为结算金额，跨月由存货核算的暂估处理接手）。
- 手工结算：执行与 U8 手工结算界面一致的 SQL。一个事务内：加锁重读并重算 → 按 U8 的取号过程分配结算单主键 → 写结算单表头和行 → 对每个入库行执行 U8 的回写过程 `PU_SettleWriteBKRDS`（只在本次把入库行结清时才按结算价改写入库行的单价、金额，部分结算保持原值）→ 回写发票行和表头的结算日期、存货的最新结算单价。
- 删除：`VoucherCO_PU.Init(5)` 载入后 `Delete`，在接口的事务里。
- 未结账判断列：`GL_mend.bflag_PU`。

</details>
