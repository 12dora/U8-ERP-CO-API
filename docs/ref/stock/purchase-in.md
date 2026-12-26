---
title: 采购入库单
summary: 采购货物入库，可无来源录入，也可参照采购订单、来料检验单、不良品处理单、到货单入库。
types: purchase_in
---

采购入库单记录采购货物入库，登录子系统为库存（`ST`）。新增只做来源为库存的无来源单据，蓝字为缺省，`head.red: true` 为红字退库。参照其他单据入库用[参照生单](#generate)。

可改的内容按来源区分，见[修改](#update)。

已启用货位管理的仓库，每行必须指定货位（见[新增](#create)）。取消已指定的货位见[取消货位](position-adjust.md#position-clear)。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

读取一张采购入库单的表头、表体和审核状态。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: purchase_in
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_in", "id": 1000123}
```

```json 响应
{"ok": true, "type": "purchase_in", "id": 1000123, "code": "0000000123",
 "head": {"cwhcode": "W01", "cvencode": "V900001"},
 "lines": [{"cinvcode": "I0001", "iquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见[读取](../../guide/vouchers.md#load)。该类型没有额外响应键。
- 表头另带总账凭证号 `cpzid`，表体另带行版本 `rowufts` 和供应商 `chvencode`。
- 序列号管理的存货每行另带 `serials`，见[序列号](../../guide/vouchers.md#serials)。

## 列表 {#list}

按条件分页列出采购入库单。

```op
POST vouchers/list
type: purchase_in
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_in", "limit": 20}
```

```json 响应
{"ok": true, "items": [{"id": 1000123, "code": "0000000123"}], "next": null, "watermark": "…"}
```

- 过滤条件、分页和增量读取见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的无来源采购入库单（来源为库存，业务类型「普通采购」，本位币）。

```op
POST vouchers/create
type: purchase_in
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_in",
 "head": {"cwhcode": "W01", "cvencode": "V900001", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "ioritaxcost": 113}]}
```

```json 响应
{"ok": true, "type": "purchase_in", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

必填：表头仓库 `cwhcode`、供应商 `cvencode`；每行存货 `cinvcode` 和大于 0 的 `iquantity`。表头另收布尔 `red`（见[红字退库](#create-red)）。校验在调用 U8 之前完成：

| 项 | 规则 | 错误 |
| --- | --- | --- |
| 账套选项 | 采购选项「普通业务必有订单」打开时，蓝字新增、修改里新增行都被拒绝；红字退库不受限 | `409 state_mismatch` 账套设置了普通业务必有订单，不能无来源录入采购入库单 |
| 仓库 | 必填，且必须存在 | `400` 必须指定仓库；仓库不存在 `400` |
| 货位 | 仓库启用货位管理（`Warehouse.bWhPos`）时，每行必填本仓库的末级货位 `cposition`，或用 `positions` 分到多个货位（[一行分到多个货位](../../guide/vouchers.md#positions)）；未启用的仓库不能填货位 | `400` 仓库有货位管理，必须指定货位 cposition |
| 采购类型、收发类别 | `cptcode` 缺省取默认采购类型；`crdcode` 缺省取该采购类型的收发类别；都没有则拒绝 | `400` |
| 供应商 | 必须存在；币种须为本位币 | `400` 必须指定供应商 cvencode；`409 state_mismatch` 外币供应商的采购入库单本期不支持 |
| 存货 | 必须存在、是外购属性、不需来料检验 | `400`；`409` 该存货需来料检验，不能直接入库；`409` 不是外购属性 |
| 批号 | 批次管理或保质期管理的存货必填 `cbatch`；保质期管理的蓝字另填 `dmadedate`、`dvdate`（`imassdate`、`cmassunit` 缺省取存货档案），红字按结存带日期；未启用批次管理的存货不能填 `cbatch` | `400` |
| 单价 | 含税单价 `ioritaxcost`、无税单价 `ioricost` / `iunitcost`、无税金额 `iprice`（按金额反算单价）四选一（任意两项同给 `400`，包括 `iunitcost` 与 `iprice`）；均不传则不写金额 | `400` |
| 税率 | `itaxrate` 缺省取存货档案；给了单价又没有税率则拒绝 | `400` |
| 审批流 | 采购入库单已启用审批流 | `409 workflow_enabled` |

- 原币、本币的单价、金额、税额、价税合计由接口按采购公式补全，见[金额](../../guide/vouchers.md#amounts)。有计量单位组的存货须另带辅计量（`cassunit`），缺了 U8 会拒绝。
- 修改（[修改](#update)）用同一份字段名单。
- 行可填项目，见[出入库单的项目](../../guide/vouchers.md#stock-project)。
- 行可带序列号 `serials`（个数等于数量；红字 `red: true` 的序列号须在库），见[序列号](../../guide/vouchers.md#serials)。

### 红字退库 {#create-red}

表头 `red` 为 `true`（布尔，别的值 `400` red 必须是布尔；`false` 或省略为蓝字）时新增红字退库单。

- 数量、单价与蓝字一样填正数，上表各项校验同样适用（「普通业务必有订单」除外）。没有来源，不回写。
- 红字是出库方向，另查库存：批次管理的存货必须填 `cbatch`（`400`），保质期管理的存货按结存带日期（[保质期存货](material-out.md#shelf-life)）；表头仓库里该存货（按批号、自由项）的可用量不足，或填了货位的行在该货位上的结存不足，`409 stock_shortage`（多行合计）。
- 未审核的红字退库单可[修改](#update)、删除、审核、弃审。参照采购退货单生成的红字入库单同样可以。

## 修改 {#update}

修改未审核的采购入库单，可改的内容按单据来源区分。

```op
POST vouchers/update
type: purchase_in
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_in", "id": 1000123,
 "head": {"cmemo": "补录"},
 "lines": [{"op": "update", "line_id": 900000011, "iquantity": 8}]}
```

```json 响应
{"ok": true, "type": "purchase_in", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

行操作、`line_id` 和通用拒绝条件见[修改](../../guide/vouchers.md#update)、[行操作](../../guide/vouchers.md#lines)。

| 来源 | 行操作 | 可写字段 |
| --- | --- | --- |
| 库存（蓝字或红字退库） | `add`、`update`、`delete`；无货位记录的行支持原位换存货 | 上方字段表 |
| 采购订单、采购到货单（蓝字） | `add`、`update`、`delete`；数量可增可减（不超过来源上限），至少留一行 | 表头 `cmemo`、`cdefine1`–`cdefine16`；表体 `iquantity`、`ioritaxcost`、`ioricost`、`iunitcost`、`iprice`、`itaxrate`、`cbmemo`、项目 `citem_class` / `citemcode`、`cdefine22`–`cdefine37`（新增行另收 `cbatch`、`cposition`、`dmadedate`、`dvdate`、`imassdate`、`cmassunit`） |
| 来料检验单（蓝字） | `update`、`delete`；不能新增行；数量可增可减（不超过检验单剩余，合并检验不超过来源剩余），至少留一行 | 同上（不含新增行） |
| 采购到货单（参照采购退货单的红字） | `add`、`update`、`delete`；数量可增可减（不超过退货行剩余），至少留一行 | 同采购到货单（蓝字） |
| 来料不良品处理单 | `update`；数量不能改、不能删行（`400` 参照不良品处理单的入库单不能改数量；给与当前相同的数量不算修改） | 同来料检验单，不含 `iquantity`；货位用 `positions` |

来源为库存的单据：

- 原位换存货按存在、未停用、非劳务、非序列号、外购、免检及批次 / 保质期规则校验，并清空旧批次、日期与辅计量。
- 新增行按[新增](#create)校验。
- 红字退库单的数量与单价仍填正数，接口将数量、件数、金额写为负数，单价保持正数；提交前确认表头为红字且行数量全负。
- 红字修改后的整张单据按生效仓库重查批次规则与库存可用量；新增行不受「普通业务必有订单」限制。

来源为采购订单、采购到货单、来料检验单的蓝字单据：

- 新增行（`op: "add"`，采购订单、采购到货单来源，以及参照采购退货单的红字）带 `source_line_id` 与 `iquantity`，使用本单表头汇率与税率。保质期管理的存货：订单来源须给 `dmadedate`、`dvdate`（`imassdate`、`cmassunit` 缺省取存货档案）；到货单来源沿用到货行，给了用请求的；采购退货单来源按结存带日期（[保质期存货](material-out.md#shelf-life)），请求的 `dmadedate`、`dvdate` 用来在结存里挑。采购退货单不论本单是否已引用，都须已审核、未关闭、不受审批流控制（`409 workflow_enabled`）。订单来源新增行的生产日期与失效日期、档案保质期对不上时，U8 按失效日期重算生产日期。来源可以是本单尚未引用的订单或到货单：须已审核、未关闭，与本单同供应商、币种、汇率、业务类型，否则 409 `state_mismatch`。
- 来源为采购到货单时，新增后各行不再是同一张到货单的，表头到货单号、日期清空；不再是同一张订单的，表头订单号清空（同[参照生单](#generate)）。
- 参照采购订单时，超订单入库上限由 U8 按 `PU.bOverPO` 与存货档案 `fInExcess` 校验（原文返回），规则见[参照生单](#generate)。
- 来源为采购到货单、来料检验单时，接口在事务内加锁核对不超过来源剩余。
- 保存后核对来源累计数（项见 U8 实现），不符回滚并返回 409 `u8_rejected`。

参照采购退货单的红字单据：数量、单价、金额仍填正数，接口将数量、件数、金额写为负数，单价保持正数；保存后另确认表头为红字、每行数量为负。新增行的 `source_line_id` 是退货行 `Autoid`，可以来自本单尚未引用的采购退货单，条件与表头单号的处理同到货单来源（蓝字）；不按来料检验属性拒绝。

外币单据：币种和汇率沿用单据表头，不能修改。`ioritaxcost`、`ioricost` 是原币单价，`iunitcost`、`iprice` 是本币单价和本币无税金额；另一种货币的单价、金额按本币 = 原币 × 汇率计算。只改数量或税率时单价不变：含税计价的行保持含税单价，其余保持无税单价；本次未给单价时，现有本币单价按汇率折回原币（按账套单价小数位舍入）仍等于原币单价的，保留该本币单价，否则按汇率折算。

拒绝条件：

- 红字单据的来源不是采购到货单、采购订单或库存：409。
- 期初、已记账、已被采购发票或采购结算引用的单据：409。
- 行可带 `serials`（保存后的全部序列号，`[]` 为清空），已录入序列号的单据改数量时必填、不能换仓库，见[修改序列号](../../guide/vouchers.md#serials-update)。
- 外币按除法折算（`foreigncurrency.bcal=0`）时改数量、单价或税率：409；只改备注、自定义项不受限。

金额与批次：

- 修改数量、单价或税率的行由接口重算税价；仅修改备注、自定义项的行不动金额。
- 单价键 `ioritaxcost` / `ioricost` / `iunitcost` / `iprice` 四选一；覆盖单价时保持行原有的含税 / 无税计价方式并反算另一侧单价，传 `iunitcost` 时原样写入本币单价。
- 不能清空批号；改批号、生产日期、失效日期按存货的批次、保质期规则校验（400）。采购入库单表体无折扣列。

货位：

- 已有行可改或重新指定 `cposition`（取消货位后重新指定、用空串 `""` 清空也可以），U8 同步更新货位台账。
- 非空货位须是本仓库末级货位；非货位仓填货位返回 400。新增行可带货位。
- 提交前按本单的货位记录回读核对，不符回滚并返回 409 `u8_rejected`。
- 同一行已拆成多条货位记录时只给 `cposition` 返回 409，请用 `positions` 给出全部货位，见[一行分到多个货位](../../guide/vouchers.md#positions)。货位管理仓库的单据不能换仓库（409）。
- 有货位记录的行（货位台账有该行或行上货位非空）不能删、不能换存货，只能改 `cposition`、项目、`cbmemo` 和表体自定义项，其余 409。改数量或单价时同时给 `positions`，或先[取消货位](position-adjust.md#position-clear)。

## 删除 {#delete}

删除一张未审核的采购入库单。

```op
POST vouchers/delete
type: purchase_in
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_in", "id": 1000123}
```

```json 响应
{"ok": true, "type": "purchase_in", "id": 1000123, "deleted": true}
```

| 条件 | 拒绝 |
| --- | --- |
| 来源 | 只删来源为采购订单、来料检验单、来料不良品处理单、采购到货单（参照到货单生成的蓝字、参照采购退货单生成的红字）或库存的单据；其他来源 `409` 只能删除来源为采购订单、来料检验单、来料不良品处理单、采购到货单或库存的单据 |
| 已记账 | 任何来源，表体已记账：`409` 单据已记账，不能删除 |
| 期初 | 采购期初、库存期初或存货核算期初入库单：`409` 期初采购入库单不能删除 |
| 下游 | 已被采购发票或采购结算引用：`409 state_mismatch`（事务内再查一次） |

- 有货位记录时，接口先让 U8 清除该单据的货位记录再删除，U8 回退货位存量；U8 拒绝清货位 `409 u8_rejected`（带 U8 原文）。只清货位不删单据见[取消货位](position-adjust.md#position-clear)。
- 有序列号的单据，接口先让 U8 删除它的序列号（状态退回），再删除单据。
- 删除后来源累计数由 U8 回退，接口核对；不符回滚 `409 u8_rejected`。通用规则见[删除](../../guide/vouchers.md#delete)。

## 审核与弃审 {#verify}

审核或弃审采购入库单。

```op
POST vouchers/verify
type: purchase_in
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_in", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "purchase_in", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- 蓝字、红字单均可审核、弃审。状态判定和 `409 state_mismatch` 见[审核](../../guide/vouchers.md#verify)。
- 已审核的单据不能修改，要改先弃审。

## 参照生单 {#generate}

参照来源单据生成未审核的采购入库单。

```op
POST vouchers/generate
type: purchase_in
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_in", "source_type": "purchase_order", "id": 1000045,
 "head": {"cwhcode": "W01"},
 "lines": [{"source_line_id": 1000046, "quantity": 5}]}
```

```json 响应
{"ok": true, "type": "purchase_in", "id": 1000124, "code": "0000000124", "source_type": "purchase_order", "source_id": 1000045, "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

来源须已审核、未关闭。`source_type` 省略取采购订单。每行必填 `source_line_id` 和大于 0 的 `quantity`；来源行重复 `400` 来源明细重复，数量超过剩余 `409` 超过可生单数量。

| 来源 | `source_type` | `id` | `lines` | 剩余数量 |
| --- | --- | --- | --- | --- |
| 采购订单（缺省） | `purchase_order` | 订单主键 | 行数上限随桥 `maxLines`（缺省 500）；`source_line_id` 是订单行 `PO_Podetails.ID` | 超订单入库上限由 U8 组件按 `PU.bOverPO` 与存货档案 `fInExcess` 校验（关闭时不超 `iQuantity`，打开时上限 `iQuantity × (1 + fInExcess)`），超限透传 U8 原文 |
| 来料检验单 | `qm_incoming_check` | 检验单 `ID` | 非合并检验恰好 1 行，`source_line_id` 等于 `id`；合并检验 1 到 20 行，每个来源一行，`source_line_id` 是合并来源 `AUTOID`（取自检验单读取响应的 [`merge_sources`](../quality/check.md#load)） | 合格 + 让步接收 − 累计入库；合并检验按来源算 |
| 来料不良品处理单 | `qm_incoming_reject` | 处理单 `ID` | 行数上限随桥 `maxLines`（缺省 500）；`source_line_id` 是处理单表体 `AUTOID` | 处理后数量（`FDIMQUANTITY`，为空取不良品数量）− 已入库数；须一次入库全部 |
| 采购退货单（红字入库） | `purchase_return` | 退货单 `ID` | 行数上限随桥 `maxLines`（缺省 500）；`source_line_id` 是退货行 `Autoid`；`quantity` 填正数 | `−(iQuantity − isnull(fValidInQuan,0) − isnull(fInValidInQuan,0))` |
| 蓝字到货单 | `arrival` | 到货单 `ID` | 可省略（全部未关闭、有剩余的到货行按剩余数量）；带了时行数上限随桥 `maxLines`（缺省 500），`source_line_id` 是到货行 `Autoid` | `iQuantity − isnull(fRefuseQuantity,0) − isnull(fValidInQuan,0) − isnull(fInValidInQuan,0)` |

表头 `cwhcode` 必填（`400` 必须指定仓库），一张入库单一个仓库；参照到货单时表头无 `cwhcode` 取各行一致的 `cwhcode`（不一致 `400` 一张采购入库单只能有一个仓库）。可写字段见各来源下的字段表。

### 参照多张来源 {#generate-sources}

采购订单、蓝字到货单、来料检验单、采购退货单、来料不良品处理单均可多张合成一张入库单（一次只能是同一类来源），用 `sources` 代替 `id` 和 `lines`，通用规则见[多张来源](../../guide/vouchers.md#generate-sources)。

| 项 | 规则 |
| --- | --- |
| 格式 | `[{"id": 来源单据主键, "lines": [...]}, ...]`，行形状同上表；到货单的 `lines` 不能省略，来料检验单每张 1 行，合并检验的每个来源一行 |
| 一致性 | 各张来源同供应商、币种、汇率、业务类型，否则 `409 state_mismatch`（`field` 为 `sources.<i>`）；部门、业务员、采购类型、税率可以不同 |
| 表头 | 部门、业务员、采购类型、税率取第一张来源；仓库只能有一个 |
| 表头订单号 | 参照采购订单时是第一张订单的；参照其他来源时只在各行同一订单时写 |
| 表头到货单号 | 参照多张到货单、退货单时为空；参照多张检验单、不良品处理单时只在各张同一到货单时写。来源以各行的订单行、到货行、检验单为准 |

### 参照采购订单 {#generate-purchase-order}

<!-- fields generate purchase_order -->

- 需要来料检验的存货 `409` 该存货需来料检验，不能直接入库。
- 每行可选覆盖单价与税率（`ioritaxcost`、`ioricost`、`iunitcost` 三者互斥；`itaxrate`）；不给时沿用采购订单行价格。
- 有换算率的存货，入库行带来源（采购订单行、到货单行、来料检验单或采购退货单行）的辅计量单位；浮动换算另带来源的换算率（来源数量 / 件数），件数 = 本次数量 × 来源件数 / 来源数量，保留 6 位小数。修改时新增的来源行相同。
- 一张入库单只有一个仓库：行上给的 `cwhcode` 须与表头相同，否则 `400` 一张采购入库单只能有一个仓库（`field` 为该行的 `cwhcode`）。
- 外币订单：表头币种、汇率取订单的 `cexch_name`、`nflat`；本币 = 原币 × 汇率，规则见[金额与计量](../../guide/vouchers.md#amounts)。
- 账套开启「普通业务必有订单」且订单已有到货单时，参照订单生成入库被 U8 拒绝（该操作会造成订单到货和入库同时存在），改为参照到货单。
- 批次、保质期存货的行给 `cbatch`、`dmadedate`、`dvdate`（`imassdate`、`cmassunit` 缺省取存货档案）。

### 参照来料检验单 {#generate-qm-incoming-check}

<!-- fields generate qm_incoming_check -->

- 检验单须已审核、来源是到货单，到货行未关闭。
- 到货行须有对应的采购订单行，否则 `409 state_mismatch`（检验单没有对应的采购订单行）。
- 非合并检验每张检验单只能 1 行（多行 `400` 非合并检验的检验单只能有 1 行）。
- 合并检验按来源逐行入库（`source_line_id` 是合并明细 `AUTOID`，每张检验单最多 20 行，`maxLines` 更小时以它为准），可以只参照一部分来源、只入一部分数量，分多张入库单。来源不属于该检验单 `400` 明细行不存在；来源已入完 `409` 该合并来源已入库完毕；超过来源剩余 `409` 超过可生单数量。
- 每行的到货行、订单行、单价和自由项取该来源自身的值；各来源须同供应商、币种、汇率、业务类型。
- 行 `cbatch` 缺省取检验单批号。保质期管理的存货：生产日期、失效日期、保质期照抄到货行；行上可给 `dmadedate`、`dvdate`、`imassdate`、`cmassunit`，给了用请求的；`imassdate`、`cmassunit` 仍缺时取存货档案。

### 参照来料不良品处理单 {#generate-qm-incoming-reject}

<!-- fields generate qm_incoming_reject -->

- 处理单须是 QM05、已审核（受审批流控制的须审批完成），来源是到货单且到货行未关闭、有对应的采购订单行。
- 只接处理流程为「降级、让步接收、升级」的行，否则 `409` 该不良品处理方式不能入库；已入库完毕 `409` 不良品处理单已入库完毕。
- `quantity` 必须等于剩余处理后数量，否则 `409` 参照不良品处理单须一次入库全部处理后数量，本行应为 N。同一张处理单的多行生成一张入库单。
- 入库存货是处理后存货（为空取处理单存货），供应商取处理单；部门、业务类型、币种、税率取到货单，单价取采购订单行。`cbatch` 缺省取处理后批号（处理后存货与检验存货相同时再缺省处理单批号）。保质期管理的存货同参照来料检验单，处理后存货与检验存货不同时不抄到货行的日期，须在行上给。
- 这样生成的入库单不能改数量、删行，可以改单价、备注、项目、自定义项和货位（见[修改](#update)）。

### 参照采购退货单（红字入库） {#generate-purchase-return}

<!-- fields generate purchase_return -->

- 退货单须是红字到货单（`iBillType=1`，否则 `409` 来源须为采购退货单）、已审核、未关闭、普通采购、不受审批流控制，行未关闭。不按来料检验属性拒绝（退的是已到货的货）。
- 红字入库从货位出库，货位仓须调用方指定货位，接口不按原蓝字入库行带出。`cbatch` 缺省取退货行批号，自由项照抄退货行；保质期管理的存货按结存带生产日期、失效日期和保质期，结存没有记录时照抄退货行（换了批号时不抄日期）；结存记录的日期与退货行不同时只用记录的，记录缺一个日期时 `400`。行上给的 `cwhcode` 须与表头相同（400）。

### 参照蓝字到货单 {#generate-arrival}

<!-- fields generate arrival -->

- 到货单须是蓝字（`iBillType=0`，否则 `409` 来源须为蓝字到货单）、已审核、未关闭、普通采购，行未关闭。
- 到货行要来料检验（`bGsp=1`）或存货 `bPropertyCheck=1` 时 `409` 到货单的存货需要来料检验，请先报检、检验后参照检验单入库。
- 收货时录入批次日期：行上可给 `cbatch`、`dmadedate`、`dvdate`、`imassdate`、`cmassunit`，给了用请求的；`imassdate`、`cmassunit` 仍缺时取存货档案。参照采购订单同样。到货行没有批号或日期的保质期存货须在请求里给，否则 U8 拒绝（409 `u8_rejected`）。
- 到货行的生产日期、失效日期、保质期、自由项照抄，`cbatch` 缺省取到货行批号；每行可选覆盖单价与税率（`ioritaxcost`、`ioricost`、`iunitcost` 三者互斥；`itaxrate`），不给时沿用到货行价格。这样生成的入库单可以再生成采购发票（行上带订单行）。

### 收发类别、货位与项目

- 收发类别：`crdcode` 省略时取来源采购类型（`cPTCode`；参照检验单、退货单时取到货单、退货单上的）的收发类别；采购类型没有设置时取默认采购类型的；仍没有 `400` 必须指定收发类别（`field` 为 `head.crdcode`）。
- 货位：规则同[新增](#create)的货位项（`field` 为 `lines.<i>.cposition`）。表头仓库不存在 `400` 仓库不存在：编码（`field` 为 `head.cwhcode`）。
- 项目：各来源的行均可填 `citem_class`、`citemcode`，见[出入库单的项目](../../guide/vouchers.md#stock-project)。

生单后接口在同一事务里核对来源累计数已加上本次数量，不符回滚 `409 u8_rejected`；U8 已自行提交时 `504 outcome_unknown`，单据已落库，需人工核对。生单的行可带序列号 `serials`（个数等于 `quantity`），见[序列号](../../guide/vouchers.md#serials)。通用规则见[参照生单](../../guide/vouchers.md#generate)。

<details markdown="1"><summary>U8 实现</summary>

**无来源新增**

- 走 `USERPCO.VoucherCO` 的 `Insert("01", …)`，表头 `cSource` 写「库存」，业务类型「普通采购」，`VT_ID` 取卡片 24 的缺省模板（未设置时 27），本币、汇率 1。`Update("01", …)` 同其他入库单。
- 接口只写表体 `cPosition`，货位台账由 U8 保存时写。
- 单价按采购公式补原币、本币的单价、金额、税额、价税合计；新增时 `bTaxCost` 按所给单价写 1 或 0，修改已有行或生单覆盖时保持原 `bTaxCost` 并按所给单价反算另一侧单价，本币税额为 `iSum − iPrice`。
- 红字退库：写表头 `bredvouch=1`，表体数量、件数和原币、本币的无税金额、税额、价税合计取负（单价不变，同 U8 里手工录的红字退库），`Insert` 的 `bIsRedVouch` 传 true。修改时在同一事务的 `After` 核对中确认 `bredvouch=1` 且每行数量为负（不符则回滚 `409`）；新增保存后在新连接上确认（不符则 `504 outcome_unknown`）。
- `meta` 的采购入库新增表头列出 `red`。

**生单与修改的来源核对（保存后同一事务内）**

| 来源 | 核对 |
| --- | --- |
| 采购订单 | 订单行 `iReceivedQTY` |
| 来料检验单 | 检验单 `FsumQuantity`、合并检验来源 `QMMergeCheckDetail.FSUMQUANTITY`、到货行 `fValidInQuan`、订单行 `freceivedqty` |
| 采购到货单 | 到货行 `fValidInQuan`、订单行 `freceivedqty` |
| 采购到货单（参照采购退货单的红字） | 退货行 `fValidInQuan`（负数）、订单行 `freceivedqty` |
| 来料不良品处理单（修改） | 处理单行 `BFLAG`、到货行 `fValidInQuan`、订单行 `freceivedqty` 均不变 |

核对对象按来源行合计的数量变化（6 位小数）比较，不符回滚并 `409 u8_rejected`；U8 已自行提交时 `504 outcome_unknown`。

**删除的回退核对**

- 来源为来料检验单：核对检验单、合并检验来源、到货行、订单行的累计入库数已退回。
- 来源为来料不良品处理单：核对处理单行已入库标记 `BFLAG` 回到 0。
- 来源为采购到货单：核对到货、退货行 `fValidInQuan` 和订单行 `freceivedqty` 已退回（红字加回、蓝字减去本单数量）。
- 货位：先 `ClearPosition`，再删除；删除后货位记录或表头仍在则回滚 `409 u8_rejected`。
- 已记账看表体 `cbaccounter`；期初看 `bpufirst`、`bIsSTQc`、`biafirst` 任一为真。

**参照生单的写入与核对**

- 来源行在事务里按固定顺序加 `UPDLOCK`、`HOLDLOCK`，再重读可入库数量（参照采购订单的上限由 U8 核对）。
- 参照多张来源：每行写其对应来源的订单行 `iposid` / `cpoid`、到货行 `iarrsid` 与 `cbarvcode` / `dbarvdate`、检验单 `icheckidbaks` / `ccheckcode`；多张检验单时表头 `cchkcode` 为空。修改新增另一张到货单的行后，表头 `ipurarriveid` / `carvcode` / `darvdate` 清空，订单号不同时 `cordercode` 也清空。
- 参照到货单：表头 `csource=采购到货单`，`ipurarriveid` / `carvcode` / `darvdate` 指向到货单，`cordercode` 只在各行属于同一张订单时写；行 `iarrsid` 是到货行 `Autoid`，`iposid` / `cpoid` 取到货行的订单行，单价、税率取到货行。
- 红字入库：表头 `bredvouch=1`、`csource=采购到货单`（U8 库存来源枚举里没有「采购退货单」），`carvcode` / `ipurarriveid` 指向退货单，行 `iarrsid` 是退货行 `Autoid`，数量、金额为负。多张退货单时 `carvcode` / `darvdate` / `ipurarriveid` 为空。保存后核对退货行 `fValidInQuan` 和订单行 `freceivedqty` 减了本次数量。
- 参照不良品处理单：事务里锁住处理单行后重查已入库标记、处理后数量和剩余；保存后核对每行已入库数加了本次数量、入库满额时 `BFLAG` 为 1。
- 外币订单的原币按采购公式计算，本币按汇率算（`iSum = round(ioriSum × 汇率, 2)`、`iPrice = round(iOriMoney × 汇率, 2)`、`iTaxPrice = iSum − iPrice`；指定 `iunitcost` 时原样写入本币单价）。

**序列号**

- 读取：按单据主键查序列号明细表 `ST_SNDetail_PUIN`（`iVouchID` 表头主键、`iVouchsID` 表体主键），按 `iVouchsID` 并到各行。
- 新增、生单：单据保存之后、提交之前，同一连接同一事务调序列号组件 `UFSTSNCO.clsUFSTSNCO`：`Init`，`Load(bAddew=true)` 取 U8 按数量排好的空行，填 `cinvsn`，`Save(bSelfTran=false)`；再回读明细行数。不直接写 `ST_SNDetail_*` / `ST_SNState`。
- 修改：同一事务内先 `Save_Batch(…, "del", …)` 清除整单的序列号，再 `USERPCO.VoucherCO.Update`，然后按新增的办法写回各行最终的序列号（没改的行连同备注、序列号自定义项原样写回），核对各行个数和总数。
- 删除：单据有序列号明细时，先 `Save_Batch(…, "del", …)` 再 `Delete`（否则 `Delete` 卡在模态界面）。详见 [U8 行为说明](../../u8-notes.md)「序列号」。

**权限与登录**

登录子系统 `ST`；功能、数据权限见[U8 权限](../../guide/permissions.md)。

</details>
