---
title: 发货单
summary: 按销售订单发货，是销售出库单和销售发票的来源。
types: dispatch
---

发货单（`dispatch`，蓝字）通常参照[销售订单](sale-order.md)生成，也可在账套允许时无来源新增。它是[销售发票](sale-invoice.md)和销售出库单的来源。红字发货单是[退货单](sale-return.md)，与发货单同表，两个类型互不通用。

行主键 `line_id` 和生单时的 `source_line_id` 是 `DispatchLists.iDLsID`，发货单主键是 `DispatchList.DLID`。支持整单与按行[关闭、打开](#close)。读取按操作员的数据权限过滤。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取发货单的表头、表体和审核状态。

```op
POST vouchers/load
type: dispatch
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000321}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "code": "0000000321",
 "head": {"ccuscode": "C900001", "cdepcode": "D901", "ddate": "2026-01-16", "chdefine3": "示例"},
 "lines": [{"idlsid": "1000654", "cinvcode": "I0001", "cwhcode": "W01", "iquantity": "5", "cbdefine5": "示例"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 读到红字发货单（退货单）400 `bad_request`，`detail.reason` 为 `type_mismatch`、`detail.type` 为 `sale_return`，请改用[退货单](sale-return.md)。
- 表头、表体另带扩展自定义项列（小写，表头 `chdefineN`、表体 `cbdefineN`）；账套没有扩展表时不加。预演响应的 `docs` 同样带这些列。
- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出蓝字发货单表头。

```op
POST vouchers/list
type: dispatch
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch",
 "filter": {"cus_code": "C900001", "verified": true}, "limit": 100}
```

```json 响应
{"ok": true, "type": "dispatch",
 "items": [{"id": 1000321, "code": "0000000321", "doc_date": "2026-01-16", "cus_code": "C900001",
            "dep_code": "D901", "verified": true, "closed": false, "red": false}],
 "next": null, "watermark": "1234567"}
```

- 只列蓝字发货单（`cVouchType=05` 且 `bReturnFlag` 为 0 或空）；红字发货单用 `sale_return` 列。`vouchers/search`、`vouchers/load` 同此。
- 过滤、增量和续读见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

无来源新增一张未审核的蓝字发货单。参照销售订单生成见[参照生单](#generate)。

```op
POST vouchers/create
type: dispatch
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch",
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901"},
 "lines": [{"cwhcode": "W01", "cinvcode": "I0001", "iquantity": 5, "itaxunitprice": 113}]}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "code": "0000000321",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 账套选项「普通销售必有订单」（`SA.bMustSO_ptxs`）为真时 409 `state_mismatch`「账套设置了普通销售必有订单（SA.bMustSO_ptxs），不能无来源录入发货单」。
