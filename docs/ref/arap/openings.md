---
title: 应收应付期初
summary: 应收、应付期初单据的新增、删除、审核与弃审。
---

对应 U8 应收款管理、应付款管理「期初余额」中期初单据的录入（菜单 `AR0306` / `AP0306`）。期初单据是应收单 `R0` / 应付单 `P0`，只有表头（没有表体行），单据日期为模块启用日期的前一天。

本接口默认关闭，见 [写入开关](../../guide/writes.md#enable-writes)。普通的 `vouchers/*` 路由照旧拒绝期初单据，期初记账见 [期初记账](../period/openings.md)。

## 期初单据 {#openings-arap}

新增、删除、审核、弃审一张应收或应付期初单据。

```op
POST openings/arap
action: create, delete, verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "side": "ar", "action": "create",
 "partner": "C900001", "amount": 1200.00, "account": "112201"}
```

```json 响应
{"ok": true, "type": "ar_bill", "id": 41, "code": "0000000041",
 "state": {"verified": false, "verifier": "", "verified_at": ""},
 "side": "ar", "opening": true, "start_date": "2026-01-01", "date": "2025-12-31"}
```

**字段**

| 字段 | 说明 |
| --- | --- |
| `side` | 必填。`ar` 应收、`ap` 应付，也决定登录子系统（`AR` / `AP`） |
| `action` | 必填。`create` 新增，`delete` 删除，`verify` 审核，`unverify` 弃审 |
| `id` | `delete`、`verify`、`unverify` 必填：期初单据主键（`Auto_ID`）。`create` 带了 400 |
| `partner` | `create` 必填：客户编码（`ar`）或供应商编码（`ap`），最长 20；启用日期前不能已停用 |
| `amount` | `create` 必填：原币金额，非 0、绝对值不超过 1000000000000、最多两位小数。负数表示反方向余额（应收为贷方，如预收；应付为借方，如预付）：同 U8 存为正数，借贷方向 `bd_c` 取反 |
| `account` | `create` 必填：科目编码，须为启用年度、末级、本系统受控（应收 / 应付）的科目 |
| `department`、`person` | 可选：部门编码（末级）、业务员编码 |
| `digest` | 可选：摘要，最长 120；省略为「期初应收」/「期初应付」 |
| `currency`、`exch_rate` | 可选：币种名称，省略为本位币。本位币的汇率只能省略或为 1；外币必须给汇率，本币金额为 `amount` 的绝对值乘汇率、四舍五入到两位 |

| 项 | 说明 |
| --- | --- |
| 限制 | `delete`、`verify`、`unverify` 只收 `id`，带了 `create` 的字段 400。 |
| 日期 | 没有日期字段：单据日期固定为启用日期前一天。 |
| 预演与幂等 | 预演（`dry_run`）为 `rollback` 模式，响应见 [预演](../../guide/writes.md#dry-run)，`action` 为 `opening_arap_<action>`。支持 [幂等键](../../guide/writes.md#idempotency)。 |
| 响应 | 响应同 [应收单与应付单](bills.md) 的新增、审核、删除，另带 `side` 和 `opening: true`；新增还带 `start_date`（启用日期）和 `date`（单据日期）。提交后回读不出是 504 `outcome_unknown`（已提交，先核对再重投）。 |
| 权限与检查 | 功能权限 `AR0306` / `AP0306`（账套主管放行），没有时 403 `no_permission`。数据检查（400）：币种、部门（末级）、业务员、往来单位、科目不存在或不合要求。 |
| 核对 | 期初余额用 [`reports/opening_balance`](../reports/gl.md)（`module=arap`）核对。 |

**状态闸门**（均为 409 `state_mismatch`，在请求连接的事务里检查）：

| 情形 | 消息 |
| --- | --- |
| 模块启用月份已结账，四种 `action` 都拒绝 | 「应收款管理启用的第一个月已经结账，不能修改期初单据」/「应付款管理…」 |
| 没有启用日期 | 「应收款管理未启用」/「应付款管理未启用」 |
| `delete`、`verify`、`unverify`：主键不存在 | 404 `not_found`「单据不存在」 |
| `delete`、`verify`、`unverify`：不是期初单据 | 「不是期初单据」 |
| `verify` 已审核 / `unverify` 未审核 / `delete` 已审核 | 「单据已审核」/「单据未审核」/「单据已审核」 |
| `unverify`、`delete`：已生成凭证、非手工录入、已核销 | 「单据已生成凭证，不能弃审 / 不能删除」；「只能处理手工录入的期初单据，…」；「单据已核销，…」 |
| `unverify`：存在本单审核行以外的往来明细；`delete`：存在任何往来明细 | 409 |

<details markdown="1"><summary>U8 实现</summary>

- 期初单据是 `Ap_Vouch` 中 `bStartFlag=1` 的行，`Ap_Vouchs` 无行；主键 `Ap_Vouch.Auto_ID`。
- 新增、审核、弃审、删除走与 `ar_bill` / `ap_bill` 相同的 U8 组件（UFAPBO）。
- 期初形态：U8 的期初单据在往来明细中是第 0 期，登记和审核日期为启用日前一天。接口在同一事务里审核成功后把本单的审核行改成这一形态，并把 `Ap_Vouch.dVerifyDate` 改为启用日前一天；弃审时先把本单审核行改回登录月，再由 U8 组件照常弃审。
- 新增保存后在同一事务里核对 `bStartFlag` 已写入，否则回滚 409。
- 启用月份结账标志：`GL_mend` 启用年度、启用月份的 `bflag_AR` / `bflag_AP` 为 1。
- 锁键与 `ar_bill` / `ap_bill` 相同（新增 `new:<类型>`，其余 `<类型>:<id>`），受全局写闸门约束。

</details>
