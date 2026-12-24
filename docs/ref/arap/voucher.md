---
title: 制单
summary: 应收应付单据和处理批次生成总账凭证、取消制单，以及原号重做应收凭证。
---

对应 U8 应收（应付）款管理的「制单处理」和「凭证查询」里的修改、删除。四个接口：

| 接口 | 作用 |
| --- | --- |
| [`arap/voucher`](#voucher) | 一张已审核的单据生成一张总账凭证；也可把同侧 2 到 20 张单据（同类型或混合类型，支持 `bUnite*` 合并选项）合并制单，支持外币、红字、正负混行销售发票与现结发票（`XJ`） |
| [`arap/voucher/delete`](#voucher-delete) | 按外部业务号删除凭证并清掉单据或已支持处理批次（含现结 `XJ` 与核销 `9P`）上的凭证号 |
| [`arap/voucher/redo`](#voucher-redo) | 按单据重拼应收应付生成的凭证并原号保存（支持全部 8 类 AR/AP 单据，改摘要、收入 / 对方科目、按行摘要） |
| [`arap/process/voucher`](#process-voucher) | 为处理批次（核销 `9P`、转账、并账、票据、坏账、汇兑损益）按处理号制单 |

生成的凭证之后可在总账审核、记账；未审核未记账的应收应付凭证可经 [`arap/voucher/redo`](#voucher-redo) 按原单据原号重做，也可经 [`gl/vouchers/update`](../gl/vouchers.md#update) 原地修改（保留来源列与凭证线索号），或先取消制单再重新制单。登录子系统就是 `flag`。

发票的应收（应付）审核见 [销售发票](../sales/sale-invoice.md)、[采购发票](../purchase/purchase-invoice.md)；收付款单见 [收款单与付款单](receipts.md)，应收应付单见 [应收单与应付单](bills.md)。

## 制单 {#voucher}

用一张已审核的单据（`id`）生成一张总账凭证。

```op
POST arap/voucher
type: sale_invoice, purchase_invoice, ar_receipt, ap_payment, ar_bill, ap_bill, ar_refund, ap_refund
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice", "id": 4001,
 "sign": "转", "voucher_date": "2026-09-24", "digest": "销售"}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "type": "sale_invoice", "id": 4001, "code": "0000000007",
 "pz_id": "AR0000000000001", "making_system": "AR",
 "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 1, "num": "转-0001", "date": "2026-09-24"},
 "lines": [{"entry": 1, "account": "1122", "digest": "销售", "debit": 113.00, "credit": 0, "customer": "C900001"},
           {"entry": 2, "account": "6001", "digest": "销售", "debit": 0, "credit": 100.00},
           {"entry": 3, "account": "2221", "digest": "销售", "debit": 0, "credit": 13.00}]}
```

**请求字段**

| 字段 | 说明 |
| --- | --- |
| `flag` | `AR` 或 `AP`，也是登录子系统 |
| `type` | 应收：`sale_invoice`（26 / 27）、`ar_receipt`（48）、`ar_bill`（R0）、`ar_refund`（客户退款 49）；应付：`purchase_invoice`（01 / 02）、`ap_payment`（49）、`ap_bill`（P0）、`ap_refund`（供应商退款 48）。须与 `flag` 同侧，否则 400 |
| `id` | 单据主键：发票 `SBVID` / `PBVID`，收付款单和退款单 `iID`，应收应付单 `Auto_ID`。与 `ids` 只能给一个 |
| `ids` | 可选，合并制单：`[{"type": …, "id": …}, …]`，2 到 20 项，须同侧（同为 `AR` 或同为 `AP`）、允许同侧混合类型、`(type, id)` 不重复，否则 400（混合类型合并不能传 `line_digests`；`income_accounts` 只在一张销售发票加一张应收单时可传，否则 400）。经 API 时顶层 `type` 可省略（取 `ids[0].type`）；直接调桥时顶层 `type` 必填且须出现在 `ids` 中 |
| `sign` | 可选，凭证类别（`dsign.csign`，不能是调整期类别）。省略时：凭证里有现金或银行科目（`code.bcash` / `bbank`）时，第一行这种科目在借方用「收」、在贷方用「付」，否则「转」。账套没有这个类别时取唯一的非调整期类别（如只用「记」的账套），有几个时 409 并列出可用的类别，请指定 |
| `voucher_date` | 可选，制单日期 `yyyy-MM-dd`，缺省取单据日期（合并制单取最晚的单据日期）。请求的 `date` 是登录日期，不是制单日期 |
| `digest` | 可选，摘要，最多 120 字。缺省取往来明细上的摘要（往来行优先），都没有就是「销售 / 购 / 收 / 付」加往来单位名称；给了就每行相同（销售发票另给 `line_digests` 时按行，见 [按行摘要](#line-digests)）；合并制单缺省时各单据的分录用各自的摘要 |
| `no` | 可选，整数 `1` 到 `32767`：指定该期间和凭证类别下的空闲凭证号（仅手工编号账套可用）。须未被占用、未被他人编辑（`GL_mvcontrol`）、不大于当前最大号 + 1；开启制单序时（`bMakShtSort`）时制单日期除须夹在前后两张凭证之间外，还须**不早于本期同类别已制单的最新日期**（与 U8 凭证导入的新增规则一致，预演与正式调用同一口径），否则 409 `state_mismatch`；自动编号账套指定 `no` 同样 409。使用 `no` 时建议同时显式传入 `sign` 和 `voucher_date`（避免 `sign` 缺省按科目推导而落到别的类别）。省略时行为与原来相同 |
| `cash_items` | 可选，指定现金流量项目：`{"<科目编码>": "<现金流量项目编码>"}`，最多 20 个科目，科目编码不超过 40 位、项目编码不超过 20 位、都不含空白，科目不分大小写不能重复，否则 400。项目须存在（`fitemss98`）且未关闭，否则 400（`field` 为 `cash_items.<科目>`）；科目在本次凭证里没有要挂项目的分录 400「科目 X 在本次凭证里没有现金流量行」（`field` 为 `cash_items`） |
| `income_accounts` | 可选，支持 `sale_invoice`、`purchase_invoice`、`ar_bill`、`ap_bill`：按表体行主键改写收入 / 采购 / 对方科目，见 [改写收入科目](#income-accounts) |
| `opposite_accounts` | 可选，支持 `sale_invoice`、`purchase_invoice`、`ar_bill`、`ap_bill`：这些科目的对方分录记到借贷另一方、金额取负，见 [对方分录换方向](#opposite-accounts) |
| `line_digests` | 可选，支持全部 8 类单据：按表体行主键（收付款单取 `iCoClosesID`，没有时取往来明细 `Auto_ID`）给摘要，见 [按行摘要](#line-digests) |
| `with_arap_verify` | 可选，布尔，只收发票，只能和 `dry_run: true` 一起用（否则 400）：预览未审核发票的凭证，见 [预览](#preview) |
| `use_engine` | 可选，布尔，只能和 `dry_run: true` 一起用（且不能与 `with_arap_verify`、`income_accounts`、`opposite_accounts` 同给，否则 400）：强制经 U8 无界面制单引擎（`AP_ZD`）预演分录，用于与常规路径对照（不写总账凭证和单据回写，但会消耗一个 `Ap_CancelNo` 外部业务号不回退，并在调用期间短暂写入后清理 `LockVouch` 与 `tempdb` 暂存表） |

### 分录 {#entries}

科目都按 `code` 中会计年度 = 制单日期年份的科目查。

| 单据 | 借方 | 贷方 |
| --- | --- | --- |
| 销售发票 | 往来科目：往来明细（审核时登记）的 `cCode`，金额 `iDAmount` | 收入科目按表体 `iNatMoney`、销项税科目按 `iNatTax` |
| 采购发票 | 采购科目按表体 `iMoney`、进项税科目按 `iTaxPrice` | 往来科目：往来明细的 `cCode`，金额 `iCAmount` |
| 收款单 | 结算科目：往来明细的结算行（`iFlag=6`，现金、银行、票据科目），带结算方式、票据号、单据日期 | 往来科目：往来行（`iFlag=0`）；票据登记行（`iFlag=3`）不出分录 |
| 付款单 | 往来科目（往来行） | 结算科目（结算行） |
| 供应商退款 | 往来科目（往来行，**负数**），再结算科目（结算行，正数） | — |
| 客户退款 | — | 往来科目（往来行，**负数**），再结算科目（结算行，正数） |
| 应收单 | 往来科目（往来明细） | 对方科目：表体 `cCode`，不含税 `iNoTaxAmount`；税额 `iNatTax` 走销项税科目 |
| 应付单 | 对方科目 + 进项税科目 | 往来科目 |

**收入、采购、税金科目**（从不猜科目）

| 步骤 | 规则 |
| --- | --- |
| 1 对方科目设置 | 行上填了的键（存货、存货分类、往来单位、往来单位分类、销售 / 采购类型、地区、币种、税率）都要与单据一致，分类和地区按编码前缀。取最具体的一行：第一个填了的键越靠前越具体，同一个键比编码长度。同样具体的几行给出不同科目 409 |
| 2 基本科目设置 | 没有匹配行时用：销售收入 `xssrkm`、应交增值税 `xssjkm`、采购 `cgkm`、采购税金 `cgsjkm` |
| 3 都没有 | 409；采购发票是「采购发票制单暂不支持：账套未设置采购科目」 |

**科目与辅助项**

| 科目与辅助项 | 规则 |
| --- | --- |
| 科目 | 科目要存在、末级、未封存；外币单据按外币科目写原币金额与汇率（币种须与单据一致、汇率大于 0），本币科目只写本币，否则 409。 |
| 档案值 | 分录上的档案值同 [总账新增](../gl/vouchers.md) 逐项再查：部门存在且末级，人员、客户、供应商、结算方式存在，现金流量项目存在且未关闭，否则 409「第 N 行分录的部门 … 不存在或不是末级部门」之类。 |
| 辅助核算 | 辅助核算只按科目要求（`bcus` / `bsup` / `bdept` / `bperson` / `bitem`）填，值取自单据：客户 / 供应商取往来单位（`AR` 只能是客户、`AP` 只能是供应商），部门、个人取明细行或表体行，个人没有部门时取人员档案的部门；项目大类是「存货核算」（`fitem.ctable = inventory`）时项目取存货编码，其余大类要单据行上带了同一大类的项目。缺值 409。 |
| 业务员姓名 | 有客户或供应商辅助项的行另写业务员姓名（单据没有业务员写 `-`）。 |

**合并、现金流量、其他**

| 项 | 说明 |
| --- | --- |
| 合并 | 一张单据之内同科目、同方向、同辅助项的行合并（科目是 `income_accounts` 改写后的）：销售发票总是合并，不看选项（同 U8：一张发票往来按科目 + 客户一行、收入按科目 + 存货、税金按科目）；采购发票、应收单、应付单按应收应付选项 `bYPzKMHB`「应收单(应付单)表体科目合并」，收付款单按 `bSPzKMHB`「收付款单制单表体科目合并」，为真（缺省）时合并，为假时每行一条分录。借方在前，同方向保持上面的先后。借贷必须平、2 到 200 行，否则 409。 |
| 数量 | 同 U8 制单：发票的收入分录带销售发票表体 `iQuantity`、采购分录带采购发票表体 `iPBVQuantity`（主计量单位原样），只在最终科目（`income_accounts` 改写之后）有计量单位（`code.cmeasure`）时写；税金、往来分录和应收单、应付单不带数量。合并时数量随金额相加。单价同 U8 制单写 0（U8 客户端修改凭证后才写单价）。 |
| 现金流量 | 总账开启现金流量核算、凭证里既有现金流量科目又有别的科目时，别的科目每行按「现金流量项目数据来源」挂一个项目，金额方向同该行。取法见下一行。 |
| 现金流量取法 | 按科目编码前缀匹配，取最长的前缀；借方行、贷方行分别匹配；有起止日期的按制单日期。定不下来（没有匹配的前缀，或同样长的前缀给出不同项目）409「科目 X 的现金流量项目无法按数据来源唯一确定，请用 cash_items 指定，或在 U8 客户端制单」。 |
| 范围 | 附单据数 = 单据张数。支持本币与外币单据（回读逐行核对币种、汇率与原币）、蓝字与红字（负数）单据，以及正负混行销售发票（同存货正负净额合并、不同存货各留一行并在贷方记红字负数与负数量、抵消为 0 的分录自动省略，全红字发票三行同方向记负数，与 U8 应收制单一致）。 |
| 退款单凭证 | U8 审核时把退款登记成负数往来明细，凭证与 U8 客户端生成的退款凭证一致：往来行在前、红字（金额为负，留在明细的那一方），结算行翻到同一方、记正数，借贷合计相等（都可以是 0） |
| 退款单借贷与类别 | 供应商退款借 应付 −金额、借 银行 +金额，凭证类别缺省「收」；客户退款贷 应收 −金额、贷 银行 +金额，缺省「付」 |
| 退款单摘要与现金流量 | 摘要缺省同收付款单，都没有时「收{供应商}退款」/「付{客户}退款」。现金流量行同分录的列和符号（往来红字行的现金流量也是负数），数据来源的方向按分录所在的列取 |
| 退款单不拼的情形 | 往来明细之外的费用行不拼：往来明细有 `iFlag` 0 / 3 / 6 以外的行或借贷不平 409，请在 U8 客户端制单 |

### 前置检查 {#gates}

在事务里带锁检查，409 `state_mismatch`，文案尽量用 U8 的。

| 情形 | 结果 |
| --- | --- |
| 单据不存在 | 404 |
| 类型不在上表 | 400 |
| 未审核（发票：未应收 / 应付审核）或没有审核登记的往来明细 | 409 |
| 已制单 | 409「凭证已生成，不能重复制单。」 |
| 现结 / 现付发票（往来明细存在本发票 `cVouchType`/`cVouchID` 的 `cProcStyle='XJ'` 行） | 非测试账套维持原 409 `state_mismatch`「现结发票请在 U8 客户端制单」（待制单清单亦维持原原因文案）；仅测试账套（`enableReplicatedWrites=true` 且账套在 `testAccounts`）走 U8 无界面制单引擎（`AP_ZD`）生成现结凭证并同步回写 `Ar_Detail` / `Ap_Detail`、发票表体 `cClue`（按 `isnull(cClue,'')=''` 保护，`iLink in (0,1,5,6)` 受控行另写 `cIncomeSub` / `cDebitHead` 及项目大类 / 编码 / 名称）与关联收付款单 `Ap_CloseBill.cPzID`；进入引擎前先核对发票自身原始行未制单且期间未结账（409）；若 `TmpZD1` 命中 `iLink=3/6` 受控行补记往来明细则 409；不支持同时传 `income_accounts` 或 `with_arap_verify` |
| 单据正被其他工作站在 U8 制单（`LockVouch` `cVouchType='ZD'`） | 409「单据正在 U8 中制单，请稍后重试」（走 U8 制单引擎前预检） |
| 已用于坏账收回的收款单 | 409「收款单 X 已用于坏账收回（处理号 HZAR…），请对坏账收回制单」，用 [`arap/process/voucher`](#process-voucher) 对该处理号制单 |
| 总账里已有本单的凭证（来源单据类型、单号与本单一致——单号也认 U8 客户端修改凭证后的「单号 分录号」，制单系统 `flag` 或 `GL`，不论是否记账），而它的外部业务号没有本单任何往来明细引用（上次制单 504 留下的） | 409「单据已有一张没有回写的凭证 …（外部业务号 …）…」，核对后用取消制单或在 U8 删除该凭证再制单；存货核算结转成本的凭证（制单系统 `IA`）不算 |
| 单据登记期间应收（应付）已结账；制单日期早于单据日期、不在登录年度内、总账该期间已结账、应收（应付）该月已结账；违反制单序时控制（`bMakShtSort`） | 409 |
| 科目、辅助项、现金流量、凭证类别如上 | 409 |

### 响应与预演 {#response}

| 项 | 说明 |
| --- | --- |
| `lines`、`bills` | `lines` 是提交后回读的凭证行，每行另有 `bill_code`（来源单据号）。`bills` 是本凭证覆盖的单据 `[{"type","id","code","vouch_type"}]`（按请求顺序，单张制单也有一项）；`type`、`id`、`code` 是第一张。 |
| `making_system` | `making_system` 是实际的制单系统（`AR` / `AP`，被拒时可能为 `GL`）。 |
| `income_lines` | 销售发票另有 `income_lines`，见下节。 |
| 预演 | 响应 `detail.voucher` 是计划的凭证（单据还没有落库时见[预览未落库单据的凭证](#preview-compose)）：`flag`、`iyear`、`iperiod`、`csign`、`no`（仅请求指定 `no` 时返回）、`date`、`pz_id`、`lines`（每行 `entry`、`account`、`account_name`、`digest`、`debit`、`credit` 和辅助项，外币非零时含 `currency`、`rate`、`fc` 原币金额，有数量时 `qty`；合并制单另有 `bill_code`）、`lines_total`、`sources`，销售发票另有 `income_lines`。常规路径预演的事务回滚，外部业务号、凭证号都不消耗；走 U8 制单引擎（`bUnite*` 合并、`XJ`、`use_engine`、`9P`、外币 `9G`、直接转销法 `9G`/`9H`）的预演已调用 `AP_ZD(bCheck=true)` 生成分录，会消耗一个 `Ap_CancelNo` 外部业务号（不回退）并在调用期间短暂写入后清理 `LockVouch`（及 `tempdb` 暂存表），停在 `U8PzInsert.Transact` 之前，不写入总账凭证和单据回写。 |

### 改写收入科目 {#income-accounts}

U8 的对方科目设置只能按存货、存货分类、往来单位等取收入 / 采购 / 对方科目（例如不能按仓库），调用方可按表体行指定。`income_accounts` 支持 `sale_invoice`、`purchase_invoice`、`ar_bill`、`ap_bill`（混合类型合并制单只收一张销售发票加一张应收单，见下表「发票加应收单」，其他混合 400）：`{"<表体行主键>": "<科目编码>"}`（对应各单据表体行 `AutoID`），行数上限随桥 `maxLines`（缺省 500），键是正整数（不带前导 0），科目编码不超过 40 位且不含空白，否则 400。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice", "id": 4001,
 "digest": "销售 示例客户", "voucher_date": "2026-09-24", "income_accounts": {"4101": "600104"}}
```

```json 响应（新增部分）
{"income_lines": [{"bill_code": "0000000007", "line_id": 4101, "inventory": "I0001", "amount": 100.00,
                   "default_account": "6001", "account": "600104", "overridden": true, "entry": 2},
                  {"bill_code": "0000000007", "line_id": 4102, "inventory": "I0002", "amount": 100.00,
                   "default_account": "6001", "account": "6001", "overridden": false, "entry": 3}]}
```

| 项 | 说明 |
| --- | --- |
| 规则 | 该行的收入（贷方）分录直接用给的科目；对方科目设置 / 基本科目设置只为填 `default_account` 尽量查一次，查不到或有同样具体、科目不同的几行时 `default_account` 为 `null`，不影响制单。销项税、往来分录不改，没列的行照旧。 |
| 校验 | 科目照常校验：按制单年度存在、末级、未封存、不核算外币；辅助项按该科目的要求从单据取，取法与默认科目相同。不合格 409，消息以「income_accounts 发票行 <AutoID> 指定的收入科目：」开头，`field` 为 `income_accounts.<AutoID>`。 |
| 400 | 行不属于本次制单的发票（合并制单时不属于任何一张），或该行本币无税金额为 0（不出收入分录）：400「发票行 X 不属于本次制单的发票，或该行本币无税金额为 0、没有收入分录」，`field` 为 `income_accounts.<AutoID>`。 |
| 发票加应收单 | `ids` 恰为一张 `sale_invoice` 加一张 `ar_bill`（顺序不限）时，键只认发票的表体行（`SaleBillVouchs.AutoID`）；应收单的行主键按「行不属于本次制单的发票」400，应收单里主键恰好相同的行不改写。预演组合与正式制单规则相同。`income_lines` 含两张单据的行，应收单的行 `overridden` 为 `false`。账套开启合并选项时，带 `income_accounts` 的请求不经 U8 制单引擎，两张单据的分录不跨单据合并。 |
| 合并 | 合并按改写后的科目分组：两行改到同一科目、辅助项相同时合成一条分录，改到不同科目时分开。 |
| `income_lines` 字段 | `income_lines` 每项：`bill_code`、`line_id`（发票表体行 `AutoID`）、`inventory`、`amount`（本币无税金额）、`default_account`（改写且取不到时为 `null`）、`account`（实际用的科目）、`overridden`（是否 `income_accounts` 给的）、`entry`（合并后所在的分录号）。金额为 0 的行不出分录、不在其中。预演同样带 `income_lines`，调用方可据此显示「默认 → 改为」。 |

### 对方分录换方向 {#opposite-accounts}

U8 制单时发票、应收应付单的对方分录都在往来科目的另一方：应收在贷方、应付在借方，不看科目性质，费用科目也记贷方正数。需要列在另一方时（例如应收单的对方是费用科目，按借方取数的报表要看到冲减），在 `opposite_accounts` 给科目编码。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "ar_bill", "id": 6001,
 "voucher_date": "2026-09-24", "opposite_accounts": ["660104"]}
```

| 规则 | 说明 |
|---|---|
| 作用 | 该科目的对方分录换到另一方、金额取负：贷 100 记成借 -100，借 100 记成贷 -100；原币、数量同样取负。借贷差额不变，借贷合计同减。分录位置不变。 |
| 范围 | 发票的收入、采购、税金分录和应收应付单的表体科目分录，按最终科目认（`income_accounts` 改写之后），合并制单时对全部单据生效。往来分录、收付款单和退款单的分录不变。 |
| 400 | 1 到 100 个不重复的科目编码，每个不超过 40 位、不含空白；单据里没有发票或应收应付单时 400。科目在本次凭证上没有对方分录：`field` 为 `opposite_accounts.<序号>`（从 0 起）。 |
| 引擎 | 不能和 `use_engine` 一起用；给了它的合并制单不经 U8 制单引擎；现结发票 409。 |
| 响应 | 预演、制单响应和凭证的分录相同；`income_lines` 的 `amount` 仍是单据表体金额。 |
| 重做 | `arap/voucher/redo` 同样收这个字段；省略时沿用原凭证的方向，`rebuild: true` 时不沿用。 |

### 按行摘要 {#line-digests}

财务手工制单时，收入 / 对方分录的摘要常只写该行的存货或明细说明（例如往来、销项税「销售示例客户甲存货A/B/C」，三条收入分录各自「销售示例客户甲存货A」「…存货B」「…存货C」）。`line_digests` 支持全部 8 类 AR/AP 单据（混合类型合并制单禁用，400）：`{"<行主键>": "<摘要>"}`，键名按类型取——发票（`sale_invoice`、`purchase_invoice`）与应收应付单（`ar_bill`、`ap_bill`）取表体行 `AutoID`（与 `income_accounts` 同一套键），收付款单与退款单（`ar_receipt`、`ap_payment`、`ar_refund`、`ap_refund`）取表体行 `iCoClosesID`（与往来明细 `Auto_ID` 同名歧义时 400）；行数上限随桥 `maxLines`（缺省 500），键是正整数（不带前导 0），摘要去掉首尾空格后 1 到 120 字、不含控制字符，否则 400（`field` 为 `line_digests.<行主键>`）。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice", "id": 4001,
 "digest": "销售示例客户甲存货A/B/C",
 "line_digests": {"4101": "销售示例客户甲存货A", "4102": "销售示例客户甲存货B", "4103": "销售示例客户甲存货C"}}
```

| 项 | 说明 |
| --- | --- |
| 一行分录的摘要 | 只从一行发票表体拼出的分录（通常是收入分录）：给了该行就用它，没给用整张摘要。汇总了几行发票表体的分录（往来分录、销项税分录、合并后的分录）：这些行都给了、而且完全相同就用它，否则用整张摘要（`digest`，省略时同上表的缺省摘要）；所含的行里本币无税金额为 0 的（没有收入分录，不能出现在 `line_digests` 里）不参与判断。接口不把几行的摘要拼成一条，需要时由调用方按行算好（例如往来按存货分在两个科目上时，每条往来分录只看自己所含的发票行：只含一行就是该行的摘要）。 |
| 合并 | 给了 `line_digests` 时摘要不同的收入分录不合并（即使科目、存货相同），摘要相同的照常合并；往来、销项税分录照旧按科目合并，合并后再按上一行定摘要。不给 `line_digests` 时与原来相同。 |
| 400 | 行不属于本次制单的发票（合并制单时不属于任何一张），或该行本币无税金额为 0（不出收入分录）：400「发票行 X 不属于本次制单的发票，或该行本币无税金额为 0、没有收入分录」，`field` 为 `line_digests.<AutoID>`。 |
| 回写 | 往来明细、发票上的回写与摘要无关，不变。响应 `lines` 和预演 `detail.voucher.lines` 的 `digest` 是每行实际的摘要。 |

### 预览未审核发票的凭证 {#preview}

制单要用应收（应付）审核时登记的往来明细，往来科目由 U8 在审核时确定，所以普通预演要求发票已审核。`with_arap_verify: true`（只和 `dry_run: true` 一起用）让预演在同一个事务里先对未审核的发票执行 `vouchers/verify` 的 `action=arap_verify`，再拼分录，最后连同审核登记、外部业务号一起回滚。预览的分录就是「先审核、再制单」实际会写的分录。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice", "id": 4001,
 "dry_run": true, "with_arap_verify": true, "digest": "销售 示例客户"}
```

```json 响应（省略 route、docs、warnings、message）
{"ok": true, "dry_run": true, "mode": "validate",
 "detail": {"voucher": {"flag": "AR", "iyear": 2026, "iperiod": 9, "csign": "转", "date": "2026-09-24",
   "pz_id": "AR0000000000001", "making_system": "AR",
   "lines": [{"entry": 1, "account": "1122", "account_name": "应收账款", "debit": 226.00, "credit": 0, "customer": "C900001"}],
   "lines_total": 4,
   "sources": [{"type": "sale_invoice", "id": 4001, "code": "0000000007", "vouch_type": "26", "rows": 1}],
   "arap_verify_simulated": [4001]}}}
```

| 项 | 说明 |
| --- | --- |
| 已审核发票 | 已审核的发票不再审核，照常预演；`detail.voucher.arap_verify_simulated` 列出本次模拟了审核的发票主键。 |
| 审核日期 | 审核日期是请求的登录日期 `date`，审核闸门同 `vouchers/verify`（未复核、审批流、已结账等 409）。之后真正审核时用同一个 `date`、同样的 `digest` / `voucher_date` / `income_accounts` / `line_digests`，结果才与预览一致。 |
| 权限 | 另需「应收审核」（`AR`）或「应付审核」（`AP`）的功能权限，数据权限同审核。 |
| 编号消耗 | 不消耗外部业务号和凭证号；往来明细的自增主键（`Auto_ID`）会因回滚留下空号。 |
| 400 | 不带 `dry_run` 时 400「with_arap_verify 只能和 dry_run 一起用」；不是发票 400。 |
| 审核组件提交 | 预演里 U8 审核组件若自行提交了事务（实测销售、采购发票都没有），立刻 504 `outcome_unknown`，不再往下拼分录，请核对该发票的审核状态。 |

### 合并制单 {#merge}

用 `ids` 把同侧的 2 到 20 张单据（同类型或混合类型）合成一张凭证，与 U8 合并制单的凭证一致（例如多张收款单一张凭证，每行 `coutid` 是该行来源单据号）。

| 项 | 说明 |
| --- | --- |
| 检查 | 逐张带锁读单据、过上面全部前置检查；任一张不合格整笔拒绝，消息前加「ids 第 i 张（id …）」，`field` 是 `ids.<i>`。 |
| 分录与回写 | 每张单据各自拼分录、只在本单内合并，再整张排序（借方在前，同方向按单据顺序）；制单日期不早于任何一张单据日期；一个外部业务号、一张凭证，各单据逐张回写。 |
| 销售发票加应收单 | `ids` 同时含 `sale_invoice` 和 `ar_bill`、而请求会走 U8 制单引擎时（任一 `bUnite*` / `iUniteDefine` 开启、含现结发票的测试账套、`use_engine`）409 `state_mismatch`，不调用引擎：引擎的来源只按单号对回单据，两类单据可能同号。请分别制单。 |
| 预演与取消 | 预演的 `detail.voucher.sources` 列出全部单据，每行分录带 `bill_code`。取消用 [`arap/voucher/delete`](#voucher-delete) 一次完成。 |
| 不做 | 不做单据与核销混合成一张凭证（核销批次请用 [`arap/process/voucher`](#process-voucher)）。 |


### 预览未落库单据的凭证 {#preview-compose}

发票还没应收审核、应收单还没新增时，用[组合写入](../../guide/writes.md#compose)的预演得到合并后的凭证：`transactions` 带 `dry_run: true`，按正式顺序列出各步，最后一步是 `arap/voucher`。全部步骤在同一个事务里真实执行后回滚，制单这一步只拼分录，不保存凭证。

```json
{"acc": "801", "operator": "op001", "password": "…", "dry_run": true, "steps": [
  {"path": "vouchers/verify", "body": {"type": "sale_invoice", "id": 4001, "action": "arap_verify"}},
  {"path": "vouchers/create", "as": "note", "body": {"type": "ar_bill",
    "head": {"cDwCode": "C900001", "cCode": "1122", "cexch_name": "美元", "iExchRate": 7.1, "dVouchDate": "2026-09-24"},
    "lines": [{"cCode": "6601", "iAmount_f": 1000}, {"cCode": "6602", "iAmount_f": 50}]}},
  {"path": "vouchers/verify", "body": {"type": "ar_bill", "id": {"$ref": "note.id"}, "action": "verify"}},
  {"path": "arap/voucher", "body": {"flag": "AR", "type": "sale_invoice", "voucher_date": "2026-09-24",
    "ids": [{"type": "sale_invoice", "id": 4001}, {"type": "ar_bill", "id": {"$ref": "note.id"}}]}}]}
```

- 计划凭证在 `steps[3].result.detail.voucher`，形状同单独预演。
- 预演不让 U8 给应收单取号：单号是只用于预览的 `PREVIEW` 加六个字母，正式新增时才取真单号。桥核对保存前后应收单的编号历史没有变化、库里存的就是这个单号，否则（含编号历史读不到或超过 5000 行）响应 `warnings` 带 `number_may_skip`；预演中途失败而可能已占用单号时，错误里同样带 `warnings`。U8 是否接受这个单号**未在测试账套实测**；U8 拒绝时这一步 409 `u8_rejected`，整笔回滚。这时可改为单独预演发票的凭证（`with_arap_verify`），应收单只列出各行科目和金额，不新增单据。
- 制单步骤必须写顶层 `type`。不带 `dry_run` 的组合里有 `arap/voucher` 时 400 `not_composable`，正式执行按顺序逐个调用。
- 走 U8 制单引擎的凭证（任一 `bUnite*` / `iUniteDefine` 开启时的合并制单、`XJ`）不能这样预览，400 `not_composable`（其中销售发票加应收单为 409）。
- 退回可以用一个正式组合：`arap/voucher/delete`（带 `ids`）→ `vouchers/verify` 弃审应收单 → `vouchers/delete` 删除应收单 → `vouchers/verify` `action=arap_unverify` 弃审发票。

### 注意事项 {#voucher-notes}

| 项 | 说明 |
| --- | --- |
| 幂等与 504 | 建议带[幂等键](../../guide/writes.md#idempotency)，收到 504 先查 [`idempotency/get`](../system/idempotency.md)。未带键时，按单号或错误消息里的外部业务号到 [`gl/vouchers/list`](../gl/vouchers.md) 核对（504 时往来明细上的凭证标记往往还是空的，不能只看它）。若总账已有未回写的凭证，重投会 409 并点名该凭证，不会重复制单。 |
| 失败处理 | 回写失败（包括单据在两步之间被 U8 客户端制了单、外部业务号撞号）时，接口删掉刚生成的凭证并清掉回写，409 `state_mismatch`「制单回写失败（…），已删除刚生成的凭证 …」，单据仍未制单。<br>删不掉 504 `outcome_unknown`，消息带凭证号和外部业务号，请在 U8 里删除该凭证。<br>生成凭证的调用异常、返回无法解析或没有凭证号，504 `outcome_unknown`（凭证可能已保存）。提交后回读凭证行（含借方 / 贷方数量）和往来明细，对不上或读不出 504。 |
| U8 拒绝 | 凭证被 U8 拒绝时 409 `u8_rejected`，带 U8 原文（外部业务号已消耗，同 U8 不回退）。 |
| 权限 | 应收 `AR0508`、应付 `AP0508`（U8 授权目录「生成凭证」）；数据权限按单据表头的往来单位（必控）、部门、业务员（同核销）。 |
| 只读账套 | 只读账套上 403 `account_read_only`，可配只读例外开放，见下文「只读例外」。 |

## 取消制单 {#voucher-delete}

按外部业务号删除应收（应付）生成的凭证，并清掉单据上的凭证号。

```op
POST arap/voucher/delete
flag: AR, AP
off: partial
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "pz_id": "AR0000000000001"}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "pz_id": "AR0000000000001", "deleted": true,
 "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 1}}
```

| 项 | 说明 |
| --- | --- |
| `pz_id` | `pz_id` 是 `arap/voucher` 返回的外部业务号，或 U8 里制单的单据往来明细上记的外部业务号；`AR` / `AP` 后接 1 到 20 位数字，前缀要与 `flag` 一致，否则 400。 |
| `type` | 可选：`sale_invoice`（须 `flag=AR`）或 `purchase_invoice`（须 `flag=AP`），否则 400；给 `ids` 时是其中一张单据的类型，可省略。给出后桥在事务内核对引用该凭证的全部往来明细都是本方该类发票的原始行且另一侧无行（否则 409「凭证不是只由销售发票 / 采购发票生成，不能按…取消制单」），并在正式响应和预演（`detail.sources` / `detail.gl.sources`）返回 `sources: [{type, id, code}]`（合并制单含全部发票）。省略时行为不变。只读账套走 `voucher_delete` 例外时必填。 |
| `ids` | 可选：合并制单的全部单据 `[{type, id}]`，2 到 20 张，同侧、可混合类型（如销售发票 + 应收单）。凭证须恰好由这些单据生成，多一张或少一张都 409；`id` 指向的单据不是所写的 `type` 时 400 或 404；响应和预演返回 `sources`（按请求顺序）。不能和 `with_arap_unverify` 一起用（400）。 |
| `with_arap_unverify` | 可选布尔（须同时指定 `type`，支持正式与预演）：在**同一个桥事务**里删除凭证、清掉回写后，逐张对全部来源发票执行应收 / 应付弃审（与 `vouchers/verify` `action=arap_unverify` 同一组件路径），再做提交前核对；任一发票被拒（已核销、期间已结账、无数据权限等）则整笔回滚，凭证与审核都保持原样。若 U8 弃审组件自行提交（`@@TRANCOUNT` 归零），预演与正式均立刻返回 504 `outcome_unknown`，不继续执行。响应每项 `sources` 另带 `arap_verified: false`。接口不按制单人区分来源，经接口与 U8 客户端的审核 / 制单均可撤销。 |
| 合并制单 | 混合类型的凭证只给 `type` 时 409，改用 `ids`。合并制单的凭证同样一次取消：引用它的全部单据在同一个事务里清掉凭证号（带 `with_arap_unverify: true` 时全部来源发票一并弃审）。建议先用 `dry_run: true` + `type` 确认 `sources`。 |
| 权限 | 功能权限同制单（`AR0508` / `AP0508`）；数据权限按往来明细的往来单位、部门、业务员。带 `with_arap_unverify: true` 时另须具备对应发票的应收 / 应付弃审功能权限（`AR050105` / `AP050105`）和每张来源发票的数据权限。 |
| 处理批次与现结的凭证 | 取消处理批次的凭证（整批引用）只清凭证号；其中坏账收回（`9H`）的凭证连同收款单审核行和表头的凭证号一起清，核销（`9P`）同 U8 先删 `iFlag=3` 派生行再清凭证号。坏账处理、应付票据处理与现结发票（`XJ`）的凭证默认关闭（第二级写入，仅测试账套开放），条件同 [写入开关](../../guide/writes.md#enable-writes)。 |

**拒绝条件**（带锁检查）：

| 情形 | 结果 |
| --- | --- |
| 没有这张凭证 | 404 |
| 一个外部业务号对应多张凭证 | 409 |
| 来源不在支持范围内（`coutbillsign` 不是 `26`–`29`、`01`、`02`、`48`、`49`、`R0`–`R9`、`P0`–`P9`、`50`、`9F`、`9G`、`9H`、`9P`、`XJ`） | 409 |
| 应收、应付往来明细里引用该外部业务号的行，有一行不是本方支持单据原始行（含现结 `XJ`）或已支持的处理批次（`9I`/`9J`/`BZ`/`9M`/`9N`/`9A`/`9C`/`9D`/`9F`/`9G`/`9H`/`9P`） | 409「该凭证不是发票 / 收付款单 / 应收应付单制单或处理制单…生成的，请在 U8 客户端删除」。没有往来明细引用的凭证（例如制单 504 留下的）可以取消 |
| 凭证已记账、已审核、已出纳签字、所在期间已结账 | 409，U8 原文：「此凭证已记账，不能删除」等 |
| 已做银行对账或往来两清；被红字冲销；正被别人编辑；不是本系统生成的（`coutsysname` ≠ `flag`） | 409 |
| 应收（应付）在凭证月份或单据登记期间已结账 | 409 |
| 提交前核对：凭证行、往来明细、发票线索号、表头凭证号仍引用该外部业务号 | 409 `u8_rejected`（回滚）；提交后读不出或仍有引用 504 `outcome_unknown`，已提交，先核对，不要直接重投 |

外部业务号不回退（同 U8）。凭证正处在一次没有完成的重做中（见下文）时 409「凭证正在重做…」，再提交一次重做补完后即可取消。

## 凭证重做 {#voucher-redo}

按原单据重新拼一张应收应付生成的凭证，原号保存：凭证号、制单日期、凭证类别、附单据数和外部业务号（`coutno_id`）都不变，单据上的凭证号不用改。支持全部 8 类 AR/AP 单据（`sale_invoice`、`purchase_invoice`、`ar_receipt`、`ap_payment`、`ar_bill`、`ap_bill`、`ar_refund`、`ap_refund`）。

```op
POST arap/voucher/redo
type: sale_invoice, purchase_invoice, ar_receipt, ap_payment, ar_bill, ap_bill, ar_refund, ap_refund
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice",
 "pz_id": "AR0000000000001", "digest": "销售客户甲", "income_accounts": {"1000101": "600101"},
 "line_digests": {"1000101": "销售客户甲存货甲"},
 "expect": {"rows_hash": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"}}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "type": "sale_invoice", "pz_id": "AR0000000000001",
 "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 1, "num": "转-0001", "date": "2026-09-30", "pz_id": "AR0000000000001"},
 "bills": [{"type": "sale_invoice", "id": 1000001, "code": "0000000001", "vouch_type": "26",
            "lines": [{"id": 1000101, "inv_code": "01001", "inv_name": "存货甲", "amount": 100.00}]}],
 "current_accounts": {"1000101": "600104"}, "pooled_accounts": [],
 "before": [{"inid": 1, "account": "1122", "account_name": "应收账款", "digest": "销售客户甲", "debit": 113.00, "credit": 0, "qty": 0, "customer": "C900001", "bill_code": "0000000001"}],
 "after": [{"inid": 1, "account": "1122", "account_name": "应收账款", "digest": "销售客户甲", "debit": 113.00, "credit": 0, "qty": 0, "customer": "C900001", "bill_code": "0000000001"}],
 "hand_edited": false, "rows_hash": "…", "after_hash": "…", "reset_lines": [], "reset_digest_lines": [], "repaired": false, "needs_repair": false, "income_lines": []}
```

| 项 | 说明 |
| --- | --- |
| 只改给的 | 重做只改请求里给的，其余沿用凭证现在的。`digest`：整张凭证的新摘要；省略时每张发票沿用它现在往来行的摘要。`income_accounts`：只放要改的发票行（规则同 [制单](#voucher)：末级、未封存，科目有计量单位时数量取发票行）；没给的行（凭证里每张发票的每一行）沿用现在的收入科目。`line_digests`：只放要改摘要的发票行（规则同 [按行摘要](#line-digests)），见下面「按行摘要」一行。`opposite_accounts`：对方分录列示方向（规则同 [对方分录换方向](#opposite-accounts)），省略时沿用现在的。往来行、税额行的科目、金额、数量、日期、类别、凭证号都不能改；数量取发票，不能手填。凭证引用的全部发票（合并制单的凭证有几张）一起重拼。 |
| 现在的科目 | 按凭证现在的分录认：该发票的收入行（贷方、非往来、非销项税科目，来源单据号是这张发票）里项目是该行存货的，只有一个科目、且合计正好等于该存货发票行的合计就是它；同一存货分在几个科目、或合计不等（例如其中一行改到了不核算存货的科目）时按金额把发票行分到分录上，要正好分满、分法唯一才算认出。科目不核算存货（行上没有项目）时，该发票没对上存货的收入行只有一个科目、且合计不少于这些发票行的合计，或者全部收入行只有一个科目，就是它；几个科目时同样按金额把这些发票行分到没对上存货的收入行上（这些收入行都不带项目时），要正好分满、分法唯一才算认出。按金额分时，金额、数量都相同的发票行（同一存货，或落在不核算存货的科目上时不论存货）只能认出它们合起来在哪些科目上，认不出哪行是哪个科目（合并凭证里同科目的行并成一条分录）：都在一个科目上就是它；在几个科目上时这组行不放进 `current_accounts`，放进 `pooled_accounts`（`[{"lines": [行 id], "accounts": [科目，每行一个]}]`）——这组行一行都不给时重做按表体顺序把行配到这些科目上（凭证分录不变），给了其中一行时其余各行不沿用（沿用的配对可能不是凭证上的那一行，会把收入挪到别的科目），按 U8 科目设置取、列进 `reset_lines`，要保留请在 `income_accounts` 里一并给出。按金额分只在一张发票不超过 12 行（同一存货、或存货对不上的行合计）、搜索不超过 2 万步、金额都是正数时做，否则认不出。认得出的放在 `current_accounts`；没给、也认不出的行按 U8 科目设置取，行号放在 `reset_lines`（调用方应提示或让用户指定）。 |
| 按行摘要 | 重做不会把已有的按行摘要收拢成整张摘要，给不给 `line_digests` 都一样。给的行的收入分录用给的摘要；没给的行沿用它现在的收入分录摘要：把这张发票有收入分录的全部行按金额分到它的全部收入分录上（每条分录的贷方正好等于分给它的行的金额合计；行认得出现在的收入科目时只能落在该科目的分录上，分录带项目时只能是该行的存货），每种分法里该行落在的分录摘要都相同才算认出；存货、金额相同的几行落在摘要不同的分录上时分不出哪行是哪条（不按金额或表体顺序硬配），这些行认不出；没有分法、超过 12 行或搜索超过 2 万步时整张发票都认不出（搜索前按「能落」把行和分录分成互不相干的几组，科目带存货项目时即按存货分组，各组单独搜、步数合计，并在凑不满某条分录时提前回头，常见的 8 到 12 行发票在步数内）。认出的摘要与该发票现在的整张摘要相同时按整张摘要处理（改了 `digest` 时跟着新摘要）。现在的整张摘要：先取销项税分录的摘要（都相同时）；再取汇总了几行发票、且不是所含各行现在的摘要都等于它的往来分录的摘要；再取摘要不等于任何一行现在摘要的往来分录的摘要；都定不下来时取第一条往来分录的摘要（同原来），这时如果该发票认出的按行摘要不全相同，认出的全部保留（不拿这个猜的整张摘要去比）。认不出的行用整张摘要；凭证上该发票有摘要不等于整张摘要的收入分录时，这些行号放在 `reset_digest_lines`（它们的摘要可能被收拢，调用方应提示或在 `line_digests` 里给出）。没给 `digest` 时往来、销项税分录保留现在的摘要（往来按分录号，销项税按同一张发票、同科目、同金额的原分录）；给了 `digest` 时按 [按行摘要](#line-digests) 的规则：所含的行摘要都相同才用，否则整张摘要。从没有按行摘要的凭证（收入分录的摘要都等于整张摘要）不给 `line_digests` 时与原来完全相同。U8 客户端里手工改过、认得出的收入分录摘要同样保留。预演的 `after`、`after_hash` 已按此拼好。 |
| 覆盖手工修改 | 重拼的结果覆盖 U8 客户端里对这张凭证的手工修改。`hand_edited` 只看 U8 客户端修改的痕迹：来源单据号为空或是「单号 分录号」、来源列不是本凭证的；与按发票直接制单的结果不同（如改过科目、摘要）不算。先用 `dry_run` 看 `before` / `after` 对比再提交。 |
| `expect` | `{"rows_hash": …}`（`rebuild: true` 另收 `after_hash`）：`rows_hash` 是预览返回的重做前分录摘要，提交时与当前凭证不同 409 `state_mismatch`，`detail` 带 `reason: "stale"` 和当前的 `rows_hash`；`after_hash` 是预览返回的重拼后分录摘要（仅 `rebuild: true` 可用且正式提交必填），按当前设置重拼的结果与预览不同时同样 409 `state_mismatch`，`detail` 带 `reason: "stale"`、`rows_hash` 和新的 `after_hash`，请重新预览。非 `rebuild` 模式省略不比较。 |
| 预演 | `dry_run: true` 过全部检查、重拼、对比后停下，不调用 U8 凭证导入，什么都不写；响应同正式响应（另有 `dry_run`、`mode: validate`），`after_hash` 是拼出的分录的摘要。 |
| `repair` | `repair: true` 只补完上次中断的重做（见下一行），凭证正常时什么也不做；不能与 `digest`、`income_accounts`、`opposite_accounts`、`line_digests`、`expect`、`rebuild` 同给（400）。响应同上，`after` = `before`、`after_hash` = `rows_hash`，没有 `income_lines`。预演时只在回滚的事务里补，`needs_repair: true` 表示正式提交会补。 |
| `rebuild` | `rebuild: true` 按当前 `arap/voucher` 制单规则整张重拼（跳过「沿用原凭证收入科目、摘要、附单据数」层，只用调用方给的 `digest` / `income_accounts` / `opposite_accounts` / `line_digests`，附单据数 = 发票张数；与普通重做一样，部门、业务员等未出现在 `before` / `after` 和 `rows_hash` 里的辅助项也会按当前单据与规则重置，覆盖 U8 客户端手工改过的辅助项），保留原凭证号、制单日期、凭证类别、制单人和外部业务号（`coutno_id`）；往来分录不变量改为按来源发票核对往来借方合计（允许把原逐行拆分的往来分录合并成当前形态），其余所有重做闸门保持不变。**正式提交必须同时带预览返回的 `expect.rows_hash` 和 `expect.after_hash`**（任一缺省 400，先 `dry_run: true` 预览取两者；预览与提交之间设置变化导致重拼结果不同时 409 `stale`）；不能与 `repair: true` 同给（400）。响应另带 `rebuild: true`；不带 `rebuild` 时行为、错误文案和响应与原来完全相同。目前仅在单张发票凭证上实测（多张发票合并的旧形态凭证要求原分录按借方在前、贷方在后且同发票顺序排列，否则 409 拒绝）。 |
| 响应 | `bills`：凭证引用的发票和各自有收入分录的行（`id` 是 `income_accounts`、`line_digests` 的键）。`before` / `after` 的每行：`inid`、`account`、`account_name`、`digest`、`debit`、`credit`、`qty`、`customer`、`item`、`bill_code`（来源单据号）。`reset_digest_lines` 见上面「按行摘要」一行。`after_hash` 是正式重做后回读分录的 `rows_hash`，下次重做可直接作 `expect`。`rows_hash` / `after_hash` 里金额按两位小数、数量按账套的数量小数位（`iStrsQuanDecDgt`，与回读核对的数量容差同一设置）四舍五入，所以预演的 `after_hash` 与正式重做、`repair` 回读的 `rows_hash` 相同。`repaired` 表示本次先补完了上次中断的重做（已提交）。 |
| 幂等与 504 | 建议带[幂等键](../../guide/writes.md#idempotency)。凭证由 U8 凭证导入原号保存（自行提交）后，接口再补回来源列；这之后的失败都是 504 `outcome_unknown`，凭证号、外部业务号不变。先核对凭证，再提交 `repair: true`（或再提交一次重做，用新的幂等键；同一个键会原样重放 504）：接口按往来明细上记的凭证号找到这张凭证，先补回来源列。补回只要凭证未审核、未出纳签字、未记账、没被打开，且这张凭证确是那次重做的（导入器留下的制单标记、按发票往来金额切得开、往来分录与往来明细相同），不看应收月结、单据登记期间、数据权限和「允许修改他人凭证」（它们可能在中断之后才关上，补回只是恢复那次重做应有的样子）；不符 409，什么都不写，请在 U8 客户端核对。补回之前，按外部业务号查这张凭证的 [`arap/voucher/delete`](#voucher-delete) 会 409「凭证正在重做…」。 |
| 拒绝 | 409：凭证不是只由请求 `type` 对应单据原始行（`cProcStyle = cVouchType`）生成的、现结（`XJ` 不支持重做）/ 未审核、凭证已审核 / 已出纳签字 / 已记账 / 已做两清 / 被红字冲销 / 正被别人编辑、总账期间或应收应付月份已结账（U8 原文：「此凭证已审核，不能修改」等）、凭证不在登录日期的年度、他人填制且总账选项不允许修改他人凭证、重拼后的往来行（科目、金额、往来单位、行数）或每张单据的收入 / 对方、税额合计与原凭证 / 单据不符（重拼按常规单据规则 `ArapVoucherPlan` 逐单拼分录、不做跨单据合并：对开启 `bUnite*` / `iMakeShtStyle=1` / `iCtlMakeShtStyle=1` 经 U8 引擎跨单据合并生成的凭证重做时，不带 `rebuild` 会因往来分录行数不同 409，带 `rebuild: true` 会将其**按非合并形态重建**；若须保留跨单据合并形态，请先用 `arap/voucher/delete` 取消制单再重新 `arap/voucher` 制单；早先桥在 `bYPzKMHB` 为假的账套上逐行制的多行发票凭证往来行数不同，「按发票重拼的凭证往来分录 1 行，原凭证 N 行」，请使用 `rebuild: true` 原号重建，或在 U8 客户端修改、取消制单后重新制单）、重拼的分录导入后无法按单据补回（含补回前的往来分录核对；正负混行发票凭证重做在导入前即返回 409「分录按发票的往来金额切分不开」，不支持重做，请在 U8 客户端修改或取消制单后重新制单）、检查之后到导入之前凭证被改动（凭证号、状态或分录变了，分录变了按 `stale`）。凭证状态的这些拒绝（已审核、已记账、期间已结账、登录年度、他人凭证等）`detail` 另带只读视图：`voucher`、`before`、`rows_hash`、`bills`、`current_accounts`、`pooled_accounts`，调用方照样能显示凭证（API 的 `detail` 超过 32 KiB 时不带）。404：没有这张凭证。U8 拒绝保存 409 `u8_rejected`（带原文，凭证未变）。 |
| 导入前的窗口 | 检查在一个事务里做完并提交，导入前再核对一次凭证号、凭证状态和分录摘要；之后到 U8 凭证导入自己读凭证之间仍有毫秒级的窗口（导入器自行提交，不能并进接口的事务），同取消制单的说明。 |
| 权限 | 功能权限同制单 `AR0508`（U8 在应收「凭证查询」里修改凭证，没有单独的授权）；数据权限按发票表头的客户、部门、业务员。 |
| 外部业务号 | 每次重做 U8 凭证导入会另占一个总账外部业务号（`Ap_CancelNo` 的 `GL` 号加一），留下空号，无害。 |

## 处理制单 {#process-voucher}

为一类处理的 1 到 50 个处理号合成一张总账转账凭证。

```op
POST arap/process/voucher
flag: AR, AP
off: partial
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR",
 "cancel_nos": ["YCFAP0000000000001"], "sign": "转", "voucher_date": "2026-09-30"}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "proc_style": "9I", "out_sign": "AR",
 "cancel_nos": ["YCFAP0000000000001"], "rows": 2, "pz_id": "AR0000000000002", "making_system": "AR",
 "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 2, "num": "转-0002", "date": "2026-09-30"},
 "lines": [{"entry": 1, "account": "2202", "debit": 100.00, "credit": 0}, {"entry": 2, "account": "1122", "debit": 0, "credit": 100.00}]}
```

处理号前缀、处理和凭证来源：

| 前缀 | 处理 | 凭证来源 | 备注 |
| --- | --- | --- | --- |
| `YCFAP` / `FCYAR` | 应收冲应付 / 应付冲应收 | `ZZ` | |
| `BZAR` / `BZAP` | 并账 | `BZ` | |
| `HRAR` / `HPAP` | 红票对冲 | | |
| `SYRAR` / `SYPAP` | 汇兑损益 | `SY` | 默认关闭；须 `pl_code`，只做本币批次 |
| `PJJAR` | 票据结算 | `PJ` | |
| `PJTAR` | 票据贴现 | `PJ` | 可给 `expense_code` |
| `PJBAR` | 票据背书 | `PJ` | |
| `CLAR` | 票据退回 | `PJ` | |
| `PJJAP` | 应付票据结算 | `PJ` | 默认关闭；借应付票据、贷银行，缺省类别「付」 |
| `CLAP` | 应付票据退回 | `PJ` | 默认关闭；借应付票据、贷应付账款 |
| `HXAR` / `HXAP` | 核销制单（`9P`） | `HX` | 第一级写入；须开启应收 / 应付选项 `bHXNeedZd`（未开启 409）；若 `TmpZD1` 命中 `iLink=3/6` 受控行需补记 `iFlag=3` 往来明细则 409；支持经 `arap/voucher/delete` 取消制单（先删 `iFlag=3` 派生行再清凭证号） |
| `HZAR` | 坏账发生 / 收回 / 计提 | `JT` | 默认关闭；一次只能是同一种坏账处理，否则 409；支持本币与外币 `9G` 制单，以及直接转销法（`iJtStyle=4` / `iBadAccDeal=4` + `Ap_InputCode` `hzrzkm`）下的 `9G` / `9H` 制单（经 U8 制单引擎生成） |

默认关闭的批次（见 [写入开关](../../guide/writes.md#enable-writes)）：`PJJAP`、`CLAP`、`HZAR`、`SYRAR` / `SYPAP`，它们的取消、制单和 `arap/voucher/delete` 删其凭证同样受限；核销 `HXAR` / `HXAP` 为第一级写入。应付票据的贴现、背书批次 `PJTAP`、`PJBAP` 不收（400）。

| 项 | 说明 |
| --- | --- |
| `pl_code` | 汇兑损益科目编码（U8 在制单界面选，接口不猜），汇兑损益批次必填。 |
| `expense_code` | 贴现费用科目，不超过 40 位、不含空白，只用于 `PJTAR` 批次，省略取基本科目设置；其他批次给了 400。 |
| `sign`、`voucher_date`、`digest` | `sign` 省略为「转」（票据结算、贴现为「收」，应付票据结算为「付」），账套没有时同 `arap/voucher`；`voucher_date` 省略取各批次处理日期中最晚的；`digest` 省略取往来明细上的摘要。 |
| `cash_items` | `cash_items`（形状和规则同 [制单](#voucher)）：票据处理和坏账收回（`9H`）的凭证按「现金流量项目数据来源」给对方分录挂现金流量项目，推不出时 409「…请用 cash_items 指定，或在 U8 客户端制单」；其他处理（应收冲应付、并账、红票对冲、汇兑损益、坏账发生 / 计提）的凭证不挂项目，给了 400「科目 X 在本次凭证里没有现金流量行」。 |
| 权限 | 功能权限 `AR0508` / `AP0508`（制单）。数据权限按往来单位。 |

**坏账处理的凭证**（来源 `JT`，`coutsysname` 为 `AR`）：

| 项 | 规则 |
| --- | --- |
| 分录 | 计提：借参数里的对方科目、贷坏账准备科目。<br>发生：每行借坏账准备科目、贷该行的应收科目（带客户辅助项）。<br>收回：借收款单表头的结算科目（要求现金流量项目时同 `arap/voucher` 收款单的取法）、贷坏账准备科目；表头没有结算科目 409（收款单行的应收科目不能代替）。 |
| 科目检查 | 科目须是登录年度的末级科目，否则 409「坏账准备参数里的科目 X 不存在或不是末级」。 |
| 回写 | 往来明细（`9G` / `9H`）记上凭证信息；`9H` 另回写收款单自己的审核行和收款单表头，收款单已在别处制单则回滚 409；`9F` 回写参数行。字段见页末「U8 实现」。 |
| 外币与直接转销法 | 外币坏账发生（`9G`）及直接转销法（`iJtStyle=4` / `iBadAccDeal=4`）下的 `9G` / `9H` 制单经 U8 制单引擎（`AP_ZD`）生成：非外币科目自动清理多余外币列，直接转销法按 `Ap_InputCode`（`cNote_f='hzrzkm'`、`cArCodeName=<币种>`）取损益科目。 |

## 只读例外 {#read-only}

只读账套上制单默认 403 `account_read_only`，可配只读例外开放，见 [只读账套](../../guide/writes.md#read-only) 和 [配置](../../configuration.md)。

| 接口 | 例外 |
| --- | --- |
| `arap/voucher` | `{"type":"arap","op":"voucher","voucher":"sale_invoice"}`，`voucher` 另可为 `ar_receipt`、`purchase_invoice`、`ap_payment`、`ar_bill`；按 `operators` 或 `callers` |
| `arap/voucher/redo` | `{"type":"arap","op":"voucher_redo","voucher":"sale_invoice"}`（只能是 `sale_invoice`）；按 `operators` 或 `callers`。请求体 `flag` 须是 `AR`、`type` 须等于 `voucher`，路径须恰好是 `arap/voucher/redo`；`voucher` 例外不连带开放重做，重做例外也不开放制单、取消制单。写入策略另需放行 `{"type":"arap","ops":["voucher_redo"]}` |
| `arap/voucher/delete` | `{"type":"arap","op":"voucher_delete","voucher":"sale_invoice"}`（`voucher` 另可为 `purchase_invoice`、`ar_bill`）；按 `operators` 或 `callers`。请求体 `flag` 须与 `voucher` 同侧（`AR` / `AP`）、`type` 须等于 `voucher`，路径须恰好是 `arap/voucher/delete`；与 `voucher`、`voucher_redo` 互不连带。写入策略另需放行 `{"type":"arap","ops":["voucher_delete"]}`（带 `with_arap_unverify: true` 时另需 `(<type>, unverify)` 与匹配的 `vouchers/arap_unverify` 只读例外） |
| `arap/process/voucher` | 只能用 `open`，按批次号开头的字母，如 `arap/process/voucher:HXAR` |

| 项 | 说明 |
| --- | --- |
| 普通预演 | 路径必须恰好是 `arap/voucher`，请求体 `type` 须等于 `voucher`（区分大小写）。预演和带键重发同样判定。核销的例外不连带开放制单。写入策略另需放行 `{"type":"arap","ops":["voucher"]}`。 |
| 混合类型 | 只读账套上只放行两种组合：都是同一类单据且不是应收单，或恰为销售发票加应收单（张数不限）；应收单单独制单、应收单之间合并和别的混合一律 403。取消制单同样。混合时每种类型都要有一项 `voucher` 等于它的例外命中同一个请求（账套、操作员、已验签调用系统；几项可以分别按操作员、按调用系统），缺一种就 403。例如发票 + 应收单要 `sale_invoice` 与 `ar_bill` 两项。审计 `read_only_match` 记顶层 `type` 那项的种类。带 `with_arap_verify: true` 时 `ids` 只能是同一类发票。 |
| `with_arap_verify` | `with_arap_verify: true` 的预演：要同时命中该单据类型的 `arap/voucher` 例外，且同一个请求（账套、操作员、已验签调用系统）单独发 `vouchers/verify` `action=arap_verify` 也会被 `vouchers/arap_verify` 只读例外放行（两项一个按操作员、一个按调用系统也可以）。只读闸门还要求 `dry_run: true`，否则 403 `account_read_only`。`arap_verify` 支持 `sale_invoice` 与 `purchase_invoice`。审计 `read_only_match` 记制单那项的种类。 |
| `with_arap_unverify` | `arap/voucher/delete` 带 `with_arap_unverify: true`（正式与预演均适用）：要同时命中该单据类型的 `arap/voucher_delete` 例外与 `vouchers/arap_unverify` 例外（两项可分别按 `operators` 或 `callers`），写入策略须同时放行 `(arap, voucher_delete)` 与 `(<type>, unverify)`。审计 `read_only_match` 记取消制单那项的种类。 |

<details markdown="1"><summary>U8 实现</summary>

**制单 `arap/voucher`**

- 现金流量：总账选项 `bXJLL`；现金流量科目是 `code.bCashItem`；数据来源的 `bDir` 为 1 对借方行、0 对贷方行。
- 取消制单的核对列：往来明细的 `cFlag` = `flag`、`cProcStyle = cVouchType`。
- 外部业务号核对：总账凭证按 `coutbillsign` = 单据类型、`coutid` = 单号、`coutno_id` = 外部业务号匹配；`bill_code` 是凭证行的 `coutid`；往来明细上的凭证标记是 `cPZid`（= 凭证的 `coutno_id`）。

- U8 没有可无界面调用的制单组件。接口按 U8 的制单规则拼分录，经 U8 凭证导入组件 `U8PzInsert.clsPZInsert.Transact` 保存（同总账新增，组件自行提交，不套在接口的事务里：调用前连接上还有未结束的事务时不调用、返回 500），再做与 U8 相同的回写。
- 三步：
  1. 事务：带锁读单据、过前置检查、拼分录，取外部业务号：`Ap_CancelNo` 里 `cType='PZ'`、`cFlag=AR|AP` 的号加一（`AR` / `AP` 加 13 位补零数字，如 `AR0000000000001`；已被占用就往后跳），提交。
  2. `Transact` 保存凭证（缺省 `renewproofno="y"`、U8 取凭证号；请求指定 `no` 时桥在第 1 步已复用 `GlCheck` 校验前后凭证序时与本期最新日期，预演与正式一致，再发 `renewproofno="n"` 与 `<voucher_id>`，U8 在手工编号账套上按该号保存）。报文带外部来源：`voucher_making_system` = `AR` / `AP`、`reserve1`（`coutsign`：付款单 `RP`、应付单 `AR`，其余同 `flag`；退款单两种都是 `RP`）、`reserve2` = 外部业务号、每条分录 `bill_type` / `bill_id` / `bill_date`（单据类型、单号、制单日期）。按 `AR` / `AP` 被拒且确认未写入时（指定 `no` 且目标号已被他人凭证占用时直接 409，不重试也不误报 504）改用 `GL` 再导一次（响应 `making_system` 说明实际值），仍被拒 409 `u8_rejected`。指定 `no` 时若 U8 编到了别的号，仅当未降级为 `GL`、目标号未写且新号上分录、外部业务号 `coutno_id`、制单日期与制单人均明确匹配本次调用时才补偿删除并 409，否则绝不删除、返回 504 并带出目标号与实际返回号。然后（不在事务里）核对 U8 返回的凭证号上正是这张凭证（行数、借贷合计、未记账），否则 504，不碰它。
  3. 事务：补齐凭证的来源列（`coutsysname`、`coutsign`、`coutno_id`、`coutbillsign`、`coutid` 等）、与 U8 制单一致的列（受控科目行 `ccodecontrol` = 科目的 `cother`、`bvalueedit`、`bPCSedit`、`bCusSupInput` 为 0，其余行 `ccodecontrol='! AR AP #'`、这三列为 1；`bvouchmoneyhold=0`、`iprice=0`、`ctext1` / `ctext2` 为空、`doutdate` = 该行来源单据的单据日期；`GL_CodeRemark` 每个分录一行，U8 制的凭证通常也是这样，少数没有）和 `GL_CashTable.csign`，做回写：往来明细 `cPZid`、`dPZDate`、`cGLSign`、`iGLno_id`、`isignseq`（凭证的会计期间）、`ino_id`（该明细行所在分录的分录号）；发票表体 `cClue` = 外部业务号、`cPZNum`（如 `转-0001`）、`dSignDate`；收付款单、应收应付单表头 `cPzID`、`cPZNum`、`doutbilldate`。核对回写完整、外部业务号没有撞号（U8 客户端取号不等接口的锁：总账里只有本凭证用这个号，往来明细里用这个号的正好是本单的原始行），都对才提交。
- 第 3 步失败：撞号时只按凭证键删本凭证，不清别人的回写。
- 锁键：单据键（`sale_invoice:<id>` 等）、`new:gl`（与总账新增共用）、`arap:voucher:AR|AP`，受全局写闸门约束。合并制单锁键是每张单据的单据键加凭证键。
- 凭证之后可在总账审核、记账。
- 取科目用的表：对方科目设置 `AP_OppCodeSet`（`cFlag`、会计年度）、基本科目设置 `Ap_InputCode`、现金流量项目数据来源 `GL_CashItemDataSource`。往来明细 `Ap_Detail` / `Ar_Detail`，收付款单 `Ap_CloseBill`，应收应付单 `Ap_Vouch` / `Ap_Vouchs`，发票表体改写收入科目的行主键是 `SaleBillVouchs.AutoID`。

**坏账处理的凭证**

- 坏账准备参数里，对方科目列是 `cDyCode`，坏账准备科目列是 `cHzCode`。
- `9G` / `9H` 往来明细回写 `cPZid`、`cGLSign`、`iGLno_id`、`dPZDate`；`9H` 另回写收款单自己的审核行（`cProcStyle = cVouchType = 48`，`ino_id` 取借方银行分录）和收款单表头的 `cPzID`、`cPZNum`、`doutbilldate`；`9F` 回写参数行 `cPZID`。

**取消制单 `arap/voucher/delete`**

- 接口在请求连接的一个事务里执行与 U8 相同的删除和清除。删未记账凭证（`GL_accvouch`、`GL_CashTable`、`GL_CodeRemark`）；同 U8 清除发票表体、`Ar_BadPara`、`AR_RZDetail`、`Ap_Vouch`、`Ap_CloseBill`、`Ap_Note_Sub`、`CM_Balance` 上的凭证号，往来明细的 `cPZid`、`cGLSign`、`iGLno_id`、`isignseq`（`dPZDate`、`ino_id` 不清）。
- 锁键只有 `arap:voucher:AR|AP`，受全局写闸门约束。外部业务号序列 `Ap_CancelNo` 不回退；删除时按 `GL_mvcontrol` 检查凭证是否正被别人编辑。

**凭证重做 `arap/voucher/redo`**

- 找凭证：按外部业务号（`GL_accvouch.coutno_id`）；找不到时按往来明细（`cPZid` = 外部业务号）记的 `dPZDate`、`cGLSign`、`iGLno_id` 找同年度、同类别、同凭证号、同制单日期的凭证，若它每一行的 `coutsysname` 为空、`coutno_id` 是 `GL` 开头的，并且都带导入器保留下来的制单标记（`bvouchAddordele=1`、`ioutperiod` 有值、`doutbilldate` = 往来明细的 `dPZDate`），就是上次重做在导入之后中断的凭证。这些标记只排除在总账客户端录入的凭证；经凭证导入进总账的凭证（外部导入、本桥的总账接口等）同样带着，标记分不开，认错由补回前的核对挡住：按各发票的往来金额切分（借方、贷方合计都须等于往来金额）、往来分录的科目和客户须是该发票往来明细上的，再过带行锁的凭证状态闸门，任何一项不符都不写。
- 三步：
  1. 事务：带锁找凭证（中断的先在单独的事务里补回来源列）、闸门同取消制单的凭证闸门（文案「不能修改」），另要求引用它的往来明细都是本侧请求 `type` 对应单据类型（全部 8 类 AR/AP 单据：销售发票 `26`/`27`、采购发票 `01`/`02`、收付款单与退款单 `48`/`49`、应收应付单 `R0`/`P0`）的原始行（正负混行销售发票重做拒绝 409）；读前像、认现在的收入 / 对方科目和摘要；核对 `expect`；按来源单据重拼（`ArapVoucherPlan` 同制单，没给的科目、摘要用现在的，给了 `line_digests` 时没给的行沿用认得出的按行摘要；凭证类别、制单日期、附单据数取原凭证；合并制单的单据按各自往来行的分录号排序）；核对不变量，并用第 3 步的算法在拼出的分录上试算一遍分录归属和往来明细对应，与拼出的不同就 409；提交（预演在这里停下）。
  2. 导入前复核凭证号、凭证状态、分录摘要（变了 409，什么都没写），再 `U8PzInsert.Transact` 原号修改（`proc="edit"`、`renewproofno="false"`、`voucher_id` = 原凭证号，`enter` = 原制单人，导入器按它写 `cbill`）。导入器修改时删旧行插新行（`i_id`、`RowGuid`、`tvouchtime`、`cpzchcode` 重写），并把来源列改成总账自己的：`coutsysname` 空、`coutsign` 空串、`coutno_id` 换成新的 `GL` 外部业务号、`coutbillsign` / `coutid` / `coutaccset` / `ioutyear` / `doutdate` 清空、`ccodecontrol` 空、受控行的 `bvalueedit` / `bPCSedit` / `bCusSupInput` 改 1、`bvouchmoneyhold=1`、`ctext1` / `ctext2` 空串、`iprice` = 单价，删掉 `GL_CodeRemark`；`ioutperiod`、`doutbilldate`、`bvouchAddordele`、往来明细、发票表体都不动。
  3. 事务：用与制单第 3 步同一段回写补回全部来源列和 U8 制单的列。每行属于哪张发票只按持久的数据算：借方行、贷方行各按发票顺序、按每张发票的往来金额切分（单张也要正好凑满）；写之前核对每张发票的往来分录（借方、科目和客户是该发票往来明细上的、合计等于往来金额，不合并时逐行相同）。往来明细 `ino_id` 指回该发票的往来行，发票原始明细（`cProcStyle` = `cVouchType`）的 `isignseq` 写成凭证期间（同制单，核销等其他行不动）。核对后提交，再在新连接上回读：分录与重拼的一致、来源列、往来明细的指向、`GL_mvcontrol` 没有残留。
- 锁键只有 `arap:voucher:AR`，与应收制单、取消制单串行，受全局写闸门约束。

**处理制单**：见上文各处理的凭证来源；凭证键同 `arap/voucher`。

</details>
