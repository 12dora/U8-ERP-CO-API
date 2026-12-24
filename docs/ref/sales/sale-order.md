---
title: 销售订单
summary: 客户订货，生成发货单的来源。
types: sale_order
---

销售订单（`sale_order`）记录客户订货，由[发货单](dispatch.md)参照生成；可参照已审核的[销售报价单](sale-quote.md)生成，见[参照生单](#generate-quote)。新增后为未审核，审核后才能生单；已审核的订单用[变更](#change)修改。

行主键 `line_id` 是 `SO_SODetails.iSOsID`，订单主键是 `SO_SOMain.ID`。读取按操作员的数据权限（客户、部门、业务员、销售类型）过滤。新增、修改、删除、审核、关闭的通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取销售订单的表头、表体和审核状态。

```op
POST vouchers/load
type: sale_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123",
 "head": {"ccuscode": "C900001", "cdepcode": "D901", "ddate": "2026-01-15", "clocker": ""},
 "lines": [{"isosid": "1000456", "cinvcode": "I0001", "iquantity": "10", "cbdefine5": "示例"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。
- 表头 `clocker` 是锁定人，见[锁定](#lock)。
- 表头、表体另带扩展自定义项列（小写，表头 `chdefineN`、表体 `cbdefineN`）；账套没有扩展表时不加。预演的 `docs` 同。

## 列表 {#list}

按条件分页列出销售订单表头。

```op
POST vouchers/list
type: sale_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order",
 "filter": {"cus_code": "C900001", "verified": true}, "limit": 100}
```

```json 响应
{"ok": true, "type": "sale_order",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "cus_code": "C900001",
            "dep_code": "D901", "verified": true, "closed": false, "locker": null}],
 "next": null, "watermark": "1234567"}
