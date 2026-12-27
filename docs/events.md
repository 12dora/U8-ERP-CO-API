# 单据事件

`events/`（`u8co-events`，Python 3.12 以上）是一个独立服务：定时轮询桥的只读列表，与上一轮状态对比，将变化写入事件并发布至 Redis Streams，或以 HTTP 逐条推送至接收地址（[§7](#7-http-推送)，无需 Redis）。下游程序订阅 stream 或接收推送，即可获知 U8 中的单据变化，无需自行轮询，亦无需在 U8 中安装插件。

能订阅的数据源（`accounts[].sources`，缺省只开 `vouchers`）：

| 数据源 | 事件 `type` | 读的桥路由 | 说明 |
| --- | --- | --- | --- |
| `vouchers` | 全部单据类型（`accounts[].types`，缺省为 `co/client/u8co_kinds.py` 的 `KIND_NAMES`） | `vouchers/list` | 新增、修改、审核、关闭、审批流、删除 |
| `notes` | `ar_note`、`ap_note` | `vouchers/list`、`notes/get` | 应收 / 应付票据，规则同单据，见 §2「票据」 |
| `arap_process` | `ar_process`、`ap_process` | `arap/process/list` | 应收应付处理批次（核销、转账、并账、红票对冲、汇兑损益、票据处理等）的处理、取消、制单 |
| `gl` | `gl_voucher` | `gl/vouchers/digest` | 总账凭证的新增、修改、审核、出纳签字、记账、作废、删除 |
| `archives` | `archive:<档案>` | `archives/list` | 基础档案的新增、修改、停用、启用、删除 |
| `stock` | `current_stock` | `stock/current` | 现存量行的新增、数量变化、删除，见 §2「现存量」 |

所有数据源走同一个发布目标（Redis 时是同一个 stream `<stream_prefix><账套>`），按 `type` 区分；投递语义（§1）、出箱、健康检查都相同。

```
桥的只读路由 --HTTP，签名--> u8co-events --XADD--> Redis Streams（u8co:events:<账套>）--XREADGROUP--> 你的程序
                                   |    \--HTTP POST，签名--> 你的接收地址（publisher.kind=http）
                                   +-- SQLite 状态库（水位、快照、出箱）
```

它只读 U8：平时只调上表的列表 / 摘要路由（都走桥的只读 SQL 线程池，不登录 U8 业务组件），

只有删除扫描（或水位倒退后的整轮读取）为空时才逐条确认（单据调用 `vouchers/load`，需登录 U8；票据调用 `notes/get`、档案调用 `archives/get`、总账凭证调用 `gl/vouchers/load`，均仅执行 SQL；见 §2「删除」），不修改任何数据。

## 1. 投递语义

- **至少一次。** 同一个事件可能收到不止一次（服务在发出后、记账前断电或重启时会重发）。消费方**必须按 `event_id` 去重**。
- **断电不丢。** 事件先和水位、快照一起在一个 SQLite 事务里写进出箱（WAL、`synchronous=FULL`，提交即落盘），之后才发出；对方确认（Redis 落盘，或 HTTP 接收方应答 `2xx`）后才从出箱删掉。任何时刻断电，重启后没发完的会重发，还没轮询到的会从已提交的水位接着轮询。
- **`event_id` 是确定的。** `sha256("账套|type|id|kind|ufts")` 的十六进制（`workflow` 也一样，`kind` 就是 `workflow`）；删除事件是 `sha256("账套|type|id|deleted|最后一次看到的 ufts")`。
  - 同一次变化无论重发几次、服务重启几次，`event_id` 都一样。
- **顺序。** 只保证同一张单据（同一账套、`type`、`id`）的事件按发生顺序进同一个 stream（HTTP 推送时按发生顺序发送）。不同单据之间、不同 `type` 之间没有全局顺序。
- **延迟。** 轮询间隔（缺省 30 秒）加一次列表调用。删除靠定期全量扫描发现（缺省 30 分钟一次），所以 `deleted` 最多晚一个扫描周期。

### Redis 必须配置成断电不丢

本小节只适用于 `publisher.kind=redis`（缺省）。服务启动时用 `CONFIG GET` 核对 Redis，不合格就拒绝启动：

| 配置 | 要求 |
| --- | --- |
| `appendonly` | `yes` |
| `appendfsync` | `always`；Redis 7.2 以上也接受 `everysec`（靠 `WAITAOF` 确认落盘）。`no` 一律拒绝 |
| `no-appendfsync-on-rewrite` | Redis 7.2 以下必须是 `no`（否则 AOF 重写期间不 fsync） |
| `maxmemory-policy` | 设了 `maxmemory` 时必须是 `noeviction`（否则内存满时 stream 会被淘汰） |

托管 Redis 常禁用 `CONFIG`，此时同样拒绝启动。确认可接受丢数据时方可设置 `redis.allow_nondurable_redis=true`（仅记录警告，照常启动）。启动时无法连接 Redis 属另一情形：退出码 3，稍后重启即可。

**落盘证明和写入在同一条连接上。** Redis 7.2 以上，一批 `XADD` 和末尾的 `WAITAOF 1 0 10000` 放在同一个 pipeline 里发出，`WAITAOF` 回复本机已 fsync 才算这批成功；`appendfsync always` 时它立即返回，运行中有人把 `appendonly` 关掉时它会报错，事件留在出箱里。

Redis 客户端关闭了自动重试：重连后在新连接上单独补发的 `WAITAOF` 前面没有写入，会立即返回，证明不了这批已经落盘。

失败一律由出箱整批重发（可能产生重复，按 `event_id` 去重）。

`compose.example.yml` 里自带一个 `redis:7-alpine`，参数是 `--appendonly yes --appendfsync always --no-appendfsync-on-rewrite no --maxmemory-policy noeviction`，数据放在命名卷里。

## 2. 事件

### 种类

| `kind` | 触发条件 |
| --- | --- |
| `created` | 出现了以前没见过的 `id` |
| `modified` | `ufts` 变了，且审核、关闭状态都没变 |
| `verified` / `unverified` | 审核状态 0→1 / 1→0 |
| `closed` / `opened` | 关闭状态 0→1 / 1→0 |
| `workflow` | 只有质量单据（`qm_incoming_check`、`qm_product_check`、`qm_incoming_reject`、`qm_product_reject`）：审批状态 `wf_state` 或当前审核人 `current_auditor` 变了 |
| `deleted` | 全量扫描里不见了（见下文「删除」） |

一次轮询里同一张单据可能同时出现审核、关闭、审批流变化，这时各发一个事件（比如终审通过同时发 `verified` 和 `workflow`，弃审发 `unverified` 和 `workflow`）；有这些变化时不再另发 `modified`。

### 审批流

质量单据走 U8 审批流时，审批可能在 U8 客户端、U8 移动端，或经本项目的 `workflow/*` 接口完成。

上层应用（例如消息平台的待办）订阅 `workflow` 事件，即可获知单据进入审批、变更审核人或审批结束，再按 `type` + `id` 调用 `workflow/state` 获取待办人（`pending`）以创建或撤销对应待办（见 [审批流](ref/quality/workflow.md#integration)）。

| 字段 | 内容 |
| --- | --- |
| `wf_state` | 表头 `iVerifyStateNew`：`0` 未提交、`1` 审批中、`2` 通过、`-1` 不通过；U8 里为 NULL 时是 `null` |
| `current_auditor` | 表头 `cCurrentAuditor`，当前审核人姓名（U8 的原值），没有时是 `null` |

这两个字段只出现在质量单据事件的 `prev` / `curr` 里（所有种类都带，不只 `workflow`）；其他类型的事件没有这两个键。常见的变化：

- 提交 `0→1` 且出现审核人；
- 中间节点同意后审核人换人、`wf_state` 仍是 `1`；
- 终审通过 `1→2`（同时 `verified`）；
- 不同意结束 `1→-1`；
- 撤销提交或退回提交人回到 `0`。
- 同一轮之间来回变更仅可见最终状态。

示例（提交后）：

```json
{
  "kind": "workflow",
  "type": "qm_product_check",
  "id": 1000123,
  "code": "QC-0001",
  "prev": {"verified": false, "closed": false, "red": false, "verifier": null, "closer": null, "wf_state": 0, "current_auditor": null},
  "curr": {"verified": false, "closed": false, "red": false, "verifier": null, "closer": null, "wf_state": 1, "current_auditor": "审批人乙"}
}
```

（省略了 `event_id`、`account`、`ufts`、`detected_at`，与其他种类相同。）

桥返回的列表行不带这两个键时（桥的版本早于事件服务）不对比、不发 `workflow`；请先升级桥，再升级事件服务。

### 字段

HTTP 推送时请求正文就是下面的 `payload`，请求头见 [§7](#7-http-推送)。Redis 发布时：

stream：`<stream_prefix><账套>`，缺省 `u8co:events:999`。每条消息的字段：

| 字段 | 内容 |
| --- | --- |
| `event_id` | 去重键，64 位十六进制 |
| `account`、`type`、`kind`、`id` | 账套、单据类型、种类、单据主表 ID（十进制字符串） |
| `payload` | 完整事件 JSON（UTF-8，键排序、无空格） |

`payload` 的内容：

```json
{
  "event_id": "3f9a…",
  "account": "999",
  "type": "sale_order",
  "id": 1000123,
  "code": "SO-0001",
  "kind": "verified",
  "ufts": "123456789",
  "detected_at": "2026-09-28T01:02:03Z",
  "prev": {"verified": false, "closed": false, "red": false, "verifier": null, "closer": null},
  "curr": {"verified": true, "closed": false, "red": false, "verifier": "张三", "closer": null}
}
```

- `ufts`：单据的 rowversion（表头和表体取大；生产订单另含计划日期、子件用料的行版本），十进制字符串。
- `detected_at`：服务发现变化的时间（UTC），不是 U8 里操作的时间。
- `created` 的 `prev` 是 `null`；`deleted` 的 `curr` 是 `null`，`code`、`ufts` 取最后一次看到的值。
- 事件仅含状态摘要，获取单据内容须按 `type` + `id` 调用 `vouchers/load`（或 API 的对应路由）。

### 删除

rowversion 无法感知删除（行已不存在）。服务每隔 `delete_scan_minutes` 使用 `keys_only` 将每种单据的主键整轮扫描一遍，快照中有而扫描中无的即发送 `deleted`。扫描中途任一页出错时，本轮作废，不发删除事件，待下一轮重扫。

**空扫描须逐张确认。** 未扫到任何单据而快照非空时，可能确已全部删除，也可能是账套或权限异常。服务按快照中的 `id` 逐张调用 `vouchers/load` 确认（最多 `empty_scan_confirm_max` 张，缺省 50）：

- 每一张均得到桥明确返回的缺失证明（HTTP 404，错误体 JSON 中显式带 `"code": "not_found"`，且 `detail.reason` 命中对应路由的允许列表：`vouchers/load`、`notes/get`、`gl/vouchers/load` 仅认 `document_missing`，`archives/get` 认 `archive_missing` 或 `document_missing`；仅旧版桥响应不含 `detail.reason` 键时，退回排除消息文本「未知路径」的兼容规则），或「单据改属了另一个类型」（见下文）：视为均已不在该类型下，缺失的照常发送 `deleted`，改属的不发；清除快照，日志（INFO）记一条「主键扫描为空，逐张确认都已不存在」；
- 读到第一张仍存在的，或读取返回其他错误（403、503、无法连接、未带 `code` 的 404——例如反向代理拦截了 `vouchers/load`、`detail.reason` 为 `route_missing` / `document_unreadable` / `null` 或其他未列入允许列表的值、旧版桥的「未知路径」404 等）：立即停止，视为列表或权限异常，本轮作废，`scan_error` 写明「至少 1 张（id=…）仍能读取」或读取错误，不发删除事件；
- 快照多于 `empty_scan_confirm_max` 张，或它设为 0：不确认，这一轮作废（0 即不做逐张确认）；
- 确认途中服务收到停止信号：立即停下，这一轮作废，不记错误。

**离开类型范围不是删除。** 有些类型共用一张表，按业务类型、收付方向或红、蓝字分开：例如 `dispatch`（蓝字发货单）与 `sale_return`（红字发货单），`arrival`（蓝字到货单）与 `purchase_return`（采购退货单），`shape_change` / `assembly` / `disassembly`，`scrap_record` / `scrap_disposal`，`ar_receipt` / `ap_payment` / `ar_refund` / `ap_refund`，`ar_bill` / `ap_bill`，质量单据，以及 `ar_note` / `ap_note`。

桥的列表、搜索、读取均只认本类型的单据：读到同表另一类型的单据时，发货单、退货单、到货单、采购退货单和到货拒收单返回 400 `bad_request`（`detail.reason` 为 `type_mismatch`，`detail.type` 为实际所属类型）；其余类型返回 404 `not_found`，`detail.reason` 为 `document_unreadable`，按「仍存在」处理。

所以快照里记在某个类型下、扫描里不见了的单据，服务不直接发 `deleted`，而是逐张 `vouchers/load` 确认（同样最多 `empty_scan_confirm_max` 张，0 表示不确认）：

- 回答 `type_mismatch` 或 `document_unreadable`：单据还在，只是不属于这个类型或按本类型无法读取。服务清掉这个类型的快照，不发 `deleted`；它在所属类型下有自己的事件。
- 其他回答（不存在、仍能读取、别的错误）：发 `deleted`。

这条规则不依赖具体类型，任何一对同表类型都一样；水位倒退后的整轮重读也同样处理。

`vouchers/load` 按单据类型登录 U8 对应子系统（与 API 的读取相同），比列表重，每一张都占一次登录和加密点数（点数紧张时见 u8-notes 的「许可点数」一节），也占着轮询线程（每张最长 `bridge.timeout_seconds`）。

所以只在空扫描和扫描里有单据不见了的时候才调，空扫描读到一张还在的就不再往下读。

确认删除后快照清空，之后不再重复；确认失败（列表或权限问题没解决）时，每次扫描最多读到第一张还在的那张为止。

票据（`ar_note`、`ap_note`）规则相同，仅逐张确认改调 `notes/get`（仅执行 SQL，不登录 U8、不占点数）。

### 票据

`sources` 含 `notes` 时，应收票据 `ar_note`、应付票据 `ap_note`（`AP_Note`，按 `cFlag` 分）跟单据走同一套轮询：按表头 `Ufts` 增量、`keys_only` 主键扫描找删除，字段、`event_id`、首次运行的规则都同上。`id` 是 `Auto_ID`，`code` 是票据号 `cVouchID`。

| `kind` | 触发条件 |
| --- | --- |
| `created` / `deleted` | 登记新票据 / 票据被删除 |
| `closed` / `opened` | 余额 `iRAmount` 变为 0（结算、贴现、背书、退回完）/ 由 0 恢复（取消处理） |
| `modified` | 表头 `Ufts` 变了而余额是否为 0 没变（改票据、部分处理回写余额等） |

- 票据没有审核，`verified` 恒为 `false`，不会有 `verified` / `unverified`；`prev` / `curr` 与单据相同（`verified`、`closed`、`red`、`verifier`、`closer`）。
- 票据处理（托收 9A、退回 9C、贴现 9D、背书 9E）同时还会作为 `ar_process` / `ap_process` 批次事件出现（开了 `arap_process` 时）：票据事件看票据本身，处理事件看那一批处理，两者都发，按需订阅。
- 要票据内容和处理记录，按 `type` + `id` 调 `notes/get`（`vouchers/load` 不收票据类型）。
- 操作员的数据权限按往来单位、部门、业务员过滤，看不到的票据不会有事件；权限收窄后原来看得到的票据会在主键扫描里当作 `deleted`。

### 基础档案

`sources` 含 `archives` 时，`accounts[].archives` 中的每种档案各为一个类型 `archive:<档案>`（如 `archive:customer`），读取桥的 `archives/list`（仅执行 SQL，不登录 U8、不占点数）。

`id` 恒为 `0`，`code` 是档案编码（两段主键的档案写成 `<第一段>:<第二段>`，与 `archives/get` 相同），`ufts` 是指纹，当不透明值用。

| `kind` | 触发条件 |
| --- | --- |
| `created` | 出现了以前没见过的编码 |
| `modified` | 有时间戳的档案：`ufts` 变了；没有时间戳的：名称、分类编码变了。停用状态没变 |
| `disabled` / `enabled` | 停用状态 否→是 / 是→否 |
| `deleted` | 编码扫描（或整表比对）里不见了 |

停用状态变了只发 `disabled` / `enabled`，不再另发 `modified`。`prev` / `curr` 是 `{name, class_code, disabled, end_date}`：

- `end_date`：客户、供应商的停用日期，仓库、部门的停用日期，人员的失效日期，存货的停用日期（`yyyy-mm-dd`），固定资产卡片的处置日期；其他档案为 `null`。填了日期就算停用，与当天日期无关（填了以后的日期也立即发 `disabled`）。
- `disabled`：上面的日期已填；操作员的停用状态；项目已关闭；固定资产卡片已处置（卡片连已处置的一起列，处置发 `disabled`，不当作删除）。

两类档案读法不同：

- **有时间戳**（`accounts[].archives` 缺省的 32 种）：每轮按水位（`MIN_ACTIVE_ROWVERSION()-1`）取 `changed_since` 之后的整行，指纹 = `ufts`；按 `delete_scan_minutes` 用 `keys_only` 整轮扫编码找删除。水位倒退时整轮重新对比，规则同单据（§6 的「水位倒退」一条）。人员按 `hr_hi_person`、`Person` 两张表较大的 rowversion。批次档案 `batch_property`、发运方式 `shipping_choice`、付款条件 `pay_condition`、对照表 `voucher_rd_style` / `warehouse_inventory` / `inventory_position` 也有时间戳，但缺省不开，要在 `archives` 里写明（操作员要有对应的档案查询权限）。
- **没有时间戳**（`voucher_sign`、`project`、`project_category`、`customer_address`、`customer_invoice_company`、`customer_bank`、`vendor_bank`、`fa_card`、`operator`、`role`，要写明才开）：

-   - 没有水位，按 `delete_scan_minutes` 整表读一遍，与快照逐条比内容（同时找出删除），所以变化最多晚一个扫描周期；`delete_scan_minutes=0` 时这些档案不产生事件。
-   - 指纹 = `sha256(上次指纹|编码|名称|分类|停用日期|停用)` 前 16 位，改回原值也是新指纹，`event_id` 不与先前的事件重复；新出现的编码（含删掉后又建的同一编码）没有上次指纹，用发现时刻代替，「建→删→再建→再删」四个事件的 `event_id` 各不相同。
-   - 只比上面这几项，其他字段（如项目的自定义项、卡片的原值）变了没有事件。

其他规则：

- 首次运行：有时间戳的档案按水位、没有时间戳的按第一次整表比对，只记快照，不发 `created`（`backfill_events=true` 时发，只限状态库全新时就开着的档案，见「首次运行」）。
- 编码扫描或整表比对未读到任何记录、而快照非空时，按编码逐条调用 `archives/get` 确认，规则同上文「删除」（同一个 `empty_scan_confirm_max` 上限，仅认 `detail.reason` 为 `archive_missing` 或 `document_missing` 的 404，旧版桥不含 `detail.reason` 时退回排除「未知路径」的兼容规则）；`archives/get` 仅执行 SQL，不占点数。
- 有时间戳的档案中任何列变更均会更新 `ufts`，事件仅含上述四项，获取全部字段须按 `code` 调用 `archives/get`。
  - 只改了 `ufts` 以外看不出差别的列也发 `modified`。
  - 若夜间任务或其他程序重写档案行，时间戳会变而事件字段不变，产生 `prev` 与 `curr` 相同的 `modified`；消费方应比较 `prev` / `curr`，勿把无字段变化的 `modified` 当作业务变更，或像档案缓存那样把同一批事件合成一次增量同步。
- `account`、`exchange_rate` 按会计年度存放，列表只给登录年度的行（见 §5「操作员凭证文件」）。开了这两个档案之一（不写 `archives` 时缺省包含），凭证文件必须写 `year`，否则启动时按配置错误退出：
  - 换年时列表只剩新年度的行，与上一年度比对会发出实际没有发生的 `deleted`。
  - 换年度时改凭证文件里的 `year`，改之前先重置这两种档案的状态（见下）。
- 换年度：状态库里 `account`、`exchange_rate` 的水位和快照只按（账套, 类型）记，不分年度。直接改 `year` 后，上一年度的汇率会发成 `deleted`，本年度较早录入的行可能低于旧水位而读不到。程序没有重置命令，按 §6 的「换年度重置」删掉状态库里这两种档案的行。
- 数据权限（按客户、供应商、部门、存货等）过滤列表：看不到的档案不会有事件；权限收窄后原来看得到的会在编码扫描里当作 `deleted`。`operator`、`role` 只有账套主管能读，`fa_card` 数据量大，开之前先确认。

### 总账凭证

`sources` 含 `gl` 时增加一个类型 `gl_voucher`，读取桥的 `gl/vouchers/digest`（仅执行 SQL，不登录 U8、不占点数）。

`GL_accvouch` 无 rowversion，因此**每一轮**（`poll_interval_seconds`）均将扫描范围内的凭证摘要完整读取，与快照逐张比对；每轮均为完整扫描，删除无需等待 `delete_scan_minutes`。

- 扫描范围：操作员凭证年度（见 §5「操作员凭证文件」）的未结账期间（`GL_mend`），再加最近 `gl_closed_periods` 个已结账期间（缺省 1，看得到结账前一刻的改动）。期间 0（期初）不看。
- `id` 恒为 `0`；`code` 是 `<凭证类别字>-<凭证号>`（如 `记-12`）；
  - 年度、期间在 `prev` / `curr` 里。
  - `ufts` 是链式指纹（上一次的指纹加这一次的状态取 sha256），当不透明值用：审核后弃审再审核，第二次 `audited` 的 `event_id` 也与第一次不同。

| `kind` | 触发条件 |
| --- | --- |
| `created` / `deleted` | 扫描范围内出现新凭证 / 凭证不见了 |
| `audited` / `unaudited` | 审核人空→有 / 有→空 |
| `signed` / `unsigned` | 出纳签字人空→有 / 有→空 |
| `posted` | 记账标志 0→1 |
| `voided` | 作废标志 0→1 |
| `modified` | 金额、分录数、制单人、日期等变了，且上面的状态都没变；取消记账、取消作废也发 `modified` |

`prev` / `curr`：`year`、`period`、`sign`、`no`、`date`、`maker`、`checker`、`cashier`、`bookkeeper`（记账人）、`posted`、`void`、`debit_total`（借方合计）、`lines`（分录数）、`digest`（桥算的内容指纹）；人名为空时是 `null`。

审核和签字同一轮发生时各发一条，有状态类事件时不再发 `modified`。

- 水位记成 `<ident>|<年度>|<期间,...>`（发现过还原后再加 `|<还原次数>`）：`ident` 是 `IDENT_CURRENT('GL_accvouch')`，只在库被还原时倒退，倒退时照常整轮比对并记水位倒退告警（`MAX(i_id)` 在删掉最新一张凭证时也会变小，不用它判断）。
  - 还原后自增号回退，重做的凭证 `i_id`、内容都可能与还原前一样；每发现一次还原，还原次数加一并混进之后新凭证的指纹，重做凭证的 `created` 不与还原前的 `event_id` 重复。
- 期间滑出扫描范围（结账后又有更新的月份结账）或换了年度：这些快照静默删掉，不发 `deleted`。期间重新进入范围（反结账、改 `gl_closed_periods`、换年度）：只记快照，不发 `created`。
- 整轮一张都没读到而范围内有快照时，按凭证逐张调 `gl/vouchers/load` 确认（规则同上文「删除」）。
- 看不到：同一轮之间来回改只见最终状态；原地改写分录的摘要、科目等而借贷合计、分录数、最大 `i_id`、制单 / 审核 / 出纳 / 记账人和标志都没变的修改（指纹只含这些列）；数据权限外的凭证（有一行分录可见就算整张可见）。

### 应收应付处理

`sources` 含 `arap_process` 时增加两个类型 `ar_process`、`ap_process`，读取桥的 `arap/process/list`（仅执行 SQL，不登录 U8、不占点数）。

一个事件对应**一批处理**：同一侧往来明细（`Ar_Detail` / `Ap_Detail`）里处理方式 `cProcStyle` + 处理号 `cCancelNo` 相同的那些行，不含单据自身的审核行。

应收冲应付、应付冲应收、并账、票据背书等两侧都记账的处理，两个类型各发一条。

`id` 是这批的最小 `Auto_ID`，`code` 是处理号，`ufts` 是指纹（当不透明值用）。

| `kind` | 触发条件 |
| --- | --- |
| `processed` | 出现新批次（核销、转账、并账、红票对冲、汇兑损益、票据处理等）；`prev` 为 `null` |
| `cancelled` | 批次被取消（行被删）；`curr` 为 `null`，`prev` 是最后一次看到的样子 |
| `vouchered` / `unvouchered` | 制单（凭证号 `cPZid` 空→有，或换了凭证）/ 取消制单（有→空） |
| `modified` | 金额合计或行数变了而凭证号没变（正常不会出现） |

`prev` / `curr` 的字段：

| 字段 | 说明 |
| --- | --- |
| `flag` | `AR` / `AP` |
| `style`、`style_name` | 处理方式代码与名称，见下；不认识的照写代码 |
| `partners` | 往来单位编码 |
| `docs` | `[{type, id, line_id, debit_f, credit_f}]`：单据类型、单据号、行 ID、原币借贷，最多 200 行 |
| `voucher_id` | `cPZid`，未制单为 `null` |
| `gl_sign`、`gl_no` | 凭证类别字、凭证号 |
| `rows`、`min_id`、`max_id` | 总行数、最小和最大 `Auto_ID` |
| `debit_f`、`credit_f` | 原币合计，两位小数字符串 |
| `year`、`period` | 年度、期间 |

`style` 的取值：9P 核销、9I 应收冲应付、9J 应付冲应收、BZ 并账、9N 红票对冲、9M 汇兑损益、9A 票据托收、9C 票据退回、9D 票据贴现、9E 票据背书、9F / 9G / 9H 坏账、9K 应收冲应收、9L 应付冲应付、XJ 现结。

制单类事件不再另发 `modified`；同一处理号取消后又做了一批（最小 `Auto_ID` 变了）发 `cancelled` + `processed`。

往来明细没有 rowversion，读法分两步，**每一轮**都做：

- **新批次按自增号增量读。** 水位是 `Auto_ID`。
  - 在途事务可能先占较小的号、后提交，所以每轮从上次水位起重读一个窗口，水位只推进到 `max(0, watermark − lag)`（不后退），`lag = max(auto_id_lag, ident − watermark)`，`ident` 是 `IDENT_CURRENT`；窗口里已知的批次不重发。
  - 回滚留下的空号不会再用，滑出窗口后就是永久空号，不发事件。
- **制单、取消制单、取消处理靠期间摘要。**
  - 这些是原地改 `cPZid` 或删行，自增号看不到；每轮按期间（该侧未结账期间，加最近一个已结账期间）取批次摘要（最小 / 最大 `Auto_ID`、凭证号、借贷合计、行数、往来单位）与快照比对。
  - 有变化的批次按 `Auto_ID` 区间回读明细，补全 `docs`、`gl_sign`、`gl_no`。
  - 更早的已结账期间不会再变，那里的批次滑出回看窗口后从快照里静默去掉。
  - 指纹：新批次是最小 `Auto_ID`，之后每变一次是 `最小Auto_ID|凭证号|第几次变化`，取消制单后又制成同一凭证号时 `event_id` 也不同；发现过账套还原后，新批次写成 `最小Auto_ID#还原次数`，变化再加 `|还原次数`（见下文）。

其他规则：

- 首次运行（以及账套被还原时）：只记回看窗口和摘要期间里的批次快照，不发 `processed`（首次运行且 `backfill_events=true` 时发）；快照里有、摘要里没有的批次发 `cancelled`。
- 还原的判断：水位记成 `<mark>|<ident>|<还原次数>|<历史界>`，`ident` 是上一轮的 `IDENT_CURRENT`，这一轮比它小就是还原（回退几个号也认得出，不受回看窗口影响），记水位倒退告警，还原次数加一。
  - 还原后自增号回退、处理号重发，重做的批次与还原前的最小 `Auto_ID` 相同；还原次数混进之后的指纹，重做批次的 `processed`、`vouchered` 等不与还原前的 `event_id` 重复。
  - 还原与重做都发生在两轮轮询之间、`ident` 也回到原值时看不出来：库里的样子与还原前相同，不发事件。
- 摘要期间里出现快照没有、又早于水位的批次：最小 `Auto_ID` 大于历史界（首次运行或最近一次还原时的水位）的，是在途超过回看窗口才提交的晚到批次，补发 `processed`；不大于历史界的老批次（如期间反结账后重现）只记快照。
  - 指纹按最小 `Auto_ID` 定，同一批再次出现时 `event_id` 不变，消费方按 `event_id` 去重。
- 增量读完、取摘要之前刚好制单（如核销时立即制单）：这一轮的 `processed` 里 `voucher_id` 为 `null`，下一轮补发 `vouchered`。
- 摘要整轮一批都没有、快照里却有要取消的批次时，逐批按最小 `Auto_ID` 用同一路由回读（最多 `empty_scan_confirm_max` 批），都读不到才发 `cancelled`，否则这一轮作废并报错。这个回读与摘要同一路由、同样的数据权限，挡得住账套或期间出错，挡不住操作员数据权限被收窄。
- 数据权限按往来单位（必控）、部门、业务员过滤行：事件服务的操作员要有该侧**全部**往来单位的数据权限，否则一批只看到部分行，权限收窄还会被当作 `cancelled`。
- 年度：每行的会计年度取桥给的 `fiscal_year`（期间小于登记月份时算下一年，例如年初对上年末单据做的红票对冲），桥未提供该字段时按登记日期的年份。
- 跨年：桥只看操作员凭证年度及以前的期间（`GL_mend`）。
  - 凭证文件写了 `year`、日历进入新年度而它没改时，新年度的批次仍按 `Auto_ID` 发 `processed`，但不在摘要期间里，`vouchered`、`unvouchered`、`cancelled` 都看不到，滑出回看窗口后被静默去掉。
  - 换年度时同时改凭证文件里的 `year`，或不写 `year`（与总账凭证相同）。
- 不可见的变化：同一轮之间来回变更仅可见最终状态（如制单后又取消制单）；仅修改凭证总账字段（`cGLSign`、`iGLno_id`）而 `cPZid` 未变；未结账期间以外（更早期间）的原地修改。

### 现存量

`sources` 含 `stock` 时增加一个类型 `current_stock`，读取桥的 `stock/current`（仅执行 SQL，不登录 U8、不占点数）。缺省关闭，按账套配置。

| `kind` | 触发条件 |
| --- | --- |
| `created` | 出现新的现存量行（新的仓库、存货、批号、自由项组合）；`prev` 为 `null` |
| `modified` | 数量、可用量或冻结状态变了。数量减到 0 也是 `modified`，`curr.qty` 为 0 |
| `deleted` | 行不在现存量里了；`curr` 为 `null` |

- `id` 是现存量行主键，`code` 是存货编码，`ufts` 是行版本。
- `prev` / `curr`：`wh_code`、`inv_code`，非空时另有 `batch`、`free1`–`free10`、`vmi_ven_code`、`so_type`、`so_line`；`qty`、`qty_aux`、`qty_frozen`、`qty_pending_in`、`qty_trans_in`、`qty_pending_out`、`qty_trans_out`、`qty_available`、`stopped`。数量是字符串。
- **合并。** 每轮仅比较现存量行的最新状态。两轮之间的多次变化可能合并，状态未变化时不发事件。货位收发明细可查询[货位流水](ref/stock/position-moves.md)，单据变化可订阅单据事件。两者均不保证保留完整的历史收发记录。
- 删除靠按 `delete_scan_minutes` 整表读一遍发现。整表一行都读不到而快照非空时记扫描错误，不发 `deleted`。
- 只改库存选项（影响 `qty_available`）不改行版本，要到该行下一次变化时才反映在事件里。
- 水位倒退（库被还原）时整表重读，与快照全部比对并记告警。

**事件量。** 事件数大致等于每轮内变过的现存量行数：一张单据的每个（仓库、存货、批号、自由项）组合一条，审核、生单也可能改待入、待出数量。

- `poll_interval_seconds` 越长合并得越多。
- 删除扫描每次读整张现存量表（每页 `page_limit` 行），行数多的账套调大 `delete_scan_minutes`。
- 状态库为每个现存量行存一条快照。

### 首次运行

`backfill_events=false`（缺省）时，首次运行仅记录现有单据的快照与水位，不为已有单据发送 `created`，后续变更方才触发事件。设为 `true` 时将现有单据全部作为 `created` 发送。

对附加数据源（`arap_process`、`archives`、`gl`、`stock`），`backfill_events` 仅对状态库全新时已启用的类型生效：状态库已有数据后新增启用的数据源或档案，即使 `backfill_events=true`，首轮亦仅记录快照，不将已有的客户、存货、凭证、处理批次整批当作新事件发出。

单据类型和票据（`vouchers`、`notes`）仍按各类型自身的首轮判断。

### 看不到的变化

- 锁定 / 解锁：列表里没有锁定人字段。
- 只落在审批流自己的表里、单据表头没变的变化：待办表（`Table_Task`）新增或作废而 `iVerifyStateNew`、`cCurrentAuditor` 都没变（例如同一节点多人审批时有人先办了、代理人变化），不会有 `workflow`。
  - 需要逐条待办时用 `workflow/state` 的 `pending` 对账。
  - 会签或多审批人时 `cCurrentAuditor` 的取值因节点而异，消费方不要假设只有一个审批人。
- 被拦截未保存的操作（未写入数据库）。
- 同一轮轮询之间来回修改（如审核后又弃审）仅可见最终状态；中间状态不会补发。
- 总账凭证、应收应付处理不在单据类型里，要开对应数据源才看得到（`gl`、`arap_process`，见开头的数据源表）；它们没有 rowversion，靠按期间比对和自增号增量发现变化，各自的局限见对应小节。
- 票据只改了处理记录（`AP_Note_Sub`）而表头 `Ufts` 没变：看不到，直到表头再被改动（处理回写余额时表头会变，能看到）。
- 只动了表体、而表头 rowversion 没变的修改：表体有 rowversion 的类型按表头、表体较大的算，能看到；表体没有 rowversion 的类型看不到，直到表头再被改动。
  - 有的状态是由表体推出来的（例如生产订单的审核状态取自明细行），只改表体行时同理可能漏掉，上线前请在测试账套上对要订阅的类型各试一次。
- 删除只靠定期主键扫描发现，最长延迟一个 `delete_scan_minutes`；扫描失败期间不会有 `deleted`。
- 下游回写不改来源单据任何行版本的进度，见下面[到货单的执行进度](#到货单的执行进度)。
- 数据权限：事件服务的操作员必须有应收应付处理（`arap_process`）、基础档案（`archives`）、票据（`notes`）、总账凭证（`gl`）、现存量（`stock`）所涉及的**全部**数据权限（往来单位、部门、业务员、仓库、存货、科目等）。
  - 这些读取都按操作员的数据权限过滤，看不到的行和不存在的行在列表里没有区别：权限被收窄后，原来看得到的会被当作 `cancelled` / `deleted` 发出，之后放开权限又会当作新出现的发出。
  - 不要给事件服务的操作员配收窄过的数据权限，调整权限前先停服务。
- 若用备份或快照把账套库还原到较早状态，rowversion 水位可能不回退：被还原成旧值的单据 rowversion 低于水位，不会产生 `modified`；还原时消失的单据仍会由下一轮主键扫描发出 `deleted`。还原后应删掉状态库并用 `run --init` 重新建立。

### 替代物料清单

`bom` 事件只覆盖标准 BOM，事件服务不轮询替代 BOM。

### 到货单的执行进度

到货单表体没有 rowversion。报检、入库回写到货行的累计数量（`fInspectQuantity`、`fValidInQuan` 等）时表头行版本不变，不会有到货单事件。镜像数据的消费方按下游事件重读来源到货单：

- `qm_incoming_inspect` 事件：`vouchers/load` 该报检单，响应的 `source`（`type=arrival`、`id`）是到货单。
- `purchase_in` 事件：`vouchers/load` 该入库单，参照到货单或来料检验单的行有 `iarrsid`（到货行 `Autoid`），按它找到货单。
- `deleted` 事件读不到单据：消费方要在镜像里存下游单据到到货单的对应关系，删除时按它重读。

### 生产订单行版本的范围

生产订单的 `ufts` 取订单头、订单行、计划日期（`mom_morder`）和子件用料（`mom_moallocate`）的最大行版本。增量读取不补发已有水位之前的变化。水位倒退时重新读取全部订单，按快照差异生成事件。需要补齐历史数据时，按 `type` 和 `id` 重读订单。

## 3. 消费示例

本节是 Redis Streams 的消费方式，HTTP 推送的接收方示例见 [§7](#7-http-推送)。

用消费组读，处理完再 `XACK`；按 `event_id` 去重（示例用 Redis 集合，保留 7 天）。消费方崩溃后，未 `XACK` 的消息还在该消费者的待处理列表里，重启后先读 `0` 把它们处理完。

```python
import json
import redis

r = redis.Redis(host="redis", port=6379, decode_responses=True)
stream, group, me = "u8co:events:999", "erp-sync", "worker-1"
try:
    r.xgroup_create(stream, group, id="0", mkstream=True)
except redis.ResponseError as exc:
    if "BUSYGROUP" not in str(exc):
        raise

def handle(event: dict) -> None:
    print(event["kind"], event["type"], event["id"], event["code"])

start = "0"  # 先处理自己名下没确认的，再读新的
while True:
    got = r.xreadgroup(group, me, {stream: start}, count=100, block=5000)
    if not got or not got[0][1]:
        start = ">"
        continue
    for msg_id, fields in got[0][1]:
        # 去重标记必须在业务处理成功之后写；处理本身最好也是幂等的
        if not r.exists("seen:" + fields["event_id"]):
            handle(json.loads(fields["payload"]))
            r.set("seen:" + fields["event_id"], 1, ex=7 * 86400)
        r.xack(stream, group, msg_id)
```

同样的逻辑用 `redis-cli` 看：

```bash
redis-cli XRANGE u8co:events:999 - + COUNT 5
redis-cli XINFO GROUPS u8co:events:999
```

**stream 的裁剪只删所有消费组都已确认的事件。** `XADD` 不带 `MAXLEN`。每个 stream 最多每分钟检查一次，长度超过 `redis.maxlen`（缺省 100 万条）时：

- 有消费组：取每个消费组还需要的最小 ID（有待确认的取其中最小的，否则取 `last-delivered-id`），再取所有消费组里最小的，`XTRIM MINID ~` 只删比它小的。未读、未确认的一条不删。裁完仍超长，说明有消费组落后，`/status` 的 `warnings` 里会写出来，日志也有警告。
- 没有任何消费组：无从知道谁读过，按 `MAXLEN ~ maxlen` 裁，并记警告日志。**要可靠地消费，请用消费组**（`XREADGROUP` + `XACK`），不要只用 `XREAD`。

不再使用的消费组须删除（`XGROUP DESTROY`），否则将导致 stream 持续增长。Redis 内存应按最慢消费者的最大可能积压量预留。

## 4. 部署

### Docker Compose

与 API 服务一起部署时用 `u8co-api setup --events` 生成配置和 compose 文件，改用 HTTP 推送时加 `--events-push-url <接收地址>`（[Linux 部署](linux.md#5-单据事件服务)）。下面是单独部署事件服务的步骤。

```bash
cd events
cp compose.example.yml compose.yml
mkdir -p secrets config
printf '%s' '<64 位小写十六进制>' > secrets/bridge.secret
cat > secrets/operator-999.json <<'JSON'
{"acc": "999", "operator": "<只读操作员>", "password": "<口令>"}
JSON
sudo chown 10001 secrets/* && sudo chmod 0600 secrets/*
cp config.example.json config/config.json     # 按实际环境改
docker compose up -d
docker compose exec u8co-events u8co-events status
```

- 镜像以 uid 10001、只读根文件系统运行，状态库在命名卷 `events-state`（`/var/lib/u8co-events`）。**这个卷必须持久**：丢了它，出箱里没发出的事件和上次水位之后的变化都没了；Redis 发布时服务发现状态库是空的而 Redis 里已有 stream 会拒绝启动（退出码 4），见 §6 的「状态库丢失」一条。
- 样例缺省使用已发布的镜像 `ghcr.io/<所有者>/u8-erp-co-events:<版本>`，在 `.env` 或环境变量里用 `U8CO_IMAGE_OWNER` 给出发布仓库的 GitHub 所有者（小写）。从源码构建时按样例里的注释改用 `build:`，执行 `docker compose up -d --build`。
- 基础镜像按摘要固定；升级 Python 时用 `docker buildx imagetools inspect python:3.12-slim` 查新摘要改 `events/Dockerfile` 和 `api/Dockerfile`（两处相同）。
- 构建上下文是仓库根目录（要带上 `co/client`），排除规则在 `events/Dockerfile.dockerignore`。
- 本机 IP 要写进桥的 `allowedClients`。操作员用一个只有查询权限的 U8 账号即可。
- 使用独立 Redis 时，按 §1 配置持久化。
- HTTP 推送不需要 Redis，容器要能访问接收地址（[§7](#7-http-推送)）。

### Windows 服务

Windows 上用 `install-events.ps1` 装成系统服务，自带 Python，不需要容器，也不需要装 API 服务，见 [Windows 安装与运维](windows.md#events)。安装时设为 HTTP 推送；用 Redis 时按 §5 编辑 `%ProgramData%\U8Co\events\config\config.json` 后重启服务。

### 直接运行

```bash
cd events
uv sync --frozen
export PYTHONPATH=..                                   # 要能 import co.client
export U8CO_EVENTS_CONFIG=/etc/u8co-events/config.json
uv run u8co-events check                               # 检查配置、密钥文件权限、状态库和发布目标
uv run u8co-events run
```

### 命令

| 命令 | 作用 |
| --- | --- |
| `u8co-events run` | 启动轮询和发布，`SIGTERM` / `SIGINT` 停止（Windows 上 Ctrl+C / Ctrl+Break） |
| `u8co-events run --init` | 状态库为空而 Redis 里已有 stream 时仍然启动（重新回填），效果同配置 `allow_reseed=true` |
| `u8co-events check [--json]` | 只做启动检查（Redis 发布时含持久化和状态卷是否丢失），不轮询、不推送。`--json` 输出一行 `{"ok", "problems": [{"code", "text"}]}`，`code` 为 `config_invalid`、`redis_unavailable`、`reseed_refused` 或 `state_unavailable` |
| `u8co-events status` | 用只读连接打印每种单据的水位、快照数、延迟、删除扫描、最后错误，以及出箱积压（JSON） |
| `u8co-events healthcheck` | 请求本机 `/healthz` 并输出应答，健康时退出码 0（镜像的 `HEALTHCHECK` 用它） |
| `u8co-events push-test` | HTTP 推送：发一个测试事件（[§7](#7-http-推送)） |

从源码运行时也可以写成 `python -m u8co_events <命令>`。

退出码：0 正常；1 运行中某个线程异常退出（交由容器重启），状态库无法创建或打开，`health.listen` 无法监听（如端口被占用），或 `push-test` 未送达；2 配置错误（含 Redis 持久化不合格）；3 启动时无法连接 Redis；4 状态库为空而 Redis 中已有 stream，拒绝启动；7 `push-test` 的结果未知（[§7](#7-http-推送)）。

### Windows 宿主程序

`u8co-events-service.exe` 在 Windows 上将事件服务作为 Windows 服务运行，与 API 服务的宿主程序共用一套代码和一个离线包。运行目录 `<root>` 缺省为 `%ProgramData%\U8Co\events`，配置固定为 `<root>\config\config.json`，其中的路径必须是带盘符的绝对路径。系统环境中的 `U8CO_*` 和 `PYTHON*` 不生效。

| 命令 | 作用 | 退出码 |
| --- | --- | --- |
| `--root <目录> [--service-name <服务名>] --check-config [--json]` | 执行 `check`；私密文件允许该服务的账户读取（服务名缺省 `u8co-events`）。`--json` 输出一行 `ok`、`warnings`，不通过时为 `ok`、`code`、`message` | 0；3 不通过 |
| `--root <目录> --health` | 执行 `healthcheck` | 0；1 |
| `--root <目录> [--service-name <服务名>] --run <参数...>` | 执行 `u8co-events <参数...>`，例如 `--run push-test` | 该命令的退出码 |
| `--root <目录> --console [--stop-event <名字>]` | 前台运行，Ctrl+C 或指定的事件停止 | 0；5 进程自行结束；6 超时强制结束 |
| `--version` | 离线包的版本号 | 0；3 |
| `--selftest` | 自检 | 0；1 |

另有退出码 2（参数错误）和 4（Python 启动失败）。日志在 `<root>\logs\service-yyyyMMdd.log`，保留 30 天。停止时最多等 `bridge.timeout_seconds` 和 `push.timeout_seconds` 中较长的一个加 20 秒，之后强制结束；没发出的事件留在状态库，下次启动继续发。Python 自行结束时宿主按失败退出，由服务管理器的恢复设置重新启动。

### 健康检查

`health.listen`（缺省 `127.0.0.1:8090`，留空关闭）上有两个只读的状态路径，正文相同：

- `GET /healthz`：健康 200，否则 503。
- `GET /status`：总是 200。

同一监听上另有 `GET /metrics`（Prometheus 文本格式，指标见[监控指标](configuration.md#metrics)），访问规则与 `/status` 相同。

健康检查使用只读连接（`mode=ro`）读取状态库，不建库、不写库；状态库不存在时返回 503。仅检查配置中的（账套, 类型），配置中移除的类型所留旧记录不计入。无法监听该地址（如端口被占用）时服务不启动，轮询和发布均不开始。

`types[]` 每个（账套, 类型）占一行，附加数据源亦然：启用对应数据源后即增加对应行——票据 `ar_note`、`ap_note`，应收应付处理 `ar_process`、`ap_process`，总账凭证 `gl_voucher`，现存量 `current_stock`，档案每种一行 `archive:<档案>`（如 `archive:customer`；批次档案须显式订阅，方有 `archive:batch_property`）。

下面「某种单据」的各项检查对这些行同样适用。

不健康（`problems`）的情况：

- 轮询或发布线程退出；发布线程超过 5 分钟未成功完成一轮（如无法连接 Redis 或接收地址）；
- 出箱首条事件连续发布失败 5 次以上（报出它的 `event_id`，见 §6 的「发不出去的事件」一条）；
- 某种单据（或数据源类型）超过 max(10 分钟, 10 个轮询周期) 未成功轮询；
- 删除扫描失败（`scan_error`），或超过 max(10 分钟, 3 × `delete_scan_minutes`) 未完成一次扫描；
- 24 小时内发现过水位倒退。

启动后的前 max(10 分钟, 10 个轮询周期) 不检查「多久没成功」。

`warnings` 只提示、不影响 200/503：stream 超过 `maxlen` 但有消费组没读完；测试账套被还原；配置里去掉的账套还有没发出的事件（写明账套和条数）。

`types[].lag_seconds` 是距上次成功轮询的秒数，`scan_age_seconds` 是距上次完成删除扫描的秒数，`outbox_size` 是配置里各账套还没发出的事件数。

`outbox_head` 是出箱首条，也就是最早还没发出的事件；没有等待发送的事件时为 `null`：

```json
{"account": "801", "type": "sale_order", "id": 1000123, "code": "DEMO-001", "kind": "verified",
 "created_at": "2026-01-15T02:20:00Z", "failures": 8, "error": "PublishError: HTTP 推送失败：状态码 401"}
```

| 字段 | 说明 |
| --- | --- |
| `account`、`type`、`id`、`code`、`kind` | 与事件相同；没有单据 ID 的附加数据源 `id` 为 0，事件没有编号时 `code` 是它的实体键。可以为 `null` |
| `created_at` | 发现变化的时间（UTC） |
| `failures`、`error` | 这一条连续发布失败的次数和最近一次的原因；没有失败过为 `0`、`null`。`status` 命令看不到服务进程内的计数，总是 `0`、`null` |

## 5. 配置

JSON 文件，未知键直接报错。路径取 `--config`，其次环境变量 `U8CO_EVENTS_CONFIG`，缺省 `/etc/u8co-events/config.json`（Windows：`%ProgramData%\U8Co\events\config\config.json`）。样例见 `events/config.example.json`。

表中的 0600 / 0400 是 Linux 上的要求；Windows 上按 NTFS 权限判断，见[配置参考](configuration.md#windows-acl)。

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `state_path` | `/var/lib/u8co-events/state.sqlite3`（Windows：`%ProgramData%\U8Co\events\data\state.sqlite3`） | SQLite 状态库；目录 0700、文件 0600，Windows 上由目录 ACL 控制，须在本机 NTFS 盘 |
| `bridge.base_url` | 必填 | 桥地址，形如 `http://192.0.2.10:18089/u8co`：`http` 或 `https`，端口可省略，主机可以是 IPv6 字面量（`[2001:db8::10]`），路径为 `/u8co`；不能带账号口令、查询串和片段 |
| `bridge.secret_file` | 必填 | 桥的共享密钥文件，必须 0600 或 0400 |
| `bridge.timeout_seconds` | 60 | 单次桥调用超时，5–600 |
| `accounts[].acc` | 必填 | 账套号，3 位数字 |
| `accounts[].operator_file` | 必填 | 操作员凭证 JSON（见下文「操作员凭证文件」），必须 0600 |
| `accounts[].types` | 全部单据类型 | 要轮询的单据类型（票据不在这里，用 `sources` 的 `notes`） |
| `accounts[].sources` | `["vouchers"]` | 开哪些数据源：`vouchers`（单据，类型见 `types`）、`arap_process`（应收应付处理，类型 `ar_process`、`ap_process`）、`archives`（基础档案，类型 `archive:<档案>`）、`gl`（总账凭证，类型 `gl_voucher`）、`notes`（应收应付票据，类型 `ar_note`、`ap_note`）、`stock`（现存量，类型 `current_stock`）。<br>不含 `vouchers` 时不能写 `types`。<br>每种类型在 `status` 里各占一行，延迟、扫描、水位倒退照常检查 |
| `accounts[].archives` | 有时间戳的 32 种档案 | 开了 `archives` 时轮询哪些档案（`archives/list` 的档案名）。<br>缺省是有时间戳、能按水位增量读的那些（`batch_property`、`shipping_choice`、`pay_condition`、`voucher_rd_style`、`warehouse_inventory`、`inventory_position` 除外，要写明才开）。<br>没有时间戳的（`voucher_sign`、`project`、`project_category`、`customer_address`、`customer_invoice_company`、`customer_bank`、`vendor_bank`、`fa_card`、`operator`、`role`）按删除扫描的节奏整表比对，要写明才开；其中 `fa_card`、`operator`、`role` 数据量大或只有账套主管能读 |
| `accounts[].restored_by_tests` | `false` | 该账套是测试账套，会被测试还原（数据库快照或备份）：水位倒退是预期的，健康检查只记警告、不报不健康 |
| `timezone` | 本机时区 | 登录日期和缺省年度按哪个时区取今天：`+HH:MM` / `-HH:MM` 或 IANA 时区名（按日期取偏移，含夏令时；需要时区数据 tzdata）。无法识别时启动失败。容器的本机时区通常是 UTC，应设为 U8 服务器所在时区 |
| `poll_interval_seconds` | 30 | 轮询间隔，5–3600 |
| `page_limit` | 500 | 每页条数，1–500 |
| `delete_scan_minutes` | 30 | 删除扫描间隔，0 表示不扫（不会有 `deleted` 事件） |
| `empty_scan_confirm_max` | 50 | 删除扫描（或水位倒退后的整轮读取）为空而快照里有单据时，逐张 `vouchers/load` 确认的最多张数，0–500；0 表示不确认，空扫描一律作废（见 §2「删除」） |
| `auto_id_lag` | 500 | 应收应付处理按自增号取增量时每轮回看的最少条数，50–1000000；防止晚提交的事务占用的较小号被漏掉 |
| `gl_closed_periods` | 1 | 总账凭证除未结账月份外再比对最近几个已结账月份，0–12 |
| `backfill_events` | `false` | 首次运行是否为已有单据发 `created`；附加数据源只对状态库全新时就开着的类型生效（见 §2「首次运行」） |
| `outbox_high_water` | 100000 | 出箱积压达到这个数就暂停轮询（水位不前移，不丢变化），等发布追上 |
| `redis.url` | `redis://redis:6379/0` | `redis.*` 只用于 `publisher.kind=redis`。`redis://`、`rediss://` 或 `unix://`；不能带口令（`user:口令@` 或 `?password=` 直接报错） |
| `redis.password_file` | 空 | Redis 口令文件（0600），口令仅可存放于此 |
| `redis.stream_prefix` | `u8co:events:` | stream 名 = 前缀 + 账套 |
| `redis.maxlen` | 1000000 | stream 超过这个长度才裁剪，且只裁所有消费组都已确认的（见 §3） |
| `redis.allow_nondurable_redis` | `false` | 见 §1 |
| `publisher.kind` | `redis` | `redis`：Redis Streams；`http`：[HTTP 推送](#7-http-推送)；`stdout`：逐行打到标准输出，只用于开发调试 |
| `publisher.batch` | 100 | 每批发布条数。`kind=http` 时固定为 1，不能写 |
| `publisher.idle_seconds` | 1.0 | 出箱空闲时的检查间隔 |
| `push.url`、`push.secret_file`、`push.ca_file`、`push.timeout_seconds` | 见 §7 | 只用于 `publisher.kind=http` |
| `health.listen` | `127.0.0.1:8090` | 健康检查地址，空串关闭 |
| `allow_reseed` | `false` | 状态库是新的、但 Redis 里该账套的流已存在时，是否允许重新回填（见 §6 的「状态库丢失」一条） |

只有路径可以用环境变量覆盖：`U8CO_EVENTS_STATE`（`state_path`）、`U8CO_EVENTS_SECRET_FILE`（`bridge.secret_file`）、`U8CO_EVENTS_REDIS_PASSWORD_FILE`（`redis.password_file`）。

### 操作员凭证文件

JSON 对象，权限 0600：

| 键 | 说明 |
| --- | --- |
| `acc` | 必填。账套号，与 `accounts[].acc` 一致 |
| `operator` | 必填。U8 操作员编码，1 到 20 个字符，不含空白、控制字符、单引号、双引号、分号、反斜杠 |
| `password` | 必填。口令 |
| `year` | 可选，4 位账套库年度。省略时每次请求按 `timezone` 取当年，登录日期为今天，跨年不用改文件；写了时按该年度登录，该年过去后登录日期为当年 12 月 31 日。`archives` 数据源开了 `account` 或 `exchange_rate` 时必填（见 §2） |

## 6. 运维

- **积压。** `status` 里 `outbox_size` 持续增长说明事件发不出去（Redis 或接收地址），看日志里的「发布失败」。达到 `outbox_high_water` 后轮询暂停，恢复后自动追上。
- **发不出去的事件。** 事件按出箱顺序发，一条发不出去会挡住后面所有事件。
  - 出箱首条连续失败 3 次后改为一次只发这一条，日志（ERROR）写出它的 `event_id`、账套、类型和单据 ID；连续失败 5 次后健康检查报不健康。
  - 服务不会自动跳过或丢弃任何事件：查明原因（失败原因在日志和 `problems` 里）修好后自动继续。
- **去掉账套。** 从 `accounts` 去掉的账套不再轮询，它没发出的事件也不再发送，留在状态库里，`warnings` 写明条数；账套加回后接着发。
- **某种单据报错。** 看 `status` 的 `last_error`；该类型的水位不前移，其他类型不受影响。
  - 删除扫描的失败单独记在 `scan_error`，增量轮询成功不会清掉它，下一次扫描成功才清；扫描超过 3 倍 `delete_scan_minutes` 没成功，健康检查也会报。
  - `scan_error` 是「主键扫描没有返回任何单据」时看后半句：「仍能读取」或读取出错，查操作员的查询权限和账套；「超过逐张确认上限」，确认该类型单据确实都删了之后，临时调大 `empty_scan_confirm_max`（最大 500）让下一次扫描确认。
- **水位倒退。** 桥返回的水位比已存的小，说明 U8 库被还原到较早的备份，或凭证指向了别的库。
  - 服务整轮读取全部单据，与快照重新对比（含删除），按对比结果发事件，再用新水位继续。
  - 整轮读取未返回任何单据而快照非空时（如还原至该类单据尚未创建的时刻），按上文「删除」一节逐张确认（同一个 `empty_scan_confirm_max` 上限和规则）：均不存在方提交删除和新水位；否则本轮作废、水位不动，`last_error` 写明「水位倒退后的整轮读取没有返回任何单据」和原因。
  - 这种确认每个账套、类型每 `delete_scan_minutes` 分钟最多一次（为 0 时每 30 分钟一次；时刻只记在内存里，服务重启后先确认一次）。两次确认之间的轮询照旧整轮读取、报同一个原因（注明上次确认时间），但不调 `vouchers/load`。
  - `status` 记 `watermark_reset_at` 和「旧水位->新水位」，24 小时内健康检查报警。
  - 还原后单据的 `ufts` 可能与还原前用过的值重复，按 `event_id` 去重的消费方可能把个别事件当成重复，请人工核对该时段。
  - 应收应付处理、总账凭证按自增计数（`ident`）判断还原，之后的事件换指纹（见 §2 对应小节）；没有时间戳的档案按内容比对，不受还原影响。
  - 测试账套恢复备份后，先等一轮轮询（让服务看到还原）再继续测试，否则可能看不到变化。
- **状态库丢失。** HTTP 推送见 [§7](#7-http-推送)。Redis 发布时，状态库是新的（没有水位、快照、待发事件），而 Redis 里已经有该账套的流，多半是状态卷丢了：服务拒绝启动（`run` 和 `check` 都是退出码 4）。
  - 直接回填会丢掉上次水位之后的变化和发件箱里没发出的事件。
  - 确认接受后用 `u8co-events run --init`（或设 `allow_reseed=true`）启动一次，回填完成后去掉。
- **换年度重置。** 改凭证文件的 `year` 时：停服务，执行下面的语句（账套号按实际替换，状态库路径同 `state_path`），改 `year`，再启动。
  - 启动后首轮按新年度重新记快照，不发 `created`、`deleted`；停服务期间这两种档案的变化没有事件，消费方按需重读。
  - 其他类型和发件箱不动。只轮询这两种档案时，清完后状态库为空，按下一条「状态库丢失」处理。

  ```bash
  docker compose stop u8co-events
  docker compose run --rm -T --entrypoint python u8co-events - <<'PY'
  import sqlite3
  db = sqlite3.connect("/var/lib/u8co-events/state.sqlite3")
  with db:
      for name in ("account", "exchange_rate"):
          key = ("801", "archive:" + name)
          db.execute("DELETE FROM entity_snap WHERE account = ? AND type = ?", key)
          db.execute("DELETE FROM type_state WHERE account = ? AND type = ?", key)
          db.execute("DELETE FROM meta WHERE key = ?", ("backfill|%s|%s" % key,))
  PY
  docker compose up -d
  ```

  Windows 上用事件推送服务自带的 Python，以管理员身份执行（路径按实际安装）。订阅了这两种档案的账套，`set-events.ps1` 不接受新的 `year`，要直接改 `config\operator-801.json`：

  ```powershell
  Stop-Service u8co-events
  @'
  import sqlite3, sys
  db = sqlite3.connect(sys.argv[1])
  with db:
      for name in ("account", "exchange_rate"):
          key = ("801", "archive:" + name)
          db.execute("DELETE FROM entity_snap WHERE account = ? AND type = ?", key)
          db.execute("DELETE FROM type_state WHERE account = ? AND type = ?", key)
          db.execute("DELETE FROM meta WHERE key = ?", ("backfill|%s|%s" % key,))
  db.close()
  '@ | & "$env:ProgramData\U8Co\events\app\runtime\python.exe" - "$env:ProgramData\U8Co\events\data\state.sqlite3"
  notepad "$env:ProgramData\U8Co\events\config\operator-801.json"   # 改 year，保存后再继续
  Start-Service u8co-events
  ```

- **重建。** 需从头开始（例如更换账套）时：停止服务，删除状态库文件（连同 `-wal`、`-shm`），再重新启动。服务将按 `backfill_events` 重新回填；此前未发出的事件会丢失，删除前须先使用 `status` 确认 `outbox_size` 为 0，且 `warnings` 中无已移除账套留下的事件：`outbox_size` 不含它们。如需发出这些事件，须将账套加回 `accounts`，发完再重建。
- **操作员权限。** 事件服务的操作员须对要轮询的每种类型有查询功能权限，否则该类型每轮 403（`status` 的 `last_error`），水位不前移，其他类型不受影响。
  - 不需要的类型在 `accounts[].types` 中不写即可。
  - 部分类型要求的功能 id（满足其一即可；账套主管不受限）：

  | 类型 / 数据源 | 功能 id |
  | --- | --- |
  | `ar_bill` / `ap_bill` | `AR21101` 或 `AR0601021` / `AP21101` 或 `AP0601021` |
  | `ar_refund` / `ap_refund` | 同收款单 `AR0601031`、`AR22101` / 同付款单 `AP0601031`、`AP22101` |
  | `qm_incoming_inspect`、`qm_product_inspect` | `QM02010101`、`QM02020101` |
  | `qm_other_inspect` | `QM02060101` 或列表 `QM030601` |
  | `qm_other_check` | `QM02060201` 或列表 `QM030603` |
  | `purchase_settle` | 结算单列表查询 `PU040305` |
  | `position_adjust` | `ST010807` |
  | `ia_adjust` | 入库调整单 `IA1001` / 列表 `IA02040201`，或出库调整单 `IA1004` / 列表 `IA02040301` |
  | `inventory_price_adjust` | `SA03120202` 或列表 `SA0312020301` |
  | `sale_return_apply` | `SA03250104` 或列表 `SA03250201` |
  | `sale_quote` | `SA03000101` 或列表 `SA03000201` |
  | `archives` 中的货位、收发类别、本单位开户银行、行业分类 | `AS030Q`、`AS016Q`、`AS013Q`、`AS050Q` |
  | `archives` 中的批次档案 `batch_property` | 批次档案查询 `AS703Q`，另受存货数据权限限制 |
  | `arap_process`（`arap/process/list`） | `AR0807`、`AR060107`、`AR0503` 之一（应付同理）；读不到时看不到的批次可能被当作已取消 |
  | `stock`（`stock/current`） | `ST020107_01` |

- **部分类型的增量规则。** 来料、产品、其他报检单和其他检验单没有审批流，不发 `workflow`。
  - 采购结算单（`purchase_settle`）没有审核，只发新增、修改、删除；增量按表头 `psufts`、表体 `psdufts` 较大者，存货核算处理结算成本（表体 `bAccount` 回写）也算修改。
  - 货位调整单（`position_adjust`，表 `AdjustPVouch`）、出入库调整单（`ia_adjust`，表 `JustInVouch`）、存货调价单（`inventory_price_adjust`，表 `SA_InvPriceJustMain`）、退货申请单（`sale_return_apply`，表 `SA_ReturnsApplyMain`）、销售报价单（`sale_quote`，表 `SA_QuoMain`）只按表头 `ufts` 增量。
  - 出入库调整单的 `verified` 表示表体每行都已记账；记账只改表体、不改表头时不会触发 `verified`（期末处理自动生成的调整单是新增，照常发 `created`）。
  - 退款单（`ar_refund`、`ap_refund`）的事件同收付款单。
- **版本搭配。** 先升级桥，再升级事件服务：版本较低的桥不认识的类型每轮报错，其他类型不受影响。状态库的结构只增加表和列，旧程序能读写新程序升级过的库，回退程序时状态库原样使用（0.3.0 及更早的程序例外：状态库版本高于自己的时拒绝启动）。
- **负载。** 空闲时每轮每种单据一次列表调用；删除扫描每种单据按 `page_limit` 翻页，读的都是桥的只读线程池。附加数据源每轮（`poll_interval_seconds`）还有：
  - 应收应付处理：每侧一次增量（取水位、`IDENT_CURRENT`、读 `GL_mend`、列明细），再每个摘要期间一次摘要（未结账期间数 + 1）。
    - 每次摘要按期间扫一遍往来明细（`Ar_Detail` / `Ap_Detail`，排除单据审核行的条件用不上索引）、再读一次往来单位和 `GL_mend`；4 个未结账期间时每轮约 20 次明细表扫描，表随年度增长。
  - 总账凭证：每轮把扫描期间的凭证整体重新汇总一遍，翻页时每页都重算剩下的范围。未结账期间少时很轻；全年不结账的账套每轮要汇总全年的凭证和分录。
  - 现存量：一次增量（只读变过的行，按页）；删除扫描整表读一遍。
  - 基础档案：有时间戳的档案每种每轮一次 `archives/list`（缺省 32 种即 32 次）；没有时间戳的按删除扫描的节奏整表读。
  大账套开 `arap_process`、`gl` 前先在测试账套上看一轮的耗时，必要时调大 `poll_interval_seconds`。

## 7. HTTP 推送

`publisher.kind` 设为 `http` 时，事件服务将每个事件通过 `POST` 发送至接收地址，无需 Redis。请求按 [Standard Webhooks](https://www.standardwebhooks.com/)（对称签名 `v1`）签名，接收方可使用其现成库，亦可按以下示例自行验签。

轮询、事件内容、`event_id`、出箱和投递语义（§1）与 Redis 发布相同：至少一次，按出箱顺序逐个发送。

### 配置

```json
{
  "publisher": {"kind": "http"},
  "push": {
    "url": "https://receiver.example.com/u8co-events",
    "secret_file": "/run/secrets/u8co_push_secret",
    "ca_file": "",
    "timeout_seconds": 10
  }
}
```

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `push.url` | 必填 | 接收地址，`http` 或 `https`，可带路径和查询串；仅限 ASCII 字符，不得包含账号口令和片段。一个服务仅对应一个地址；需发往多个接收方时由接收侧自行分发，或改用 Redis |
| `push.secret_file` | 必填 | 签名密钥文件，权限要求同桥密钥文件（0600 或 0400）。内容是 `whsec_` 加 24 到 64 个随机字节的 base64 |
| `push.ca_file` | 空 | 私有证书机构的 PEM 文件。给出时只信任其中的根证书，空串用系统的根证书 |
| `push.timeout_seconds` | 10 | 连接和每次收发的超时，1–60 |

- `publisher.batch` 不能与 `kind=http` 同时写：固定每次一个事件，成功一个记一个。
- 无需配置 `redis` 节。
- `https` 地址始终校验证书和主机名。不使用系统代理环境变量。
- `http` 不加密，签名只保证来源和完整性；跨主机时用 `https`。

生成密钥（接收方用同一个值）：

```bash
python3 -c 'import base64, secrets; print("whsec_" + base64.b64encode(secrets.token_bytes(32)).decode())' > secrets/push.secret
chmod 0600 secrets/push.secret          # 容器部署时另需 chown 10001
```

检查与试发：

| 命令 | 作用 |
| --- | --- |
| `u8co-events check` | 检查配置，读密钥和 CA 文件，不发请求 |
| `u8co-events push-test` | 向 `push.url` 发一个签名的测试事件并打印结果。不读写状态库，服务运行中可以执行 |

`push-test` 的退出码：

| 退出码 | 含义 |
| --- | --- |
| 0 | 已送达：接收方应答 2xx |
| 1 | 未送达：无法连接、未发完，或接收方应答其他状态码 |
| 2 | 配置错误 |
| 7 | 结果未知：请求已发出，连接中断、超时或应答无效，接收方可能已经收到 |

测试事件的信封与其他事件相同：`type` 为 `test`，`kind` 为 `ping`，`id` 为 0，`account` 是配置里的第一个账套，`code`、`prev`、`curr` 为 `null`。

### 请求格式

| 项 | 内容 |
| --- | --- |
| 方法与地址 | `POST`，`push.url` |
| 正文 | 事件 JSON（即 §2「字段」里的 `payload`），UTF-8 |
| `Content-Type` | `application/json; charset=utf-8` |
| `User-Agent` | `u8co-events/<版本>` |
| `webhook-id` | 事件的 `event_id`，重发时不变 |
| `webhook-timestamp` | 本次发送时刻，Unix 秒 |
| `webhook-signature` | `v1,<base64(HMAC-SHA256(密钥, webhook-id + "." + webhook-timestamp + "." + 正文))>`；密钥是 `whsec_` 之后部分的 base64 解码结果 |

按规范这个头可以带多个空格分隔的签名，任一匹配即可。

应答 `2xx` 表示已送达，正文被忽略。其他状态码（含 `103` 等 `1xx`）、重定向（不跟随）、超时、连接或 TLS 错误都算失败，事件留在出箱里重发。

### 接收方

1. 使用收到的原始字节验签（切勿先解析再序列化），比较使用常数时间函数。
2. `webhook-timestamp` 与本机时间偏差超过 5 分钟时拒绝，双方时钟须保持同步。
3. **事件落盘后立即应答 `2xx`，再异步处理。** 处理缓慢或处理失败不应阻塞发送方：后续事件均排在该条之后。
4. 按 `webhook-id` 去重：同一个事件可能收到不止一次，重复的也应答 `2xx`。

Python（只用标准库，收件箱是一个 SQLite 表，`webhook_id` 为主键）：

```python
import base64
import hashlib
import hmac
import os
import sqlite3
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

with open(os.environ["PUSH_SECRET_FILE"], encoding="ascii") as handle:
    KEY = base64.b64decode(handle.read().strip().removeprefix("whsec_"))
DATABASE = os.environ.get("INBOX_DB", "inbox.sqlite3")
TOLERANCE_SECONDS = 300
MAX_BODY = 1024 * 1024


def verified(headers, body: bytes) -> bool:
    message_id = headers.get("webhook-id", "")
    timestamp = headers.get("webhook-timestamp", "")
    try:
        if abs(time.time() - int(timestamp)) > TOLERANCE_SECONDS:
            return False
    except ValueError:
        return False
    content = f"{message_id}.{timestamp}.".encode() + body
    expected = "v1," + base64.b64encode(hmac.new(KEY, content, hashlib.sha256).digest()).decode()
    signatures = headers.get("webhook-signature", "").split()
    return any(hmac.compare_digest(item.encode(), expected.encode()) for item in signatures)


def store(message_id: str, body: bytes) -> None:
    db = sqlite3.connect(DATABASE, timeout=5)
    try:
        with db:  # 提交后才返回
            db.execute("INSERT OR IGNORE INTO inbox(webhook_id, body) VALUES (?, ?)", (message_id, body))
    finally:
        db.close()


class Receiver(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"  # 保持连接
    timeout = 120

    def do_POST(self) -> None:
        length = int(self.headers.get("Content-Length", 0))
        if not 0 < length <= MAX_BODY:
            self.close_connection = True
            return self.reply(413)
        body = self.rfile.read(length)
        if not verified(self.headers, body):
            return self.reply(401)
        store(self.headers["webhook-id"], body)
        self.reply(200)

    def log_message(self, format: str, *args: object) -> None:
        pass  # 缺省日志带整个请求行，地址里的令牌会写进日志

    def reply(self, status: int) -> None:
        self.send_response(status)
        self.send_header("Content-Length", "0")
        self.end_headers()


if __name__ == "__main__":
    db = sqlite3.connect(DATABASE)
    db.execute("CREATE TABLE IF NOT EXISTS inbox(webhook_id TEXT PRIMARY KEY, body BLOB, done INTEGER DEFAULT 0)")
    db.close()
    ThreadingHTTPServer(("127.0.0.1", int(os.environ.get("PORT", "8080"))), Receiver).serve_forever()
```

处理程序另行读取 `done = 0` 的行，按 `rowid` 顺序处理后置 `done = 1`。行要保留一段时间，用来识别重发。

C#（.NET 6 以上，`Microsoft.NET.Sdk.Web` 项目（开启 `ImplicitUsings`，模板缺省）的 `Program.cs`；收件箱是一个目录，每个事件一个文件）：

```csharp
using System.Security.Cryptography;
using System.Text;

var secret = File.ReadAllText(Environment.GetEnvironmentVariable("PUSH_SECRET_FILE")!).Trim();
var key = Convert.FromBase64String(secret.Substring("whsec_".Length));
var inbox = Directory.CreateDirectory("inbox").FullName;
var gate = new object();

var app = WebApplication.CreateBuilder(args).Build();

app.MapPost("/u8co-events", async (HttpRequest request) =>
{
    using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer);
    var body = buffer.ToArray();
    var id = request.Headers["webhook-id"].ToString();
    var timestamp = request.Headers["webhook-timestamp"].ToString();
    var signatures = request.Headers["webhook-signature"].ToString();
    if (!Verified(key, id, timestamp, signatures, body))
        return Results.StatusCode(401);
    Store(id, body);
    return Results.Ok();
});

app.Run();

static bool Verified(byte[] key, string id, string timestamp, string signatures, byte[] body)
{
    if (!long.TryParse(timestamp, out var sent))
        return false;
    var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - sent;
    if (age > 300 || age < -300)
        return false;
    var content = Encoding.UTF8.GetBytes($"{id}.{timestamp}.").Concat(body).ToArray();
    using var hmac = new HMACSHA256(key);
    var expected = Encoding.ASCII.GetBytes("v1," + Convert.ToBase64String(hmac.ComputeHash(content)));
    return signatures.Split(' ').Any(item =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(item), expected));
}

// 处理程序读 *.json，处理完改名为 *.done（不要立即删除，用来识别重发）。
void Store(string id, byte[] body)
{
    var pending = Path.Combine(inbox, id + ".json");
    lock (gate)
    {
        if (File.Exists(pending) || File.Exists(Path.Combine(inbox, id + ".done")))
            return;
        var temporary = Path.Combine(inbox, id + ".tmp");
        using (var file = File.Create(temporary))
        {
            file.Write(body, 0, body.Length);
            file.Flush(true);
        }
        File.Move(temporary, pending);
    }
}
```

两个示例仅演示验签、落盘和去重；正式使用时应替换为生产数据库（以 `webhook-id` 作为唯一键），并部署在 HTTPS 之后。

### 发不出去的事件

接收方持续不应答 `2xx` 时（停机、验签失败、时钟偏差超过 5 分钟、证书不受信任等）：

- 首条事件按 1 秒起、每次加倍、最长 60 秒的间隔持续重试；后续事件排队等待，不跳过、不丢弃，亦无手工跳过命令。
- 连续失败 3 次后日志（ERROR）写出它的 `event_id`、账套、类型和单据 ID；连续 5 次后 `/healthz` 返回 503。日志和 `problems` 里只有状态码或错误类别，不含地址、密钥和应答正文。
- 出箱达到 `outbox_high_water` 后暂停轮询。
- 修好接收方（或改正配置并重启）后自动接着发。

事件逐个发送、等到应答才发下一个，积压时的速度取决于接收方的应答时间。

### 状态库丢失

HTTP 推送没有可以对照的事件流：状态库是空的时候照常启动，从当时的状态开始记（`allow_reseed`、`--init` 不起作用）。

- 丢失期间的变化（含删除）和出箱里没发出的事件不会再发。
- 要让现有数据重新发一遍时设 `backfill_events=true`（见 §2「首次运行」）：现有单据按新增事件发送，接收方按下表的键覆盖更新。
- 状态库仍须放在持久卷上。

同一条数据的键因数据源而异（`id` 在不同账套间会重复，档案和总账凭证的 `id` 恒为 0）：

| 数据源 | 键 |
| --- | --- |
| 单据、票据 | `account` + `type` + `id` |
| 应收应付处理 | `account` + `type` + `style` + `code`（处理号） |
| 基础档案 | `account` + `type` + `code` |
| 总账凭证 | `account` + `year` + `period` + `sign` + `no` |
| 现存量 | `account` + `type` + `id`（现存量行主键） |

`style`、`year`、`period`、`sign`、`no` 在 `curr` 里，`curr` 为 `null` 时在 `prev` 里。重发判断仍按 `event_id`。
