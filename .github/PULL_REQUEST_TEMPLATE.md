<!-- 请用中文或英文写明改动和依据。Describe the change and how it was verified. 动手前请读 CONTRIBUTING.md。 -->

## 改动

## 依据与验证

- 验证方式（离线测试、测试账套上的步骤和结果）：
- U8 版本与补丁、Windows 版本：

## 确认

- [ ] 不含真实业务信息（名称、编码、单据号、金额、账套号、服务器地址、口令、密钥），示例用占位值。
- [ ] 现有路由、字段、错误码、配置键和缺省值的名称与含义不变；有破坏性改动时已在上面写明。
- [ ] `bash scripts/check-quality.sh --changed` 通过，相关测试通过。
- [ ] 写操作只在测试账套上试过，调用 U8 自己的组件；新的 U8 行为已记入 `docs/u8-notes.md`。
- [ ] 文档和 `CHANGELOG.md` 已更新。
