# 接收单据事件（HTTP 推送）

事件服务轮询 U8 的变化，将每个事件以 `POST` 推送至接收地址。它由部署方安装和配置（`publisher.kind=http`、`push.url`、`push.secret_file`），不属于接口本身：未安装时请联系部署方。配置与完整接收程序见 <https://12dora.github.io/U8-ERP-CO-API/events.md#7-http-推送>。

## 接收方必须做到

1. 用收到的**原始字节**验签，再解析 JSON。
2. `webhook-timestamp` 偏差超过 5 分钟的拒绝。
3. **先落盘，立即答 `2xx`，之后再处理**：事件按顺序发送，接收方未应答时后续事件将排队等待。
4. 按 `webhook-id` 去重：投递至少一次，重复的也答 `2xx`。
5. 密钥（`whsec_` 开头）从文件或密钥库读，不写进代码。启动时检查：前缀、严格的 base64、解码后 24 到 64 字节，不合格就不启动；空密钥会让任何人都能伪造签名。

验签函数：Python 见 [u8co_example.py](u8co_example.py) 的 `push_key`（启动时）和 `verify_push`，C# 见 [csharp/WebhookVerifier.cs](csharp/WebhookVerifier.cs)。签名是 `v1,base64(HMAC-SHA256(密钥, webhook-id.webhook-timestamp.正文))`，密钥是 `whsec_` 之后部分的 base64 解码；也可以用 [Standard Webhooks](https://www.standardwebhooks.com/) 的现成库。

## 事件内容

```json 响应
{"event_id": "3f9a…", "account": "801", "type": "sale_order", "id": 1000123, "code": "0000000123",
 "kind": "verified", "ufts": "123456789", "detected_at": "2026-01-15T01:02:03Z",
 "prev": {"verified": false, "closed": false, "red": false, "verifier": null, "closer": null},
 "curr": {"verified": true, "closed": false, "red": false, "verifier": "张三", "closer": null}}
```

- 事件只带状态摘要。要单据内容就用 `type`、`id` 调 `vouchers/load`，带明确的 `year` 和 `date`。
- 事件里有账套，没有年度：同一个 `id` 在别的年度库里是别的单据。接收程序的设置里按账套写明事件服务监视的年度库和登录日期（问部署方），没有设置的账套不处理，停下告诉用户。
- `kind`：`created`、`modified`、`verified`、`unverified`、`closed`、`opened`、`workflow`、`deleted`。删除靠定期扫描发现，可能晚几十分钟。
- 只保证同一张单据的事件按顺序到达。处理要能重复执行。
- 事件有延迟（轮询间隔，缺省 30 秒），不能当作实时锁。
- 由集成程序自身写入的变化同样会推回，须避免「收到事件后再次写入」的循环。
