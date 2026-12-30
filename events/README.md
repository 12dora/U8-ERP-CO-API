# events

单据事件服务（`u8co-events`）：只读轮询 U8 连接服务，将单据、票据、应收应付处理、总账凭证、基础档案和现存量的变化写入 Redis Streams，或以签名 HTTP 请求推送至接收端（无需 Redis）。

- 与 API 服务同机部署：见 [Linux 部署 — 单据事件服务](../docs/linux.md#events)。
- 独立容器部署：参考 `compose.example.yml`、`config.example.json`、`Dockerfile`。
- 事件格式、配置与运维：见 [单据事件](../docs/events.md)；HTTP 推送见 [§7 HTTP 推送](../docs/events.md#7-http-推送)（试发执行 `u8co-events push-test`，需配置文件中 `publisher.kind = "http"`）。
- 单元测试：见 [测试说明](../docs/testing.md)。