```

- 附加列 `locker`：锁定人姓名，未锁定时为 null 或空串。
- 过滤、增量和续读见[列表](../../guide/vouchers.md#list)；按编号、日期、存货、表头自定义项查找用[查询](../../guide/vouchers.md#search)。

## 新增 {#create}

新增一张未审核的销售订单。

```op
POST vouchers/create
type: sale_order
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order",
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxunitprice": 113, "cwhcode": "W01"}]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 金额、税额由接口按单价计算，不必传，见[金额与计量](../../guide/vouchers.md#amounts)；制单人是登录操作员姓名。
- 表体扩展自定义项 `cbdefine1`–`cbdefine99` 也可写，列须在账套里存在，规则见[扩展自定义项与落库核对](../../guide/vouchers.md#extra-defines)。
- 订单表没有送货地址文本列，不收 `cshipaddress`（400「不能设置字段 cshipaddress」）；`caddcode` 只写收货地址编码，不带出地址文本。送货地址文本写在发货单、销售发票上。
- 缺省和字段校验见下，计量组校验见[计量校验](#measure)。

### 缺省值 {#create-defaults}

| 项 | 规则 |
| --- | --- |
| 币种、汇率 | 不带币种或填本位币时写本位币、汇率 1，另给的汇率必须是 1（400 `head.iexchrate`）；外币必须给大于 0 的汇率（汇率空时 U8 报「汇率不可以小于等于0」） |
| 表体预完工日期 | 缺省依次取行上的预发货、表头预完工、表头预发货、单据日期 |
| 表体预发货日期 | U8 模板必输。缺省取表头预发货日期（早于本行预完工时取预完工，U8 要求预完工不晚于预发货），没有时取本行预完工日期，再取单据日期 |
| 多计量单位存货 | 接口按存货档案补计量单位组、单位、换算率和件数 |

### 字段校验 {#create-fields}

下列字段新增和修改时都在保存前校验、保存后回读核对，通用规则见[扩展自定义项与落库核对](../../guide/vouchers.md#extra-defines)。

| 位置 | 字段 | 规则 |
| --- | --- | --- |
| 表头 | `cgatheringplan` 收付款协议 | 只交给 U8 组件。须在收付款协议档案，已停用（停用日期不晚于登录日期）400「收付款协议已停用：X」 |
| 表头 | `caddcode` 收货地址编码 | 须是表头客户在客户收货地址里的编码；修改时客户取请求的 `ccuscode`，没给取订单客户；新增没给 `ccuscode` 400 |
| 表头 | `cdefine1`–`cdefine16` | 纯标注：模板有则交给组件，没有则接口保存后补写 |
| 表体 | `cunitid`、`inum` | 只交给 U8 组件。`cunitid` 须在计量单位档案且属于该行存货的计量单位组；单计量存货（`iGroupType=0`）不能设置 `cunitid`、`inum` |
| 表体 | `cwhcode` 预发货仓库 | 纯标注；须在仓库档案 |
| 表体 | `cbdefine1`–`cbdefine99` | 扩展自定义项，接口保存后写入扩展表，不进 U8 组件 |

### 计量校验 {#measure}

数量 `iquantity`、件数 `inum`、换算率 `iinvexchrate`、计量单位 `cunitid` 的校验和重算：

- 新增订单的每一行、修改的 `op=add` 行，以及 `op=update` 行带了 `iquantity`、`inum`、`iinvexchrate`、`cunitid`、`cgroupcode`、`igrouptype`、`ccomunitcode` 或 `cinvcode` 之一的，都先经 U8 单行重算再保存。换单位而没给换算率时，按单位档案重填换算率、按数量重算件数。给了数量就按数量算，只给件数才按件数算。
- 同时给了数量、件数、换算率，而 |数量 − 件数 × 换算率| 大于数量小数位半个单位时，保存前 400「数量 100 不等于件数 7 × 换算率 10」（`field` 为 `lines.N`）。
- 保存后、提交前逐行核对，不符回滚 409 `u8_rejected`「U8 保存后 lines.0 的计量不一致：…」。请求给了的数量、件数、换算率必须原样落库（例如固定换算率 10 时同时送 `iquantity:100`、`inum:7`，U8 按数量算出件数 10，409「件数请求 7，保存 10」，不会悄悄改掉）。
- 有换算的存货，单位须属于存货的计量单位组、换算率大于 0；固定换算（`iGroupType=1`）时换算率等于单位档案的换算率。
- 固定和浮动（2）换算都要 数量 = 件数 × 换算率。请求明确给了其中两个或三个时，容差只取数量小数位数的半个单位。
- 只给了其中一个、由组件算出另一个时，把算出值按被算字段自己的小数位四舍五入（远离零）后须与落库值相等，不容差。

## 修改 {#update}

修改未审核销售订单的表头和表体，行可新增、修改、删除。

```op
POST vouchers/update
type: sale_order
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123,
 "head": {"cmemo": "示例备注"},
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 12}]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 只改未审核、未关闭、没有下游的订单，否则 409 `state_mismatch`；在审批中 409 `workflow_enabled`；被其他操作员锁定 409 `state_mismatch`「单据已被 X 锁定」。已审核的订单用[变更](#change)。
- 字段名单同新增，字段校验和计量校验同新增；只核对请求里列出的字段，编码类字段送空串表示清空。
- 行操作规则见[行操作](../../guide/vouchers.md#lines)。

## 删除 {#delete}

删除一张未审核的销售订单。

```op
POST vouchers/delete
type: sale_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "deleted": true}
```

- 只删未审核、没有下游单据的订单，否则 409 `state_mismatch`；被其他操作员锁定 409 `state_mismatch`。

## 审核与弃审 {#verify}

审核或弃审销售订单。

```op
POST vouchers/verify
type: sale_order
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- 已处于目标状态 409 `state_mismatch`；订单被其他操作员锁定时审核、弃审也是 409 `state_mismatch`（见[锁定](#lock)）。成功判定和回读见[审核](../../guide/vouchers.md#verify)。
- 另有专用路由，见[专用审核路由](#verify-route)。

## 专用审核路由 {#verify-route}

按订单主键审核或弃审，响应字段更少，并先检查 U8 审批流。

```op
POST sale-orders/verify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "acc": "801", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- `id` 是 `SO_SOMain.ID`，`action` 是 `verify` 或 `unverify`。不支持预演，需要预演请用 `vouchers/verify`。
- `verified_by` 取审核人 `cVerifier`，`verified_at` 优先取审核系统时间 `dverifysystime`，否则取审核日期 `dverifydate`。
- 审批流：U8 审批流表里没有该单据，或审批流表不可用，409 `workflow_unknown`（查不到不当成「没有启用」）；单据已发布审批流或自己的 `iswfcontrolled` 为真，409 `workflow_enabled`。

## 关闭与打开 {#close}

关闭或打开销售订单，整单或按行。关闭后不能再参照生单。

```op
POST vouchers/close
type: sale_order
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123, "action": "close", "line_ids": [1000456]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "action": "close", "closed": false, "closed_by": "", "closed_at": "",
 "lines": [{"line_id": 1000456, "closed": true}]}
```

- 未审核的订单也可关闭（组件实测 U8 `OrderClose` 允许）；审批流在途的订单关闭 / 打开均返回 409 `workflow_enabled`。已关闭再关 409「单据已关闭」，整单打开要求表头已关闭（组件实测表头未关闭但部分行关闭时 `OrderClose` 拒绝「当前单据没有关闭!」），未关闭就打开 409「单据未关闭」，按行同理。
- `line_ids` 是订单行 `iSOsID`；省略表示整单。通用规则见[关闭与打开](../../guide/vouchers.md#close)。
- 关闭、打开和参照生单不查锁定。

## 参照生单（来源：销售报价单） {#generate-quote}

参照已审核的销售报价单生成一张未审核的销售订单。

```op
POST vouchers/generate
type: sale_order
```

<!-- fields generate sale_quote -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "source_type": "sale_quote", "id": 1000003,
 "head": {"ddate": "2026-01-20", "cdepcode": "D901"},
 "lines": [{"source_line_id": 1000003, "quantity": 2, "dpredate": "2026-01-25"}]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000124, "code": "0000000124", "source_type": "sale_quote", "source_id": 1000003,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 报价单须已审核、未关闭（409 `state_mismatch`「销售报价单未审核」「销售报价单已关闭」）。`source_line_id` 是报价单行 `AutoID`（取自报价单的[读取](sale-quote.md#load)响应），须属于该报价单（400）。
- 可订货数量 = 报价单行数量 − 累计订货数量 `fdhquantity`，超过 409 `state_mismatch`「超过可订货数量（lines.N 还可订 M）」。省略 `lines`（`source_type` 也可省，缺省即报价单）按各行可订货数量整单生成，没有可订货的行 409「销售报价单没有可订货的行」，超过桥 `maxLines`（缺省 500）行 409「销售报价单可订货的行超过 <maxLines> 行，请用 lines 分次生成」。
- 表头、行照报价单（客户、销售类型、部门、业务员、币种、汇率、存货、单价、税率），请求可另给 `cdepcode`、`cpersoncode`；报价单没有部门时须给 `cdepcode`，否则 409 `u8_rejected`「订单[…]部门不能为空.」。金额按本次数量由接口调用 U8 重算。
- 预发货日期 `dpredate` 缺省依次取表头 `dpredatebt`、单据日期；预完工日期 `dpremodate` 缺省依次取行上 `dpredate`、表头 `dpremodatebt`、预发货日期，且不晚于预发货日期。
- 订单行挂报价单行，U8 回写报价单行的累计订货数量，删除订单时退回；有订单参照的报价单不能修改、删除、弃审（409）。通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 变更已审核订单 {#change}

变更已审核的销售订单，保存后订单仍为已审核，表头写变更人。

```op
POST vouchers/change
type: sale_order
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 12}]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123",
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15"}, "lines": 1}
```

- 请求、字段名单和新增行规则同[修改](#update)；不收 `reason`（填写 400）。通用规则和拒绝条件见[变更](../../guide/vouchers.md#change)。
- 数量低于已发货数量由 U8 拒绝，409 `u8_rejected`（U8 原文）。不查下游单据。
- 订单被其他操作员锁定、整单关闭或要改的行已关闭，409 `state_mismatch`；改汇率（`iexchrate`、`cexch_name`，会重算全部明细）而订单有已关闭明细 409「单据存在已关闭明细，不能变更汇率」。
- 功能权限：销售订单变更 `SA03010105`；写入策略的操作名 `change`，规则键 `write:voucher:sale_order:change`，要单独放行。
- 命令行 `voucher-change --type sale_order --id N --file change.json`，Python 客户端 `voucher_change(call, VoucherChange(kind, head, lines), idempotency_key=None)`；可加 `--dry-run`、`--idempotency-key`。

## 锁定与解锁 {#lock}

锁定或解锁销售订单，整单锁定，不按行。

```op
POST vouchers/lock
type: sale_order
action: lock, unlock
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123, "action": "lock"}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "action": "lock", "locked": true, "locker": "示例操作员"}
```

- 锁定人写在表头 `cLocker`，值是操作员姓名（不是编码）；读取的表头里为 `clocker`，列表附加列为 `locker`。
- 只有锁定人本人能解锁。本人已锁定再锁定不调用 U8，200 并带 `already: true`（锁定 504 后可直接重试）。
- 拒绝：订单不存在 404；缺功能权限 403（销售订单锁定 `SA03010108`、解锁 `SA03010109`），客户、部门、业务员、销售类型不在数据权限内 403；已审核的订单不能锁定，409 `state_mismatch`；他人已锁定 409「单据已被 X 锁定」；未锁定就解锁 409「单据未锁定」；他人解锁 409「单据由 X 锁定」。U8 拒绝 409 `u8_rejected`；提交后回读失败或状态不符 504 `outcome_unknown`，先[读取](#load)核对。
- 订单被其他操作员锁定时，订单的修改、删除、审核和弃审（`vouchers/update`、`vouchers/delete`、`vouchers/verify`、`sale-orders/verify`）409 `state_mismatch`「单据已被 X 锁定」；锁定人本人不受影响。
- 采购订单不支持锁定（400），其他类型 400「该单据类型不支持锁定」。

## 回写表头自定义项 {#so-defines}

给已审核、已有下游的销售订单回写表头文本自定义项 `cDefine1`–`cDefine16`，可连带下游单据。

```op
POST vouchers/so_defines
type: sale_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123,
 "fields": {"cdefine1": "DEMO-001", "cdefine3": "DEMO-002"},
 "expect": {"cdefine1": null, "cdefine3": "N/A"},
 "empty_values": ["N/A"], "cascade": true}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123", "changed": true,
 "current": {"cdefine1": "DEMO-001", "cdefine3": "DEMO-002"},
 "ufts": "0x00000000000A1B2C",
 "cascade": [
  {"type": "dispatch", "id": 1000321, "code": "0000000321", "result": "updated", "before": {"cdefine1": null, "cdefine3": null}},
  {"type": "sale_invoice", "id": 1000421, "code": "0000000421", "result": "skipped", "reason": "mixed_sources", "before": {"cdefine1": "DEMO-009", "cdefine3": null}}]}
