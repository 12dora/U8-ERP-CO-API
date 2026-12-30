# 常见问题

### 本项目是否为用友官方项目？

否。本项目与用友网络科技股份有限公司无关联，亦未获其认可或赞助。「用友」「U8」「U8+」为用友网络科技股份有限公司商标，文中提及仅用于说明兼容对象。

### 许可是否允许此类调用？是否需要购买 OpenAPI / EAI 许可？

无需购买 OpenAPI 或 EAI 接口许可，本项目不调用另行校验此类许可的组件。本项目仅调用已安装的 U8 业务组件，不包含亦不分发任何 U8 程序；经组件登录同样占用 U8 许可点数。

**可调通不等于许可允许。** 是否允许此类集成以 U8 许可合同为准，使用前请核对合同或咨询用友及实施服务商，由使用方自行决定并承担责任。

### 支持哪些 U8 版本？

本项目在 U8+ V18.0 上开发并测试。其他版本的状态、使用前检查及兼容报告方法见 [版本兼容性](compatibility.md)。

### 可否不经 API 服务、直接连接 U8 连接服务？

可以。通过 `python -m co.client.u8co_client` 可直接调用 U8 连接服务（[Python 客户端](client.md)、[架构](architecture.md)）。但 U8 连接服务仅校验连接密钥与来源 IP，不提供调用方身份、读写分级、写入策略与限流；面向多个业务系统时应部署 API 服务。

### 无身份提供方时如何认证？

API 服务内置调用方密钥，通过管理工具或 `u8co keys create` 签发，支持限定读写权限、账套、操作员、来源地址与到期时间，停用后数秒内生效（[调用方认证](authentication.md#caller-keys)）。调用方密钥可用于正式环境，也可与 OIDC 同时启用。

### 调用方密钥遗失或泄露如何处理？

服务仅保存密钥摘要，无法找回原文。遗失时执行轮换生成新密钥，泄露时先停用再新建，详见 [调用方认证](authentication.md#caller-keys)。

### 操作员口令存储于何处？

口令不落盘，不写入日志和审计。调用方每次请求携带 U8 操作员编码与口令，API 服务加密后转发给 U8 连接服务，解密后仅用于本次登录；内存连接缓存机制见 [架构](architecture.md)。

### 权限由哪一方判定？

分两层判定（[权限](guide/permissions.md)）：

- **API 服务**：判定令牌权限（读、写、经营管理）、账套白名单、只读账套与写入策略。
- **U8 连接服务与 U8 业务组件**：以请求中的操作员登录 U8，读取按功能、记录与字段权限过滤，写入前按 [`writePermission`](configuration.md#write-permission) 检查功能权限。

### 如何开放新账套？

- **Windows**：在管理工具「账套与访问」页添加账套，保存后按提示重启服务（[开放更多账套](getting-started.md#more-accounts)）。
- **Linux**：执行 `sudo u8co setup --accounts <账套列表>`，并在 U8 连接服务侧同步开放。
- 仅需读取的账套加入只读名单；需写入的正式账套须配置写入策略，并先在测试账套验证。

### 审批是否向移动端推送？

缺省不推送。在 U8 连接服务 `config.json` 中设置 `"mobilePush": true` 后，经本服务的审批正常推送至 U8 移动审批（[配置参考](configuration.md)）。

### 常见错误码如何处理？

- **连接密钥或来源 IP 不符**：`/v1/co/health` 返回 HTTP 200 且 `bridge` 为 `refused`，并非 503 `unavailable`（[健康检查](ref/system/health.md)）。
- **504 `outcome_unknown`**：请求已送出但未获确定结果（普通任务超时、长时任务超时或网络中断），写入可能已生效，先查 `idempotency/get` 或读回单据核对，详见 [错误码](guide/errors.md#retry)。
- **409 `state_mismatch`**：单据已处于目标状态或并发校验不符，查看 `message` 与单据现状，详见 [错误码](guide/errors.md#codes)。
- **422 `login_failed`**：U8 拒绝登录（口令、年度、操作员或应用服务器配置有误），详见 [错误码](guide/errors.md#codes)。
- **503 `com_unavailable` / `u8_unavailable`**：U8 COM 组件未注册或 U8 自身服务异常，须在 U8 应用服务器排查，详见 [错误码](guide/errors.md#codes)。
- **403 `feature_disabled` / `test_account_only` / `account_read_only`**：第二级写入未启用、非测试账套或账套处于只读名单，详见 [错误码](guide/errors.md#codes)。
