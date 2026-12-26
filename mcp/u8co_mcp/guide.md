# U8 CO 使用指南

账套、操作员、口令由本服务注入，body 里不要写。year、date 缺省为配置年度和今天，可覆盖（跨年度两个一起给）。

## 写入流程
1. 解析：u8_resolve 将客户、存货、部门等名称解析为编码。仅 exact 可直接使用；ambiguous / partial 先请用户确认；none 不要猜测。
2. 查结构：u8_describe type=<单据类型>（可加 op=update / op=generate source=<来源>）查看操作、field_refs 与 fields（当前账套模板的中文名 label、类型、必填、枚举值）；archive=<档案>、gl=true 同理；route=<路由> 查看请求体结构。
3. 预演：u8_write dry_run=true。mode=rollback 为 U8 实际执行后回滚；validate 仅前置校验（warnings 含 validate_only）。将 docs 提交用户确认。
4. 写入：同 body，dry_run=false。正式写入返回 idempotency_key，请记录留存。
5. 核对：u8_read vouchers/load（或 gl/vouchers/load、archives/get）核对结果。

## 出错
- 结果 isError=true 时查看 error.code、error.field（出错字段路径，如 lines.0.cinvcode）和 error.hint。
- retryable=true（busy、rate_limited、u8_license_full 等）：按 retry_after 秒后重试。
- 504 outcome_unknown：写入可能已经生效，不要直接重试：用 u8_idempotency_get（同一 route 和 key）查询，或先读取核对。
- 重试时携带原 idempotency_key，服务仅执行一次；同一个 key 不能用于不同的请求。
- state_mismatch：先 load 查看单据当前状态。
- ia/post、ia/period_end 和经过存货核算的 periods/close（module=ia 或 through）耗时可能数分钟，本服务按 long_timeout_s（缺省 1000 秒）等待，勿中途重试；先 dry_run 查看 detail.counts；拒绝时 error.detail 可能有补充（如 uncosted）。

## 应收应付处理
- arap/transfer、merge、red_offset、exchange_gain、bad_debt 返回处理号 cancel_no：取消用 arap/process/cancel（汇兑损益用 exchange_gain/cancel），制单用 arap/process/voucher。汇兑损益、bad_debt 默认关闭（403 feature_disabled），启用后仅限测试账套（403 test_account_only）；汇兑损益制单须提供 pl_code。

## 读取
- 查询单据：u8_read vouchers/search（type 加 code_like、partner、dept、inventory、date_from/date_to、verified、settled 等条件；表头自定义项用 defines，如 {"define1": {"like": "…"}}）。销售发票 code_like 也匹配数电发票号。
- 批量：vouchers/load_many（ids 最多 20，COM 读取的类型最多 5）、archives/get_many（codes 最多 20）；单项失败写在该项的 error 里；fields 投影时每项仍保留 id / code / error。
- u8_read 缺省 compact=true（去掉空值）。fields 只取需要的字段，如 fields=head.ccode,lines.cinvcode。
- 列表翻页：上一页的 next 作下次 body 的 after。meta 很大，查结构用 u8_describe。
- 兼容性自检：compat/status 不登录，body 只可带 detail=true；compat/check 查本账套，须账套主管；drift 为差异。