```

U8 不让改已审核、已有下游单据的订单；本路由只改所请求的描述列，不改金额、数量、日期、部门、业务员、审核人、关闭状态。列的含义、哪些值算「空」、是否连带下游都由调用方决定，接口不作假设。未指定 `cascade` 时不动发货单、销售出库单和销售发票。

参数规则：

| 参数 | 说明 |
| --- | --- |
| `fields` | 1 到 16 项，键 `cdefine1` 到 `cdefine16`，不分大小写，规整后不重复；值是非空字符串，首尾不能有空白，不含控制字符，不能等于 `empty_values` 的任一项（去首尾空白、区分大小写）。长度不能超过 U8 自定义项档案里该项的长度和列宽，超过 400 `bad_request`（API 只收最长 120 个字符）。本路由只写入，不清空 |
| `expect` | 必填，键集合必须与 `fields` 完全一致；值是调用方看到的当前原值，字符串或 `null`。`null`、空串、空白和 `empty_values` 的任一项都表示当前为空，彼此等价；其余去首尾空白后区分大小写比较。与订单当前值不符 409 `state_mismatch`，`error.detail.current` 是当前原值 |
| `empty_values` | 可选，0 到 8 项字符串，每项去首尾空白后 1 到 20 个字符，缺省 `[]`。除 `NULL`、空白外，这些词也按「空」处理 |
| `cascade` | 可选布尔，缺省 `false`；`true` 时连带更新下游单据 |
| `cascade_mode` | 可选，仅在 `cascade: true` 时允许传入（否则 400 `bad_request`，`field` 为 `cascade_mode`）。取值 `best_effort`（缺省，无法更新的下游跳过）或 `all_or_nothing`（全量一致：任一下游将被跳过或任一下游请求列的值既不等于 `expect` 也不等于目标值时整笔回滚，什么都不写） |
| `cascade_snapshot` | 可选，仅在 `cascade_mode: "all_or_nothing"` 时允许传入（否则 400 `bad_request`，`field` 为 `cascade_snapshot`），须为上次 `dry_run` 返回的 64 位小写十六进制 SHA-256 摘要。同一事务加锁后核对不符则整笔回滚并返回 409 `cascade_changed`（`detail` 带 `expected` / `current`） |
| `related_versions` | 可选（不能为 `null`），仅在 `cascade_mode: "all_or_nothing"` 时允许传入（否则 400 `bad_request`，`field` 为 `related_versions`）。由调用方按需传入的非空 JSON 对象，1 到 50 项：键为正 32 位十进制销售订单主键字符串（无前导 `0`，不能是当前目标订单），值为 1 到 20 位无符号十进制 `ufts` 字符串；省略保持既有行为。核对时任一关联订单不存在或 `ufts` 不符均返回 409 `cascade_changed`（`dry_run` 与正式写入一致），绝不修改关联订单 |
| `dry_run` | `true` 时跑完全部检查（含锁定、`expect`、长度、`cascade`、`cascade_mode: "all_or_nothing"` 的逐张判断与可选 `related_versions` 核对，不符时返回相同的 409）后不写库；`all_or_nothing` 预演通过时在顶层另返 `cascade_snapshot`；不能同时带 `Idempotency-Key` |

判定顺序（同一事务，行锁）：

1. 订单不存在 404 `not_found`；没有功能权限或数据权限 403 `no_permission`；被别的用户锁定 409 `state_mismatch`（`detail.reason` 为 `locked`，`detail.locker` 是锁定人）。
2. 所请求的列须是订单表上的文本列，值不超过自定义项档案的最大长度和列宽，否则 400 `bad_request`，`field` 为 `fields.cdefineN`。
3. `expect` 与当前值比较，不符 409 `state_mismatch`。
4. 所请求的列当前都已等于目标值：成功返回 `changed: false`，不写订单；`cascade` 照常执行。
5. 否则只写有差异的列，并盖修改人、修改日期、修改时间。写入带行版本（`ufts`）乐观锁，写后在同一事务内回读：与请求不符且行版本未变回滚并 409，行版本已变 504 `outcome_unknown`（先[读取](#load)核对）；写入期间行被别人改了 409 `state_mismatch`，没有 `detail`。

`cascade: true` 时，订单写完后在同一事务里处理它的下游：发货单与退货单（`dispatch`）、销售出库单（`sale_out`）、销售发票（`sale_invoice`）。逐张读表头，收集它的全部来源订单（一张单据可以合并几张订单），对每张单据：

| 结果 | 条件 |
| --- | --- |
| `unchanged` | 所请求的列都已是目标值，不写 |
| `skipped`，`reason: "mixed_sources"` | 任一来源订单（本单按写后值）在所请求的任一列上与目标值不同，或有明细找不到来源订单 |
| `skipped`，`reason: "locked"` | 表头有锁定人列且被别的操作员锁定（这三张表在 U8 里一般没有该列，此时不适用） |
| `updated` | 其余情况：按行版本更新所请求的列，写后回读 |

- `cascade_mode: "all_or_nothing"` 在同一个 U8 事务与同一套行锁下执行全量一致性检查，全通过才一起写订单和全部下游并提交：
  1. 若任一下游单据结论为 `skipped`（`mixed_sources` 或 `locked`），整笔回滚、什么都不写，返回 409 `cascade_incomplete`，`detail.blocked` 列出每张阻塞单据 `{type, id, code, reason}`。
  2. 对每张将更新（`updated`）的下游单据，逐列检查 `fields` 中请求的每一列：当前值须等于订单的 `expect`（按相同的空值与 `empty_values` 口径）或已等于目标值；出现其他值则整笔回滚、什么都不写，返回 409 `cascade_mismatch`，`detail.mismatches` 列出不符项 `{type, id, code, column, current, expected}`（最多 20 条，超出时另带 `mismatches_total`）。检查仅针对本次 `fields` 中的列；已是目标值的单据保持 `unchanged`。
  3. 全部通过后订单与全部下游一起写入并提交，响应与 `best_effort` 同形（`cascade` 项只含 `updated` / `unchanged`）。预演（`dry_run: true`）执行相同检查并返回相同的 409，不写库；通过时顶层另返回 `cascade_snapshot`（64 位小写十六进制 SHA-256 摘要，由已加锁订单的 `id` / `code` / `ufts` 与按 `(type, id, code, ufts)` 排序的全部已加锁下游单据规范序列化算得；表头有 `ufts` 时与请求列无关，缺失 `ufts` 时补入请求各列原值）。正式写入可按需把该摘要传回 `cascade_snapshot`：同一事务加锁后若期间新增 / 删改下游单据或行版本变化导致摘要不符，整笔回滚、什么都不写并返回 409 `cascade_changed`（`detail` 带 `expected` 与 `current`），不传则照常跳过快照核对。调用方还可按需传入 `related_versions`（仅 `all_or_nothing` 允许，最多 50 张其他销售订单的 `id -> ufts`）：若任一关联订单缺失或 `ufts` 不符，同样整笔回滚并返回 409 `cascade_changed`（`dry_run` 与正式写入一致），绝不修改关联订单，省略时保持既有行为。`best_effort` 不返回也不接受 `cascade_snapshot` 与 `related_versions`。幂等键同样绑定包含 `cascade_mode`、`cascade_snapshot` 与 `related_versions` 在内的完整请求体。
- 下游只改所请求的列，不写修改人、审核人等其他列，不碰表体、金额、数量、日期、状态、变更历史表和总账。
- 下游单据上缺少所请求的列、列不是文本类型，或列宽放不下将收到的值时，400 `bad_request`（消息带单号），在任何写入之前（预演同样）。下游合计超过 200 张、一张单据超过 5000 行表体或 200 张不同来源订单时 409 `too_many_downstream`，什么都不写。
- 响应：`changed` 为 true 表示订单表头改了；`current` 是写后（`changed: false` 时是当前）所请求各列的原值，空为 `null`；`ufts` 是订单行版本；`cascade` 只在请求了 `cascade` 时出现，`before` 是该单据写前所请求各列的原值。预演响应与正式响应同形（同样带 `changed`、`current`、`ufts` 及可选 `cascade`），另带 `dry_run: true` 和 `mode: "validate"`。
- 写入策略的操作名 `so_defines`，要单独放行（放行 `update` 不连带），例如 `{"type":"sale_order","ops":["so_defines"]}`；功能权限为销售订单卡片的修改、变更按钮，数据权限按客户、部门、业务员、销售类型。只读账套须配只读例外 `{"type":"vouchers","op":"so_defines"}`（或 `open` 写 `vouchers/so_defines:sale_order`），见[只读账套](../../guide/writes.md#read-only)。建议带 `Idempotency-Key`：同一个键重试原样拿到第一次的结果。
- 命令行见[命令行](../../guide/cli.md)的 `voucher-so-defines`（每个 `--set` 键都要有对应的 `--expect`，`--expect key=` 表示当前为空；`--cascade` 可配 `--cascade-mode all_or_nothing` 及可选 `--cascade-snapshot <SHA256>`）；Python 客户端用 `voucher_so_defines(...)`。

<details markdown="1"><summary>U8 实现</summary>

**读取**

读取另查扩展表 `SO_SOMain_extradefine`、`SO_SODetails_extradefine`，把其中的列（小写）并进 `head` 和对应的 `lines` 行（按 `iSOsID`）；U8 已返回非空同名值的不覆盖。「落库核对字段」里的主表列（表头 `cgatheringplan`、`caddcode`、`cdefine1`–`cdefine16`，表体 `cunitid`、`inum`、`cwhcode`）按库里实有的列另查，补进组件没带或为空的键，只并进 U8 已返回的行。

**计量校验**

- 表头 `SO_SOMain`、表体 `SO_SODetails`，新单主键取 `Save` 给出的值。订单行的关闭人和累计数量（`cscloser`、`ifhquantity`、`ikpquantity`、`foutquantity`）由 U8 回写，请求不能填。
- 落库核对字段的写入：`cgatheringplan`、`cunitid`、`inum` 参与 U8 的收付款计划、数量和金额计算，只能由组件保存；纯标注列（`caddcode`、`cdefine1`–`cdefine16`、`cwhcode`）不进 DOM，由接口在 `Save` 之后、提交之前在同一事务里写入（日期列按列的实际类型显式转换，只收 `yyyy-MM-dd`）；表体扩展自定义项写入 `SO_SODetails_extradefine`。见 [U8 行为说明](../../u8-notes.md)「扩展自定义项表与「落库字段」核对」。
- 日期列超出列类型范围（`datetime` 早于 1753-01-01，`smalldatetime` 在 1900-01-01 至 2079-06-06 之外）保存前 400。

**专用审核路由**

审批流检查：`AuditBizObjects` 里没有该表的行，或审批流表不可用，是 `workflow_unknown`；有行并且 `Table_WorkFlowRelease` 里该业务对象有 `Status = 0`、事件为 `<对象ID>.Submit` 的发布，或单据自己的 `iswfcontrolled` 为真，是 `workflow_enabled`。

**锁定与解锁**

走 `VoucherCO_Sa.LockVouch`，在接口的事务里；提交前在同一连接上核对 `cLocker` 已到目标状态，否则 409 `u8_rejected`「U8 没有锁定单据」「U8 没有解锁单据」。姓名按 U8 写入 `cLocker` 的方式比较：两边去空格，操作员姓名截到列宽 20 个字符。响应的 `locked` 是回读的 `cLocker` 是否非空，`locker` 是锁定人姓名，解锁后为空串。

**回写表头自定义项**

受控 SQL，不走单据修改；写入带 `UPDLOCK, ROWLOCK`。下游来源解析（逐行）：链接值 0 当缺省；发货单、退货单行看 `iSOsID`；出库单行经 `iDLsID` 找发货单行再看它的 `iSOsID`；发票行的直接 `iSOsID` 与经 `iDLsID` 的发货单行各自解析，两条都有而指向不同订单算冲突；两条都没有时（红冲蓝字发票）经 `iSBVID` 走一跳到蓝字发票行（不能是本行），蓝字行再按直接、发货单两条解析，不再往下跳。链接给了却找不到行（悬空）、冲突、没有任何链接，这一行就没有来源，整张单据按 `mixed_sources` 跳过。只要有一行（经任一条链接）指向本订单，这张单据就会被找出来并列在 `cascade` 里。

并发：表体关联行及其找到的订单行在发现和收来源时加 `UPDLOCK, HOLDLOCK`，其他来源订单表头按 ID 升序加 `UPDLOCK`，下游表头按类型、主键加 `UPDLOCK`，都持有到提交；锁表头后重读表体，已不指向本订单的单据剔除，来源集合变了 409 `state_mismatch`。见 [U8 行为说明](../../u8-notes.md)「销售订单表头自定义项回写」。

**锁定与解锁（补充）**

采购订单锁定走 U8 采购组件的 `DoLock`，实测一律回「本张已经被修改,不能锁定.」，所以不开放。

**参照报价单生单**

销售 CO VT 12、卡片 17 的 `GetDefaultVoucherDom` 模板；表头抄 U8 参照视图 `sale_QuoToSOMain_T`，表体抄 `sale_QuoToSOMain_B`（视图带出 `cQuoCode`、`iquoid` = 报价单行 `AutoID`），数量写本次数量、件数按比例，`bsaleprice` 照抄来源行，单行 `BodyCheck` 按原单价重算金额；取号、保存、认新单同新增（`Save` 在接口事务里）。订单行写 `iQuoID`、`cQuoCode`，报价单行 `fdhquantity` 由 U8 在订单保存、删除时回写。功能权限：销售订单参照报价单 `SA03010124`。预演是 `rollback` 模式；预演生成、修改或删除这类订单时，响应 `docs` 带上游报价单（累计订货数量随之变化）。

**计量校验（补充）**

单行重算用 U8 组件的 `BodyCheck`。

</details>
