---
title: 幂等记录查询
summary: 按幂等键查第一次写请求的结果、判定是否已在 U8 执行，用于结果未知时核对。
---

带幂等键的写请求，桥记录第一次请求的结果。收到 504 `outcome_unknown` 或连接中断后，先查第一次的结果，再决定是否重发。幂等键的规则见 [写入](../../guide/writes.md#idempotency)。

## 查询 {#get}

按原请求的路径和 `Idempotency-Key` 查桥上的幂等记录。

```op
POST idempotency/get
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…",
 "path": "/v1/co/vouchers/create", "key": "6f1c2a0e-3b7d-4c52-9a55-0d8f3e1b2a47"}
```

```json 响应
{"ok": true, "found": true, "state": "ok", "status": 200, "created_utc": "2026-09-29T08:00:00Z",
 "response": {"ok": true, "type": "sale_order", "id": 1000004, "code": "0000000004"}}
```

响应字段：

| 字段 | 说明 |
| --- | --- |
| `found` | 记录在不在。没有或已过期是 `{"ok":true,"found":false}`，HTTP 200 |
| `state` | `ok`（第一次成功）、`outcome_unknown`（结果未知，要按业务内容核对）、`in_flight`（第一次还在执行） |
| `status` | 第一次请求的 HTTP 状态。经 API 时是 API 会返回的状态（桥的 500 对应 502 等） |
| `created_utc` | 第一次请求到达的时间（UTC） |
| `response` | 第一次的响应体，`in_flight` 时没有。经 API 时非 2xx 的响应转换为 API 错误体 `{"error":{…}}`，见 [错误码](../../guide/errors.md) |

- 读路由；登录正常校验，不调用业务组件、不进写闸门、不加单据锁。只读账套上写路由一律被拒绝，但仍可用本接口查询以前的结果。
- 记录绑定操作员和调用方：只有第一次请求的 U8 操作员（去空格、不分大小写）和同一信任项、同一客户端查得到，其他人（即使同一令牌、同一账套）得到 `found: false`。
- `found: false` 不等于「没有写入」：第一次请求没带幂等键、或以不占用键的结果结束时也查不到。`state` 为 `outcome_unknown` 时仍要按业务内容核对。
- 成功的记录保留 24 小时，结果未知的保留 72 小时，见 [写入](../../guide/writes.md#idempotency)。
- 客户端命令：`idem-get`。


### 请求字段 {#fields}

公共字段之外：

| 字段 | 说明 |
| --- | --- |
| `path` | 第一次请求的 API 路径，须是写路由，如 `/v1/co/vouchers/create`、`/v1/co/gl/vouchers/void`、`/v1/co/arap/writeoff`；读路由 400（`field` 为 `path`）。`/v1/co/intercompany/generate_buyer` 按买方桥上 `vouchers/generate` 的记录查 |
| `key` | 第一次请求头 `Idempotency-Key` 的值 |

直接调桥时，请求体是 `route`（写路由的桥路径，否则 400、`field` 为 `route`）、`idempotency_key`、可选 `caller`（缺省 `direct`）。

<details markdown="1"><summary>U8 实现</summary>

- 登录子系统跟原路由走：`/u8co/v1/gl/` 下的路由按 `GL`，其余按 `AS`。
- API 将 `path` 转换为桥路径 `route`，加上 `idempotency_key` 和 `caller` 转给桥。

</details>

## 判定 {#status}

按幂等键判定原写请求是否已在 U8 执行，只答四种结果之一；答「未执行」时同时封存这个键。

```op
POST idempotency/status
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…",
 "route": "/v1/co/vouchers/create", "key": "6f1c2a0e-3b7d-4c52-9a55-0d8f3e1b2a47"}
```

```json 响应
{"ok": true, "state": "executed", "source": "ledger", "atomic": true, "doc_kind": "sale_order",
 "doc_id": "1000004", "doc_code": "0000000004", "doc_exists": true, "created_at": "2026-09-29T08:00:00Z"}
```

| `state` | 含义 |
| --- | --- |
| `executed` | 已执行 |
| `not_executed` | 没有执行，且键已封存（`fenced: true`）：之后带这个键的写请求一律 409 `key_fenced`、不执行，可换新键重发 |
| `in_flight` | 原请求还在执行，稍后再查 |
| `indeterminate` | 无法判定，`reason` 说明原因；按业务内容人工核对 |

响应字段（除 `ok`、`state` 外，没有值的省略）：

| 字段 | 说明 |
| --- | --- |
| `reason` | `indeterminate` 的原因，见下表 |
| `source` | `executed` 的依据：`ledger` 台账行；`file` 只有当时的幂等记录 |
| `fenced` | `not_executed` 时为 `true` |
| `atomic` | `executed` 时：`true` 表示台账行与单据在同一事务里提交 |
| `doc_kind`、`doc_id`、`doc_code` | `executed` 时的单据种类、主键、编号（知道时） |
| `doc_exists` | 单据当前是否仍存在；种类不认识或无法查询时省略 |
| `body_sha` | 原请求业务内容的摘要 |
| `route` | 执行时的路径（如 `/v1/co/vouchers/create`） |
| `created_at` | 台账行的写入时间（UTC） |
| `status`、`response` | 当时的成功记录仍保留时：原请求的 HTTP 状态和成功响应 |

| `reason` | 含义 |
| --- | --- |
| `nonatomic` | 开始执行过、结果不明（如 U8 组件自行提交的路由） |
| `ledger_unavailable` | 台账不可用 |
| `store_unavailable` | 无法读取幂等记录 |
| `outcome_unknown` | 当时结果未知 |
| `orphaned` | 执行中服务中断 |
| `fence_broken` | 已封存又出现执行记录，需人工核对 |

- 带幂等键的写请求在桥的台账记一行，与 U8 单据同一事务提交或回滚；U8 组件自行提交的路由先占位，结果明确后再改。台账是与账套库同一实例上的独立库，建库、权限和关闭方法见 [配置参考](../../configuration.md#idem-ledger)。
- 台账没有记录时按 `route` 查当时的幂等记录：成功记录答 `executed`（`source: file`），结果未知或中断答 `indeterminate`；两者都没有才封存并答 `not_executed`。台账启用前发出的键应先用[查询](#get)核对。
- 按调用方和账套区分，不按操作员：同一调用方换了操作员也查得到。
- 与同键写请求互斥：判定期间到达的写请求等判定结束（不超过它的截止时间，超时 503）。
- 台账行保留 `idemLedgerKeepDays` 天（缺省 180）。
- 台账不可用时带幂等键的写请求返回 503 `ledger_unavailable`、不执行。

## 台账排序规则迁移 {#ledger-migration}

台账表 `dbo.co_idem_mark` 的主键三列须为 `Latin1_General_BIN2` 排序规则（幂等键区分大小写）。已有表的排序规则不符时，桥按台账不可用处理。台账是判定原请求是否已执行的依据，禁止删除或清空，须按以下步骤迁移：

1. 停止使用该台账库的全部 U8 连接服务。
2. 备份台账库并校验备份：
   - `BACKUP DATABASE [U8CoLedger] TO DISK = N'<备份文件>' WITH COPY_ONLY, CHECKSUM;`
   - `RESTORE VERIFYONLY FROM DISK = N'<备份文件>' WITH CHECKSUM;`
3. 由 DBA 执行以下脚本，在单事务内复制全部行至新表，核对行数一致后改名，原表保留为 `co_idem_mark_old`（任一步失败即整体回滚）：

```sql
USE [U8CoLedger];
SET XACT_ABORT ON;
BEGIN TRANSACTION;
CREATE TABLE dbo.co_idem_mark_new (
  caller nvarchar(200) COLLATE Latin1_General_BIN2 NOT NULL, acc nvarchar(16) COLLATE Latin1_General_BIN2 NOT NULL,
  idem_key nvarchar(128) COLLATE Latin1_General_BIN2 NOT NULL, state varchar(16) NOT NULL, route nvarchar(64) NULL,
  body_sha char(64) NULL, doc_kind nvarchar(32) NULL, doc_id nvarchar(64) NULL, doc_code nvarchar(64) NULL,
  created_utc datetime2 NOT NULL, CONSTRAINT pk_co_idem_mark_bin2 PRIMARY KEY (caller, acc, idem_key));
INSERT INTO dbo.co_idem_mark_new (caller, acc, idem_key, state, route, body_sha, doc_kind, doc_id, doc_code, created_utc)
SELECT caller, acc, idem_key, state, route, body_sha, doc_kind, doc_id, doc_code, created_utc
  FROM dbo.co_idem_mark WITH (TABLOCKX, HOLDLOCK);
IF (SELECT COUNT_BIG(*) FROM dbo.co_idem_mark_new) <> (SELECT COUNT_BIG(*) FROM dbo.co_idem_mark)
BEGIN
  ROLLBACK TRANSACTION;
  RAISERROR(N'行数不一致，没有做任何改动', 16, 1);
  RETURN;
END;
EXEC sp_rename N'dbo.co_idem_mark', N'co_idem_mark_old';
EXEC sp_rename N'dbo.co_idem_mark_new', N'co_idem_mark';
CREATE INDEX ix_co_idem_mark_created ON dbo.co_idem_mark (created_utc);
COMMIT TRANSACTION;
SELECT (SELECT COUNT_BIG(*) FROM dbo.co_idem_mark) AS new_rows, (SELECT COUNT_BIG(*) FROM dbo.co_idem_mark_old) AS old_rows;
```

4. 配置了 `sql.json` 时，对新表重新授权：`GRANT SELECT, INSERT, UPDATE, DELETE, VIEW DEFINITION ON dbo.co_idem_mark TO [<login>];`。
5. 确认 `new_rows` 与 `old_rows` 一致后启动服务。`co_idem_mark_old` 与备份至少保留 `idemLedgerKeepDays` 天。
