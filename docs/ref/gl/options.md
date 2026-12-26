---
title: 总账选项
summary: 修改总账系统选项；读取选项见报表页。
---

修改总账选项，相当于 U8「总账 → 设置 → 选项」的保存，登录子系统 GL，默认关闭，见 [写入开关](../../guide/writes.md#enable-writes)。读取选项用报表接口 `reports/options`（`sys_id=GL`，功能权限 `GL010801`）。

## 修改选项 {#update}

改一项或多项总账选项。

```op
POST gl/options
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "items": {"bAllowUnCheckOther": false}}
```

```json 响应
{"ok": true, "saved": 1, "items": {"bAllowUnCheckOther": false}}
```

- `items` 为 1 到 30 项 `{选项名: 值}`，选项名同 `reports/options` 返回的 `name`。响应的 `items` 是回读的值：布尔型 bool，整数型 int，其余字符串。
- 值按选项类型校验，不合类型 400 `bad_request`，`field` 为 `items.<选项名>`：
    - 布尔：只收 `true` / `false`（或字符串 `"True"` / `"False"`）；
    - Long、Integer、byte：只收 int32 范围的整数；
    - 其余：0 到 50 个字母、数字、汉字、空格、点、连字符或下划线。
- U8 每次整份保存，库里存成 `1` / `0` 的布尔选项会规整成 `True` / `False`（同 U8 界面）。
- 功能权限 `GL010802`。预演是 `validate` 模式，`detail.options.items` 是每项的 `type`、`before`（U8 字典里的原值）和 `after`。

不能改的选项（409）：

| 情况 | 消息 |
| --- | --- |
| 不在总账可编辑的选项里（必须是账套里启用的总账选项，且在 U8 的选项字典里） | 「选项不存在或不允许修改：X」 |
| 口令、密钥类的项（名字含 `pwd`、`password`、`passwd`、`psw`、`secret`、`key`） | 同上，按不允许修改处理 |
| `bcdefineass*` 类选项在登录年度没有年度选项记录 | 同上 |
| 多币种核算 `IsUseMultiCurrency` | 「多币种核算不能经接口修改」（关闭会改写科目、凭证和总账的币种列） |
| 总账启用日期 / 期间（名字含 `StartDate`、`StartPeriod`、`FirstDate`，如 `dGLStartDatePeriod`）；编码结构、级次类（名字含 `grade`、`codelen`、`struct`，或标题含启用日期、启用期间、编码方案、级次、结构） | 「该选项不能经接口修改：X」 |

失败：U8 抛错时回读请求的各项，均仍为原值则 409 `u8_rejected`，否则 504 `outcome_unknown`。成功后在新连接上回读请求的各项（年度项读登录年度），与请求不符也是 504，先用 `reports/options` 核对。

<details markdown="1"><summary>U8 实现</summary>

- 选项来自 `AccInformation`（`cSysID=GL`，`bEnable=1` 的行）；`bcdefineass*` 存在 `AccInformation_Year`，登录年度必须有这一行；选项名是 `AccInformation.cName`。
- 写入方式同 U8 界面：总账 .NET 组件 `UFIDA.U8.GL.Dal.AccInformationDao` 取当前的整份选项字典（`GetVoucherControlsParameters`），改请求里的项，整份交给 `SaveOptions`（由其自行提交）。
- U8 组件将值拼接进 SQL、也不看 `bEnable`，所以桥在调用前检查选项名和值。
- 账套打开「打印设置按客户端保存」（`bPrnSaveInClient`）时，U8 按工作站另存打印设置；桥以本机名作工作站，效果同在桥所在机器上运行的 U8 客户端保存。
- 锁 `gl:options`（两次修改串行）。写入策略里归 (`gl`, `options`)。

</details>
