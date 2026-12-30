# api

U8+ CO 接口的 HTTP 服务（`u8co-api`，FastAPI）：对外发布 `/v1/co/*` 与 OpenAPI 文档，完成调用方认证、读写分级、账套白名单与限流，并签名调用 U8 连接服务。

- 部署入口：[部署总览](../docs/getting-started.md) · [Linux 部署](../docs/linux.md) · [手动安装](../docs/manual-install.md#api)
- 配置与样例：`.env.example`、`compose.example.yml`、`trust.example.json`、`Dockerfile`
- 参考文档：[配置参考](../docs/configuration.md) · [调用方认证](../docs/authentication.md) · [请求约定](../docs/guide/conventions.md) · [接口目录](../docs/ref/)
- 单元测试：见 [测试说明](../docs/testing.md)。
