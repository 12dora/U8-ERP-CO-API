---
title: 固定资产报表
summary: 固定资产变动单和按卡片、期间展开的折旧。
---

本页两张报表读固定资产（FA）数据，只读。`fiscal_year` 指固定资产的业务年度，不是账套库年度 `year`：一个账套库里常有多个业务年度的固定资产数据。其他通用规则见 [报表通用参数](overview.md)。

卡片在某一天的状态用 `archives/get` 的 `fa_card`，见 [固定资产与设备](../archives/assets.md)。

两张报表的数据权限相同，见 [数据权限](#data-permission)。

## 固定资产变动单 {#fa_changes}

列出固定资产变动单（原值增加或减少、计提减值准备、部门转移、使用状况调整等），一张一行，按变动单号排序。

```op
POST reports/fa_changes
```

<!-- params -->

**输出**：`{"ok", "fiscal_year", "items", "next"}`。每项：

| 列 | 含义 |
| --- | --- |
| `code` | 变动单号 |
| `card_code`、`asset_name` | 卡片编号、资产名称（变动后版本的） |
| `opt_id`、`pre_opt_id` | 变动后、变动前的卡片版本号 |
| `change_type`、`change_name` | 变动单类型及名称 |
| `before_value`、`after_value` | 变动前后内容（文本） |
| `reason` | 变动原因（最多 1000 字） |
| `change_date`、`period` | 变动日期、变动期间 |
| `operator` | 经手人 |
| `currency`、`exchange_rate` | 币种、汇率 |
| `site_after`、`keeper_after` | 变动后的存放地点、保管人 |
| `effective` | 当期是否生效 |
| `gl_sign`、`gl_num` | 凭证类别字、凭证号；未制单为 `null` |
| `depts[]` | 部门明细：`dept_code`、`dept_name`、`before_value`、`after_value` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period": 3}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "items": [
  {"code": "0000000123", "card_code": "0000000001", "asset_name": "设备甲", "opt_id": 12, "pre_opt_id": 11,
   "change_type": 11, "change_name": "计提减值准备", "before_value": "0.00", "after_value": "500.00",
   "reason": "示例", "change_date": "2026-03-31", "period": 3, "operator": "op001", "currency": "人民币",
   "exchange_rate": 1, "site_after": null, "keeper_after": null, "effective": true, "gl_sign": null, "gl_num": null,
   "depts": [{"dept_code": "D901", "dept_name": "部门甲", "before_value": "0.00", "after_value": "500.00"}]}],
 "next": null}
```

- U8 每做一次变动，卡片新增一个版本；变动单记录变动前后的值和两个版本号（`opt_id` 是变动后版本）。
- `fiscal_year` 按变动日期的年份过滤，缺省登录年度。
- 没有固定资产的账套返回空列表。会计期间不按自然月划分的账套未在 U8 V18.0 上验证。

**权限**：功能权限 变动单查看 `FA1603`；数据权限见 [数据权限](#data-permission)。

## 固定资产折旧 {#fa_depreciation}

按卡片和期间列出已计提的折旧。

```op
POST reports/fa_depreciation
```

<!-- params -->

**输出**：`{"ok", "fiscal_year", "posted_periods", "items", "next"}`。`posted_periods` 是该年度已计提的期间（升序）。`items` 按卡片编号、期间排序：

| 列 | 含义 |
| --- | --- |
| `card_code` | 卡片编号 |
| `asset_num` | 资产编号 |
| `asset_name` | 资产名称（卡片最新版本的） |
| `period`、`depr_date` | 期间、折旧日期 |
| `amount` | 当月折旧 |
| `accumulated` | 当月末累计折旧，与 `fa_card` 同期的 `accumulated_depreciation` 同源 |
| `rate` | 月折旧率，六位小数 |
| `month_value` | 月初原值 |
| `depr_months`、`used_months` | 月末已计提月份、已使用月份 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period": 3, "nonzero": true}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "posted_periods": [1, 2, 3], "items": [
  {"card_code": "0000000001", "asset_num": "A0001", "asset_name": "设备甲", "period": 3, "depr_date": "2026-03-31",
   "amount": 100.00, "accumulated": 300.00, "rate": 0.010000, "month_value": 10000.00, "depr_months": 3, "used_months": 15}],
 "next": null}
```

- 只含该年度已计提的期间，未计提的期间不出现；本年录入的卡片从录入期间起列，年中减少的卡片减少之后的期间不列。

**权限**：功能权限 折旧清单查看 `FA2403`、折旧清单表 `FA18105` 任一；数据权限见 [数据权限](#data-permission)。

## 数据权限 {#data-permission}

部门受控、操作员不是账套主管也不是部门的数据权限管理员时，按卡片使用部门过滤：

- 卡片全部版本的全部使用部门都在授权内、且至少有一个使用部门，卡片的行才出现。部门转移过的卡片，转出、转入两边都要有权限。
- 变动单另要求部门明细上的非空部门都在授权内。
- 越权的行不出现，照常返回 200。
- 卡片档案 `fa_card` 的 `archives/list` 同样过滤；`archives/get`、`get_many` 对越权卡片返回 `403`「没有该档案的数据权限」（卡片不存在仍为 `404`）。

<details markdown="1"><summary>U8 实现</summary>

**fa_changes**

- 数据来自变动单表 `fa_Vouchers`，部门明细 `fa_Vouchers_Detail`；每次变动在卡片表 `fa_Cards` 新增一行。
- `fiscal_year` 按变动日期 `dTransdate` 的年份，`period` 对应 `iTransPeriod`。
- `change_type` 对应 `iVoucherType`（1 到 99，如 `1` 原值增加、`11` 计提减值准备）。
- `opt_id` 对应 `lOptID`，`effective` 对应 `bAct`。
- 登录子系统 SA。

**fa_depreciation**

- U8 折旧表 `fa_DeprTransactions` 一张卡片一年一行、十二个月各一列，这里按该年度已计提的期间（`fa_DeprList`）展开。
- `fiscal_year` 对应折旧表的 `iyear`，`amount` 取 `dblDepr<期间>`，`accumulated` 取 `dblDeprT<期间>`，`asset_num` 取 `sDeprAssetNum`。
- 登录子系统 SA。


**数据权限**：卡片使用部门取 `fa_DeptScale`。

</details>