- 业务类型固定「普通销售」，蓝字，制单人是登录操作员姓名。价税按单行重算（同销售订单），见[金额与计量](../../guide/vouchers.md#amounts)。
- 币种：`cexch_name` 留空或填本位币时写本位币、汇率 1，另给的 `iexchrate` 必须是 1，否则 400；填外币时必须给大于 0 的 `iexchrate`（400「外币 x 必须填写汇率 iexchrate」）。
- 部门：留空 `cdepcode` 时取客户档案的分管部门；都没有时调用 U8 之前 400「无来源发货单需要部门 cDepCode」（`field` 为 `head.cdepcode`）。
- 字段不在名单里 400「不能设置字段 x」，不在 U8 模板里 400「未知字段 x」；缺必填 400「必须填写 x」；数量要大于 0。表头加 `cdefine1`–`cdefine16`，表体加 `cfree1`–`cfree10`、`cdefine22`–`cdefine37`。

## 修改 {#update}

修改未审核发货单：改表头、改表体数量或单价/税率/折扣，或新增参照来源订单的行。

```op
POST vouchers/update
type: dispatch
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000321,
 "head": {"cshipaddress": "示例地址", "chdefine3": "示例"},
 "lines": [{"op": "update", "line_id": 1000654, "iquantity": 4}]}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "code": "0000000321",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 客户 `ccuscode`、业务类型 `cbustype`、存货 `cinvcode` 和来源行关联不能改（400）。通用规则见[生单来的单据](../../guide/vouchers.md#update-sourced)。
- 数量可增减。账套销售选项 `SA.bOverOrder`（有无超订单发货控制）开启时，超过来源订单行可发数量 409「超过可生单数量」；关闭时不限上限。
- 表头 `cgatheringplan`：同时重算立账字段；发货单已开票时 409。
- 表头 `itaxrate`：级联至全部未删行；行上单独传 `itaxrate` 须与最终表头税率一致，否则 400。
- 表体定价字段：每行最多一个驱动键 `itaxunitprice` / `iunitprice` / `isum` / `kl` / `kl2` / `idiscount`（多个 400），另可配 `iquotedprice`、`itaxrate`，由接口调用 U8 重算金额。
- 表体销售单位 `cunitid`（可选）：须为存货计量单位组内的单位编码，单计量存货不收（400，`field` 为 `lines.<i>.cunitid`）。空白串等同未传（修改行只有空白 `cunitid` 时按空修改行 400 拒绝）；与该行原单位相同时不做换算率检查也不改动行。换为同组其他单位时按单位档案更新 `iInvExchRate`（主计量取 1，辅计量取 `iChangRate`）并重算件数 `iNum` = 数量 / 换算率（6 位小数四舍五入），数量、单价和金额不变；保存后在同一事务里回读，不符回滚 409 `u8_rejected`。
- 已开票的行（`iSettleQuantity ≠ 0`）不能改价格、税率、折扣字段，也不能改表头 `itaxrate`（409 `state_mismatch`「第 N 行已开票，不能改单价」）。
- 表体 `cfree1`–`cfree10` 须是存货启用的自由项，否则 400。
- 修改或[变更](#change)后的表体行数超过 2000 行且多于原行数时返回 400（`field` 为 `lines`）。

### 拒绝条件与扩展自定义项 {#update-rules}

- 拒绝：非蓝字 400「仅支持蓝字发货单」，`cVouchType` 不是 05 400「仅支持发货单类型 05」，期初 400「不支持期初发货单」；已关闭 409；已被销售出库或销售发票引用 409「单据已有下游单据」。
- 表头扩展自定义项 `chdefine1`–`chdefine99`：列须在账套里存在，否则 400「账套没有扩展自定义项 chdefineN」（`field` 为 `head.chdefineN`）。规则见[扩展自定义项与落库核对](../../guide/vouchers.md#extra-defines)。
  - 值是字符串（最长 120 个字符且不超过列宽）或有限数字；空串等于没给（不写、不清空），不接受 JSON `null`。
  - 请求里没有其他修改时 400「没有要修改的内容」。
- 回写核对：订单行 `iFHQuantity` 与 `iFHMoney`、改价或新增行的原币 / 本币金额拆分与请求的定价键；扩展自定义项保存后回读，不符回滚 409 `u8_rejected`。

### 新增行 {#update-add}

发货单可带 `op: add` 的行，新增参照来源销售订单的行（退货单、销售发票也支持 `op: add`，见对应接口页）。

- 新增行必填 `source_line_id`（订单行 `iSOsID`）、`iquantity`（大于 0）、`cwhcode`，可选 `cbatch`、`cunitid`（规则同修改与参照生单）、`cmemo`、`itaxunitprice`、`iunitprice`、`isum`、`itaxrate`、`kl`、`kl2`、`idiscount`、`iquotedprice`、`cfree1`–`cfree10`（存货须启用该自由项）、`cdefine22`–`cdefine37`；不能带 `line_id`，同一订单行不能加两次。
- 订单行必须属于本发货单已有行的来源订单（400「只能新增本发货单来源销售订单的行」），客户相同；订单已审核，订单和行未关闭（409）。
- 数量上限同已有行：`SA.bOverOrder` 开启时超过订单行可发数量 409「超过可生单数量」（事务里加锁再核一次），关闭时不限。
- 发货单本身仍须未审核、没有下游。
- 保存后按订单行和数量匹配新行、核对订单行累计发货数与累计发货金额 `iFHMoney` 以及新行原币 / 本币金额，不符 409 并回滚。预演是 `rollback` 模式。

### 改单号 {#update-code}

表头可带 `cdlcode`，将未审核发货单的单号改为给定的值。用于删除旧发货单、重新生成之后沿用旧单号。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000322,
 "head": {"cdlcode": "0000000321"}}
```

- 值是字符串，去首尾空白后 1 到 30 个字符，不含空白和「|」，否则 400（`field` 为 `head.cdlcode`）。可以只改单号，也可以与其他表头字段、行一起改。
- 等于当前单号时不改。只给了这个、没有别的修改时不调用 U8，直接返回单据（已审核的单据也是 200）。
- 编号规则为完全自动编号：409 `code_auto_only`。完全手工编号和「手工改动，重号时自动重取」可以改。
- 单号已被其他发货单或退货单使用：409 `code_taken`。保存前在事务里加锁再查一次。
- 单号末尾的流水号大于该日期（种子）在编号历史里已取到的流水号，或找不到对应的编号历史：409 `code_unissued`。末尾不是流水号位数数字，或总长与定长编号规则不同的单号（自动编号不会取到）不按流水号检查。
- 其余拒绝条件同上：已审核 409 `state_mismatch`，已关闭、已有下游 409。变更（`vouchers/change`）、生单、新增不收 `cdlcode`。
- 保存后在同一事务里回读，不符回滚 409 `u8_rejected`：单号等于请求；系统条码（表头 `csysbarcode`、表体 `cbsysbarcode`）里没有原单号那一段；单号只有本单一张；编号历史没有变；只改条码的行数量、金额、仓库、批号没有变。预演是 `rollback` 模式。
- 发货单改单号未在 U8 V18.0 上验证。

## 删除 {#delete}

删除一张未审核的蓝字发货单。

```op
POST vouchers/delete
type: dispatch
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000321}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "deleted": true}
```

- 已被销售出库或销售发票引用的不删；非蓝字、期初同审核一样拒绝。其余条件 409 `state_mismatch`。
- 同一删除事务内一并删除其扩展自定义项行，见[删除](../../guide/vouchers.md#delete)。

## 审核与弃审 {#verify}

审核或弃审发货单。

```op
POST vouchers/verify
type: dispatch
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000321, "action": "verify"}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-16"}
```

- 只接受蓝字发货单：红字（`bReturnFlag`）、`cVouchType` 不是 `05`、期初（`bFirst = 1`）都直接拒绝。
- 已有退货单行（`iCorID`）指向其明细的发货单不能弃审，409「发货单已有退货单，请先删除退货单」。
- 成功判定和回读见[审核](../../guide/vouchers.md#verify)。

## 专用审核路由 {#verify-route}

按发货单主键审核或弃审，先检查 U8 审批流。

```op
POST dispatches/verify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "id": 1000321, "action": "verify"}
```

```json 响应
{"ok": true, "acc": "801", "id": 1000321, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-16"}
```

- `id` 是 `DispatchList.DLID`；不支持预演，需要预演请用 `vouchers/verify`。限制同 `vouchers/verify` 的发货单：只收蓝字，已有退货单行指向的发货单不能弃审。
- `verified_by` 取审核人 `cVerifier`，`verified_at` 优先取审核系统时间 `dverifysystime`，否则取审核日期 `dverifydate`。
- 审批流：U8 审批流表里没有该单据，或审批流表不可用，409 `workflow_unknown`（查不到不当成「没有启用」）；单据已发布审批流或自身的 `iswfcontrolled` 为真，409 `workflow_enabled`。

## 参照生单 {#generate}

参照一张或多张已审核、未关闭的销售订单，按行生成未审核的发货单。

```op
POST vouchers/generate
type: dispatch
```

<!-- fields generate sale_order -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000123,
 "head": {"ddate": "2026-01-16", "caddcode": "01"},
 "lines": [{"source_line_id": 1000456, "quantity": 5, "cwhcode": "W01", "cbdefine5": "示例"}]}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "code": "0000000321", "source_type": "sale_order", "source_id": 1000123,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- `lines` 必填，行数上限随桥 `maxLines`（缺省 500）；剩余数量 = `iQuantity - isnull(iFHQuantity,0)`，超过 409「超过可生单数量」。
- 批次管理的存货按行给 `cbatch`。保质期管理的存货另按发出仓库的结存带生产日期、失效日期等各列（[保质期存货](../stock/material-out.md#shelf-life)）；有多组日期时行上给 `dmadedate`、`dvdate`。修改发货单时的新增行、改批号不带这些日期。
- 行上可覆写定价字段：每行最多一个驱动键 `itaxunitprice` / `iunitprice` / `isum` / `kl` / `kl2` / `idiscount`，另可配 `iquotedprice`、`itaxrate`，由接口重算金额；不传时沿用订单行价格。
- 行上可指定销售单位 `cunitid`（可选字符串，省略或空串沿用订单行单位，不收 `inum`）：单位须存在且属于该行存货的计量单位组，单计量存货拒绝，返回 400，`field` 为 `lines.<i>.cunitid`（多张订单为 `sources.<s>.lines.<i>.cunitid`）。与来源订单行单位相同时不查档案换算率也不改动行（保留原换算率与件数计算）；换为同组其他单位时从计量单位档案取换算率 `iInvExchRate`（主计量单位为 1，无固定换算率 400）并按 `iNum` = 数量 / 换算率（6 位小数四舍五入）计算件数；数量、单价、金额和原订单行单位不变。保存后在同一事务里回读落库单位，不符回滚并返回 409 `u8_rejected`。
- 仓库必填：行上的 `cwhcode`，否则表头，否则来源行；都没有 400「必须指定仓库」。
- 表头 `caddcode` 缺省照抄订单；给了就覆盖，须是订单客户的收货地址编码，否则 400「收货地址编码 X 不是客户 C 的收货地址」（`field` 为 `head.caddcode`）。发货单的地址文本 `cshipaddress` 不随之改变，需要时在同一请求的表头一并送。
- 表头 `cdefine1`–`16`、扩展自定义项 `chdefine1`–`99`，表体扩展自定义项 `cbdefine1`–`99`，规则同[扩展自定义项与落库核对](../../guide/vouchers.md#extra-defines)（空串等于未传，`null` 不接受，格式无效 400，`field` 为 `lines.<i>.cbdefineN`）。请求没有任何表体扩展自定义项时不做行核对。
- 表体扩展自定义项由接口按来源订单行 `iSOsID` 找到本次保存的发货单行后写入并逐项回读。保存的行与请求不一致（行数不等、某个请求行不是恰有一条数量相同的发货单行）时回滚并 409 `u8_rejected`「U8 保存的明细与请求不一致」。
- 接口不保证订单行的 `cbdefineN` 带到发货单行，需要时在请求里给出。
- 新单主键和单号的取法、类型不符的处理见[参照生单](../../guide/vouchers.md#generate)。

### 多张销售订单 {#generate-sources}

一张发货单参照多张销售订单时，用 `sources` 代替 `id` 和 `lines`：

```json
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "head": {"ddate": "2026-01-16"},
 "sources": [{"id": 1000123, "lines": [{"source_line_id": 1000456, "quantity": 5, "cwhcode": "W01"}]},
             {"id": 1000130, "lines": [{"source_line_id": 1000470, "quantity": 3, "cwhcode": "W01"}]}]}
```

| 项 | 规则 |
| --- | --- |
| 格式 | 通用规则见[多张来源](../../guide/vouchers.md#generate-sources)。每张来源的 `lines` 同单张订单，逐行核对剩余数量；表体行按 `sources` 的顺序排列 |
| 一致性 | 各张订单的客户 `ccuscode`、币种 `cexch_name`、汇率 `iexchrate`、表头税率 `itaxrate`、业务类型 `cbustype`、销售类型 `cstcode`、现款结算标志 `bcashsale`、部门 `cdepcode`、开票单位 `cinvoicecompany`、付款条件 `cpaycode`、收付款协议 `cgatheringplan`、发运方式 `csccode`、收货地址编码 `caddcode`、收货地址 `ccusoaddress` 须与第一张相同 |
| 不一致 | 409 `state_mismatch`，`field` 为 `sources.<i>`，`detail.reason` 为 `source_mismatch`，`detail.fields` 列出不同的字段名。请求的 `head` 给了其中的字段时同样核对 |
| 表头 | 订单号 `csocode` 和 `head` 没有给的字段取第一张订单，包括业务员 `cpersoncode`、表头自定义项和联系人（各订单可以不同）；`head` 给了业务员时用给的；备注 `cmemo` 只取 `head`。哪张订单在前由调用方决定 |
| 表体 | 每行的订单号、订单行号、价格和税率取自己的订单 |

- 操作员须能读取每张来源订单（功能权限和数据权限，同 `vouchers/load`），否则 403 `no_permission`，`field` 为 `sources.<i>`。
- U8 重算某一行的数量时拒绝，409 `u8_rejected`，`field` 为 `sources.<i>.lines.<j>`；保存后按来源行核对行数和数量，不一致时回滚并返回 409 `u8_rejected`。
- 整张单据在一个事务里保存，保存前锁住各订单再核对一次：期间被关闭、弃审或发走而剩余不够时 409。各订单行的累计发货数量 `iFHQuantity` 分别回写；修改、变更、删除发货单时分别增减。
- 由这张发货单生成的销售出库单，每行的 `iorderdid`、`iordercode` 是自己的订单。
- 修改时新增行可以来自本单已有的任一张来源订单，不能新增其他订单的行。
- `meta` 的 `features.dispatch_multi_source` 为 `true` 表示支持；没有这一项的版本不支持，返回 400。

## 变更已审核发货单 {#change}

变更已审核的发货单，保存后仍为已审核，表头写变更人，可写变更原因。

```op
POST vouchers/change
type: dispatch
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000321,
 "lines": [{"op": "update", "line_id": 1000654, "iquantity": 6}], "reason": "客户追加"}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "code": "0000000321",
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-16"}, "lines": 1}
```

- 改表头 `ddate`：原日期或新日期所在月份销售管理已结账，或日期不在任何会计期间里，`409 period_closed`（`field` 为 `head.ddate`）。修改、变更以及退货单、销售发票的修改同此。
- 与修改的不同：不查下游单据。数量可以增减，低于已出库数量由 U8 拒绝（409 `u8_rejected`，U8 原文）；已有下游出库单时改仓库 `cwhcode` 或销售单位 `cunitid` 由 U8 拒绝（「已经出库，不可以修改存货及其属性」），已有下游销售发票时改 `cunitid` 同样由 U8 拒绝（「已经开票，不可以修改存货及其属性」）。无下游单据时 U8 接受变更 `cunitid`（含 `op: add`）并同步更新订单行累计发货件数 `iFHNum`。
- 可写字段、校验与回读核对同修改。
- 已有销售出库单或销售发票时，U8 接受变更表头 `cdepcode`、`cpersoncode` 和表体价格，但只更新发货单（及订单行 `iFHMoney`），不改已生成的出库单与发票。需要同步下游业务员与往来明细时用[修正历史发货单表头](#head-fix)。
- `reason` 可选，1 到 120 字，写入变更原因 `cChangeMemo`。
- 单号 `cdlcode` 不收（改单号只在[修改](#update-code)里），400「不能修改字段 cdlcode」，`field` 为 `head.cdlcode`。
- 功能权限：发货单变更 `SA03020113`；写入策略的操作名 `change`，规则键 `write:voucher:dispatch:change`，要单独放行。拒绝条件和通用规则见[变更](../../guide/vouchers.md#change)。
- 命令行 `voucher-change --type dispatch --id N --file change.json [--reason 文本]`，Python 客户端 `voucher_change(call, VoucherChange(kind, head, lines, reason=None), idempotency_key=None)`。

## 修正历史发货单表头 {#head-fix}

修正已审核、且已有销售出库单或销售发票的发货单的收货地址编码和业务员，并按规则同步下游。

```op
POST vouchers/head_fix
type: dispatch
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000321,
 "fields": {"addr_code": "02", "person_code": "P900002"},
 "expect": {"addr_code": "01", "person_code": "P900001"}}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "code": "0000000321", "changed": true,
 "before": {"addr_code": "01", "person_code": "P900001"},
 "after": {"addr_code": "02", "person_code": "P900002"},
 "downstream": [
  {"table": "rdrecord32", "id": 900000002, "code": "0000000412", "action": "updated", "fields": ["addr_code", "person_code"]},
  {"table": "SaleBillVouch", "id": 900000003, "code": "0000000421", "action": "skipped", "reason": "shared", "value": {"addr_code": "01"}},
  {"table": "Ar_Detail", "invoice": "0000000421", "rows": 4, "action": "updated"}],
 "undo": {"addr_code": {"rdrecord32": [900000002]},
          "person_code": {"rdrecord32": [900000002], "Ar_Detail": [501, 502, 503, 504]}}}
```

U8 客户端不允许修改这类发货单的收货地址和业务员（`vouchers/update` 同样拒绝）。本路由只改这两个描述列，不改金额、数量、日期、部门、单据状态、审核人，不动总账。

参数规则：

| 参数 | 说明 |
| --- | --- |
| `type` | 目前仅接受 `dispatch`（蓝字、红字发货单均可），其他值 400 |
| `id` | 发货单主键 `DispatchList.DLID` |
| `fields` | 至少一项，键只收 `addr_code`（收货地址编码，0 到 30 个字符）、`person_code`（业务员编码，1 到 20 个字符），其他键 400。值首尾不能有空白，不含控制字符。`addr_code` 写空串表示清空，用来回滚「原来为空、后来补填」的编码；`person_code` 不能为空 |
| `expect` | 必填，`fields` 中每一项均须给出表头当前值，空串表示当前为空；多出的键 400。不符 409 `state_mismatch`，消息列出字段、期望值、实际值 |
| `undo` | 可选，回滚用：必须是正向响应里的 `undo` 原样。传入即为回滚模式，下游仅恢复其中列出的行。键须在 `fields` 里，表只收 `rdrecord32`、`SaleBillVouch`（`person_code` 另收 `Ar_Detail`），每个列表最多 500 个主键 |
| `dry_run` | `true` 为 `validate` 模式：在事务里跑完全部检查与下游计划后不写库，返回与正式响应同形的结果，另带 `dry_run: true`、`mode: "validate"`；请求值全都已是当前值时同样返回（`changed: false`）；不能同时带 `Idempotency-Key` |

校验顺序（先 400，再按下面顺序）：

| 顺序 | 拒绝 |
| --- | --- |
| 1 | 发货单不存在 404 `not_found` |
| 2 | 发货单未审核 409 `not_audited`（预演也一样；未审核的发货单用修改） |
| 3 | `expect` 与当前值不符 409 `state_mismatch` |
| 4 | 要改业务员而表头当前业务员为空 409 `person_empty`（修改后无法回滚） |
| 5 | `addr_code` 非空时不在该发货单客户的收货地址里 409 `address_not_found`（清空不检查） |
| 6 | `person_code` 不在人员档案，或在发货单日期已失效 409 `person_invalid`；所属部门不等于发货单部门 409 `person_department_mismatch` |
| 7 | 要改的那一项原值本身写不回去 409 `not_reversible`（原收货地址非空却不在该客户的收货地址档案里；原业务员不存在、在发货日期无效、部门不是发货单部门，或不在操作员的数据权限内） |

请求值全部已等于表头当前值时成功返回 `changed: false`，不写库。本路由从不改部门。

同一事务里的写入：

1. 发货单表头按 `DLID` 更新 `caddcode` / `cPersonCode`。送货地址文本、修改人、日期、审核人一概不动。
2. 下游销售出库单：从这张发货单的行找到的每张出库单表头。出库单里有任一行不是这张发货单供货的，跳过（`reason=shared`）；当前值已经等于新值，跳过（`already_new`，不是错误）；当前值不等于发货单旧值，跳过（`differs`，响应带它的当前值）；否则更新。按字段分开判断，响应的 `fields` 列出实际更新的字段，`skipped_fields` 给出跳过的字段和原因。
3. 下游销售发票：同样逐张判断，取它全部来源发货单。同时满足才更新：没有外来行（行上 `iDLsID` 为空）；发票当前值等于发货单旧值；发票的其他来源发货单都已经是新值。
   - 发票本身已是新值记 `already_new`，其余记 `shared` 或 `differs`；来源发货单多到查询放不下时报 `too_many`，不会静默截断。
   - 改业务员时再更新该发票自身的往来明细行；收款单、核销行是别的单据，永远不碰。
4. 永远不碰：销售订单、各变更历史表、总账凭证、应收汇总、应收应付结算单据、调用方系统里的数据。

- 比较时去首尾空白、不分大小写，NULL 与空串视为相同；写入的是档案里的规范写法，所以库里原来带多余空白或大小写不同的值，经正向加反向调用后会变成规范写法。
- 响应 `changed` 为 true 表示发货单表头已修改；`before`、`after` 只含请求里带的键；`downstream` 逐条记录处理结果；`undo` 记录实际写入的行（字段 → 表 → 主键，出库单、发票是表头主键，`Ar_Detail` 是 `Auto_ID`），没有下游被改时为 `{}`。调用方必须存档 `undo` 作回滚依据。正向时某个 `undo` 列表会超过 500 个主键 409 `too_many`，不会只处理一部分。
- 写后在同一事务内回读，与请求不符 504 `outcome_unknown`（已回滚，先[读取](#load)核对再决定是否重试）。

### 回滚 {#head-fix-undo}

将 `fields` 与 `expect` 对调，并将正向响应的 `undo` 原样放入请求的 `undo`，再次调用。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000321,
 "fields": {"addr_code": "01", "person_code": "P900001"},
 "expect": {"addr_code": "02", "person_code": "P900002"},
 "undo": {"addr_code": {"rdrecord32": [900000002]},
          "person_code": {"rdrecord32": [900000002], "Ar_Detail": [501, 502, 503, 504]}}}
```

- 带 `undo` 时发货单表头正常处理（核对 `expect`、写、回读），下游只恢复 `undo` 列出的行和字段，不再做 shared / differs / already_new 判断，也不碰别的行。`undo` 里每一行当前必须等于本次 `expect` 里该字段的值，否则 409 `state_mismatch`，消息写表名和主键，整笔回滚；列出的行必须属于这张发货单，否则 409 `undo_foreign`。
- 不带 `undo` 的反向调用按规则重新匹配下游，不能保证精确还原：例如合并发票的另一张来源发货单已是新值时，反向调用会跳过该发票；正向为 `already_new` 的出库单也可能被改掉。只有带 `undo` 才保证每一行回到原值。
- 回滚调用在审计日志里有标记。响应的 `downstream` 列出实际恢复的记录，响应的 `undo` 用于再次回滚。

### 权限与策略 {#head-fix-policy}

- 功能权限「发货单变更」`SA03020113`；数据权限按发货单表头的客户、部门、原业务员、销售类型，新业务员另按人员权限。
- 写入策略的操作名 `head_fix`，放行 `vouchers/update` 不连带放行本路由。只读账套上须配只读例外 `{"type":"vouchers","op":"head_fix"}`（路径必须恰好是 `vouchers/head_fix`），该例外只放行本路由，见[只读账套](../../guide/writes.md#read-only)。同一单据锁与修改发货单相同（红字发货单另加退货单锁）。
- 命令行 `voucher-head-fix --type dispatch --id N --addr-code X --person-code Y --expect-addr-code A --expect-person-code B`（传入字段时须同时传入对应的 `--expect-…`，空串表示当前为空），可加 `--dry-run`、`--idempotency-key`；Python 客户端 `voucher_head_fix(call, HeadFix(kind, fields, expect), idempotency_key=None)`。

## 关闭与打开 {#close}

关闭或打开蓝字发货单，整单或按行（`line_ids` 为 `DispatchLists.iDLsID`）。

```op
POST vouchers/close
type: dispatch
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000123,
 "action": "close", "line_ids": [1000456]}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000123, "action": "close",
 "closed": false, "closed_by": "", "closed_at": "", "lines": [{"line_id": 1000456, "closed": true}]}
```

- 只收蓝字非期初发货单（`bReturnFlag=0`、`cVouchType=05`、`bFirst=0`）；关闭要求已审核（409「单据未审核」）；整单打开要求表头已关闭。
- 功能权限：`SA03020105`（关闭）、`SA03020106`（打开）。支持 `dry_run` 与组合写入；通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

**读取**

读取另查扩展表 `DispatchList_extradefine`（表头）、`DispatchLists_extradefine`（表体，按 `iDLsID`），将其中的列（小写）并入 `head` 和对应的 `lines` 行；U8 已返回非空同名值的不覆盖。「落库核对字段」里的主表列（表头 `caddcode`、`cdefine1`–`cdefine16`）按库里实有的列另查，补进组件没带或为空的键。

**新增**

`VoucherCO_Sa` VT 9、卡片 01 的 `GetDefaultVoucherDom` 模板，表体不写 `isosid`，`Save(…, 0)`。新增另锁 `new:dispatch`（与退货单、先开票发票复核生成的发货单共用编号）。

**关闭与打开**

走 `OrderClose`，单据类型 9。

**修正历史发货单表头**

受控 SQL，不走单据修改。

- 写入顺序：`DispatchList` 按 `DLID` 更新（行上 `UPDLOCK, ROWLOCK`）；下游 `rdrecord32`（销售出库单）、`SaleBillVouch`（销售发票）。
- 改业务员时另更新发票自身的 `Ar_Detail` 行：`cVouchType` 等于发票的 `cVouchType`、`cVouchID` 等于发票号（`cSBVCode`）、`cPerson` 等于旧值（含发票行本身和 `9M`、`9N`、`BZ`、`9J` 等调整行）。
- 收货地址存在性检查带 `UPDLOCK, HOLDLOCK`，校验到写入之间地址不会被删。
- 从不写 `cShipAddress`、`SO_SOMain`、各 `…History` 表、`GL_accvouch`、`Ar_Sum`、`Ap_CloseBill*`。

业务员有效期按发货单日期判断：`dPInValidDate` 为空或不早于单据日期；不看 `dPValidDate`（U8 不按它限制单据，历史单据常早于后补的有效期起），两列为空按有效。

见 [U8 行为说明](../../u8-notes.md)「已审核发货单的表头修正」。

**修改（补充）**

表头扩展自定义项写入 `DispatchList_extradefine`（按 `DLID`，有行改、没有行插入）并回读。

</details>
