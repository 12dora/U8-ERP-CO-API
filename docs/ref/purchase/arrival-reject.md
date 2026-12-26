---
title: 到货拒收单
summary: 到货时拒收部分数量的红字到货单，只能参照蓝字到货单生成。
types: arrival_reject
---

到货拒收单（`arrival_reject`）是 `iBillType=2` 的红字到货单，与[到货单](arrival.md)、[采购退货单](purchase-return.md)同表，类型分开。用 `arrival_reject` 读到另外两类单据时 400 `bad_request`，`detail.reason` 为 `type_mismatch`，`detail.type` 是它实际所属的类型；列表、搜索、附件同此条件。

拒收单只能参照已审核的蓝字到货单生成，不能无来源新增，没有关闭、打开。请求里数量填正数，接口写成负数；修改用的行主键 `line_id` 是 `Autoid`。

U8 按拒收数量回写原到货行的累计拒收数量 `fRefuseQuantity`，参照到货单入库时可入库数量随之减少。原到货单有拒收数量后不能弃审、修改、删除。

## 读取 {#load}

按主键读取到货拒收单的表头、表体和审核状态。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: arrival_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival_reject", "id": 1000126}
```

```json 响应
{"ok": true, "type": "arrival_reject", "id": 1000126, "code": "0000000126",
 "head": {"cvencode": "V900001", "cdepcode": "D901", "ddate": "2026-01-17", "ibilltype": "2"},
 "lines": [{"autoid": "1000791", "cinvcode": "I0001", "iquantity": "-2", "icorid": "1000789"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出到货拒收单表头。

```op
POST vouchers/list
type: arrival_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival_reject", "filter": {"ven_code": "V900001"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "arrival_reject",
 "items": [{"id": 1000126, "code": "0000000126", "doc_date": "2026-01-17", "ven_code": "V900001",
            "verified": false, "red": true}],
 "next": null, "watermark": "10597060"}
```

- 只列 `iBillType=2` 的到货单，`red` 取 `bNegative`，附加列同到货单。过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 参照生单（来源：到货单） {#generate}

参照已审核的蓝字到货单，生成一张未审核的到货拒收单。

```op
POST vouchers/generate
type: arrival_reject
```

<!-- params -->

<!-- fields generate arrival -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival_reject", "source_type": "arrival", "id": 1000124,
 "lines": [{"source_line_id": 1000789, "quantity": 2}]}
```

```json 响应
{"ok": true, "type": "arrival_reject", "id": 1000126, "code": "0000000126", "source_type": "arrival", "source_id": 1000124,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- `source_type` 只能是 `arrival`（缺省）。
- `lines` 行数上限随桥 `maxLines`（缺省 500），收 `source_line_id`（原到货行 `Autoid`）、正数 `quantity`，可选正数件数 `inum`。
- 表头同采购退货单：`cWhCode` 缺省原到货行仓库，`cDepCode` 缺省原到货单部门。
- 来源须是已审核、未关闭的蓝字普通采购到货单，否则 409 `state_mismatch`。
- 可拒收数量 = 到货数量 − 已拒收 − 已退货 − 已入库（合格、不合格），超过时 409「超过可拒收数量」（拒收单按 6 位小数核对，不按账套小数位舍入）。
- 计量单位、件数和自由项取自到货行，规则同[到货单](arrival.md#generate)。多张到货单用 `sources` 代替 `id` 和 `lines`：各张须同供应商、币种、汇率、业务类型，表头取第一张，格式见[多张来源](../../guide/vouchers.md#generate-sources)。
- 按除法折算的外币来源返回 409；已发布审批流时 409。
- 保存后核对原到货行 `fRefuseQuantity`、件数 `fRefuseNum` 和订单行 `fPoRefuseQuantity`、`fPoRefuseNum` 已加上本次的数，订单行累计到货 `iArrQTY`、`iArrNum` 已减去本次的数（按 6 位小数；固定换算存货的 `fRefuseNum` 是累计拒收数量除以换算率），不符回滚并 409 `u8_rejected`；删除拒收单时回退。
- 通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 修改 {#update}

修改未审核的到货拒收单，只能缩减：不能新增行，数量只能减少。

```op
POST vouchers/update
type: arrival_reject
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival_reject", "id": 1000126,
 "lines": [{"op": "update", "line_id": 1000791, "iquantity": 1}]}
```

```json 响应
{"ok": true, "type": "arrival_reject", "id": 1000126, "code": "0000000126",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 数量按绝对值比较，请求写正数，接口写负数。改数量后核对原到货行 `fRefuseQuantity`、订单行 `fPoRefuseQuantity` 随之减少，订单行 `iArrQTY` 随之增加，不符回滚并 409 `u8_rejected`。
- 生单来的单据共同的修改规则见[生单来的单据](../../guide/vouchers.md#update-sourced)。

## 删除 {#delete}

删除一张未审核的到货拒收单。

```op
POST vouchers/delete
type: arrival_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival_reject", "id": 1000126}
```

```json 响应
{"ok": true, "type": "arrival_reject", "id": 1000126, "deleted": true}
```

- U8 删除时回退原到货行、订单行的累计拒收数量和订单行的累计到货数量；接口在同一事务里核对，未回退则回滚并 409 `u8_rejected`。

## 审核与弃审 {#verify}

审核或弃审到货拒收单。

```op
POST vouchers/verify
type: arrival_reject
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival_reject", "id": 1000126, "action": "verify"}
```

```json 响应
{"ok": true, "type": "arrival_reject", "id": 1000126, "action": "verify",
 "verified_by": "op001", "verified_at": "2026-01-17 09:00:00"}
```

- `id` 不是到货拒收单（`iBillType` 不为 2）400「不是到货拒收单」。
- 审核、弃审不改原到货行的累计拒收数量。成功判定和回读见[审核](../../guide/vouchers.md#verify)。

<details markdown="1"><summary>U8 实现</summary>

- 表同到货单（`PU_ArrivalVouch` / `PU_ArrivalVouchs`），登录子系统 `PU`，组件 `VoucherCO_PU`，单据模板 VT 2、卡片 26、`iVTid` 取卡片缺省模板（出厂 `8169`）。生单、修改、删除、审核都用红字 `Init`：`bPositive=false`、`sBillType="2"`（采购退货单是 `"1"`）。审核、弃审与到货单是同一组方法（`ConfirmArr` / `CancelconfirmArr`）。
- 参照生单：表头 `iBillType=2`、`bNegative=1`；新行 `iCorId` 是原行 `Autoid`，`corufts` 是原到货单表头的 `ufts`，原行挂订单时带 `iPOsID`、`cordercode`。单价取原到货行，数量、金额为负。
- 生单回写核对：原到货行 `fRefuseQuantity`、订单行 `fPoRefuseQuantity` 加本次数量，订单行 `iArrQTY` 减本次数量；订单行的件数 `iArrNum`、`fPoRefuseNum` 只把前后值记进审计。
- 原到货单有拒收数量（`fRefuseQuantity`）时，到货单弃审、修改、删除被拒（同已报检、已入库、已退货）。
- 锁键：与到货单、采购退货单共用编号，持 `new:arrival`、`new:purchase_return`。

</details>
