# 部署

系统由两个服务组成：桥（安装程序和管理工具中称「U8 连接服务」）安装于 U8 应用服务器，负责登录 U8 并执行读写；API 服务对外发布 `/v1/co/*`，可与桥同机部署，也可安装于其他 Windows 或 Linux 计算机。

本文说明部署方式的选择、环境要求、部署后的核对和账套准备。**先只开放测试账套，不要在正式账套上试验写入。**

## 选择部署方式 {#choose}

| 方式 | 适用 | 说明 |
| --- | --- | --- |
| Windows 安装程序 | 桥和 API 服务都在 Windows 上，或只在 Windows 上安装桥 | [Windows 安装与运维](windows.md) |
| Docker | API 服务和单据事件服务在 Linux 上；桥仍在 Windows 上安装 | [Linux 部署](linux.md) |
| 脚本或源码 | 从源码编译、自动化部署、按账套分流到多个桥 | [用脚本安装](manual-install.md) |

没有 U8 时，可以用模拟桥试用接口，见 [开发](development.md#start)。

## 环境要求 {#requirements}

| 项 | 要求 |
| --- | --- |
| U8 | 已授权的 U8+ 安装。本项目在 U8+ V18.0 上开发和测试，其他版本未经验证；环境检查识别出其他版本或无法识别版本时仅作提示，不阻止安装、启动和写入。使用前请核对 U8 许可是否允许此类集成（[常见问题](faq.md)） |
| 测试账套 | 一个专用测试账套，与正式账套隔离 |
| 桥所在主机 | 安装了 U8 应用服务器组件的 Windows Server（或安装了同版本 U8、可创建 U8 业务 COM 组件的 Windows 主机） |
| .NET Framework | 4.8（注册表 `Release` ≥ 528040）。编译使用系统自带的 `C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe`，无需安装 SDK |
| 位数 | 桥为 32 位（`/platform:x86`），因为 U8 业务组件是 32 位进程内 COM |
| PowerShell | 64 位的 Windows PowerShell 5.1 或 PowerShell 7 |
| 服务账号 | LocalSystem。服务没有桌面，U8 若弹出交互对话框，工作线程会被卡住，由看门狗处理（[架构](architecture.md)「超时和看门狗」） |
| 网络 | 桥监听一个 TCP 端口（缺省 18089），只对 API 服务主机开放。桥使用 HTTP，必须放在受信任的网段（[安全](../SECURITY.md)） |
| 数据库 | 缺省使用 U8 登录给出的连接串，无需另建登录。使用专用 SQL 登录见 [配置参考](configuration.md)「sql.json」，不能是 `sa`。带幂等键的写请求另用一个独立的[台账库](manual-install.md#幂等台账库) |
| U8 服务 | U8 自身的服务须在运行。生产订单审核另需生产制造服务 `U8MPool` |
| API 服务主机 | Windows 服务方式（自带 Python）、Docker，或 Python 3.12 以上（使用 [uv](https://docs.astral.sh/uv/)）；能访问桥的端口 |
| 身份提供方 | 可选，见 [调用方认证](authentication.md)。使用时须是支持 client credentials 的 OIDC 提供方，API 主机能访问它的 JWKS |

切勿将安装包放置于 U8 安装目录或 U8 所在的非系统盘，安装脚本会拒绝在该位置写入文件。

## 调用方认证 {#auth}

API 服务的每个请求都要带令牌。有两种：API 服务签发的调用方密钥，或身份提供方签发的 OIDC 访问令牌，可以同时使用。安装程序和 `u8co-api setup` 都能创建第一个调用方密钥。选择、设置、轮换和停用见 [调用方认证](authentication.md)。

## 部署后核对 {#verify}

在 API 服务主机上执行。端口缺省为 8080（Docker、源码）或 18090（Windows）；配置了 HTTPS 时用证书上的名称访问 `https://`。

```bash
curl -s http://127.0.0.1:8080/healthz

TOKEN=$(cat ~/.config/u8co/api-token)          # 调用方密钥或 OIDC 访问令牌
curl -s -H "Authorization: Bearer $TOKEN" http://127.0.0.1:8080/v1/co/health
```

`/healthz` 不需要令牌，应返回 `"configured": true` 和 `"bridge": "ok"`。`/v1/co/health` 另列出复现写入开关（`replicated_writes`）、只读账套和各分流桥的状态，字段见 [健康检查](ref/system/health.md)。

| 结果 | 原因 |
| --- | --- |
| 401 `unauthorized` | 调用方密钥未知、无效、已停用、已到期或来源地址不符，原因见 API 审计行的 `auth_reason`；OIDC 令牌的 `iss` / `aud` 不在信任配置中，或签名、`kid`、算法、有效期无效 |
| 403 `forbidden` | 密钥或令牌无权限，或仅具只读权限却调用了写路由 |
| 403 `account_not_allowed` | 账套不在 `U8CO_ACCOUNTS`、密钥的 `accounts` 或令牌的 `accounts_claim` 中；由桥返回时，账套不在桥的 `allowedAccounts` 中 |
| 403 `account_read_only` | 账套在只读账套名单中，却调用了写路由 |
| 503 `unavailable` | 桥地址或密钥未配置、无法连接桥，或双方密钥不一致 |
| 422 `login_failed` | 登录检查时 U8 拒绝了登录，`message` 为 U8 原文 |

核对通过后，按 [快速开始](guide/quickstart.md) 在测试账套上完成登录检查、读取、预演和第一次写入。

## 开放更多账套 {#more-accounts}

Windows 上在[管理工具](guide/manager.md)的「账套与访问」「写入控制」页操作，两端一起修改并重启。Docker 部署和手工维护配置时：

- **新增账套：** 在桥 `config.json` 的 `allowedAccounts` 和 API 的 `U8CO_ACCOUNTS` 中都加上，然后重启两端。
- **只读开放：** 只读取的账套先放进桥的 `readOnlyAccounts` 和 API 的 `U8CO_READONLY_ACCOUNTS`，再加入白名单（[配置参考](configuration.md)「只读账套」「只读例外」）。
- **写入策略：** 开放写入的正式账套配置写入策略文件（桥 `writePolicyFile`、API `U8CO_WRITE_POLICY_FILE`），按账套、单据类型和操作逐项放行；先按「预演检查清单」「开放检查清单」逐项核对。
- **复现写入：** 结账、存货核算、期初等第二级写入缺省关闭，开启后也只对 `testAccounts` 中的测试账套开放；正式账套上在 U8 客户端中完成这些操作，不要放进 `testAccounts`（[已知限制](limitations.md)「写入分级」）。

配置项见 [配置参考](configuration.md)，分级和风险见 [已知限制](limitations.md)。

## 账套准备 {#account-setup}

新建或引入的账套可能缺补丁、年度、日历或基础配置，写入会因此失败。账套体检 `reports/account_readiness`（读路由，十项检查全是 `SELECT`，正式账套上也可以执行）逐项给出状态和修复提示，每项的 `docs_anchor` 指向本节对应的小节。

原则：**U8 能做的在 U8 中做。** 建立年度账、系统启用、工作日历、审批流设计、单据编号设置都有界面。修改数据库前，请 DBA 对相关库做 `COPY_ONLY` 完整备份；每做完一步再执行一次体检，确认对应项变为 `ok`。

### 执行体检

体检需要登录 U8，登录日期须落在账套已建的年度内。新账套只有启用年度时，用启用年度的最后一天登录：

用[命令行](client.md)执行：

```bash
python3 -m co.client.u8co_client report-account-readiness --acc 801 --year 2026 --operator op001 --date 2026-12-31
```

或经 API `POST /v1/co/reports/account_readiness`，请求体只有公共字段，可选 `as_of`（`yyyy-MM-dd`，检查年度和日历时使用的日期，缺省为登录日期）。

功能权限：账套主管，或有总账「结账」`GL1512`、「凭证整理」`GL0202` 的操作员。响应：

```json
{"ok": true, "overall": "fail", "as_of": "2026-12-31", "server_today": "2026-06-15", "acc": "801",
 "checks": [{"id": "calendar", "title": "工作日历", "status": "fail",
             "detail": "…", "fix_hint": "…", "docs_anchor": "getting-started.md#calendar", "safe": true}]}
```

`status` 为 `ok`、`warn`、`fail`、`unknown` 之一；`overall` 取最差的一项（`fail` > `unknown` > `warn` > `ok`）。

`unknown` 通常是因为桥使用的 SQL 登录无法读取 `UFSystem`：授予其 `UFSystem` 的 `SELECT` 权限。字段说明见 [账套体检](ref/reports/system.md#account_readiness)。

| 检查项（按响应 `checks` 的顺序） | 小节 |
| --- | --- |
| `patches` | [补丁](#patches) |
| `years` | [年度](#years) |
| `calendar` | [工作日历](#calendar) |
| `yearly_config` | [年度配置](#yearly_config) |
| `pu_opening` | [采购期初](#pu_opening) |
| `vendor_extradefine` | [供应商扩展自定义项表](#vendor_extradefine) |
| `modules` | [系统启用](#modules) |
| `prior_gl_close` | [之前年度的总账结账](#prior_gl_close) |
| `workflow` | [审批流和人员](#workflow) |
| `defaults` | [缺省档案和编号规则](#defaults) |

<a id="patches"></a>
### 补丁（`patches`）

在 U8 打过补丁之后才新建或引入的账套，没有经过补丁的数据库升级：缺 `UA_PatchList`，也缺补丁增加的列（如 `WFAudit.signatureid`），业务组件会报「列名无效」。

**处理：** 在数据库服务器上以 32 位运行 `<U8 安装目录>\Admin\UFDBTMP\DBEnginSys.exe -all`，在「获取账套」中先全部取消，仅勾选该账套的数据库。该工具同时会重新执行 UFSystem 和工作流库的补丁脚本（可重复执行）。

**判定：** 账套库没有 `UA_PatchList`，或系统库有记录而账套库一条都没有时 `fail`；缺 `signatureid` 列只 `warn`（旁证）；账套库条数少于系统库也只 `warn`（系统库还记录了只改系统库的补丁）。

<a id="years"></a>
### 年度（`years`）

U8 登录按日期查找 `UFSystem..UA_Period`。账套只有启用年度时，用今天的日期登录会报「不存在的年度」（422 `login_failed`）。体检要求 `as_of` 和数据库服务器的今天都落在已建年度内。

**处理：** 先对齐年度配置（[年度配置](#yearly_config)），再在系统管理 → 年度账 → 建立中，从启用年度的下一年起逐年建到今年。建立年度会从上一年度复制科目、科目编码方案和年度选项。

完成后用今天的日期 `login-check` 应当成功，之后体检可以用今天的日期执行。

<a id="prior_gl_close"></a>
### 之前年度的总账结账（`prior_gl_close`）

建立新年度后，之前年度的总账月份如果没有结账，今年的凭证不能记账（`gl/vouchers/post` 拒绝）。只有启用年度且各月都未结时为 `ok`；有后续年度而之前年度仍有未结月份时为 `fail`。

**处理：** 在 U8 中按顺序（采购、销售 → 库存 → 存货核算 → 应收、应付 → 总账）将之前的月份逐月结账。

测试账套开启复现写入后也可以用 `periods/close`（`{"action":"close","through":true,"fiscal_year":<本年>,"period":<上月>}`）一次结到上月；条件和限制见 [月末结账](ref/period/close.md#close)。

<a id="calendar"></a>
### 工作日历（`calendar`）

新账套的系统工作日历只到建账时预置的日期为止。日历用完后，按工作日排期的单据（如生产订单）出错。日历末日早于 `as_of` 或今天时 `fail`，不足 30 天时 `warn`。

**处理：** 基础档案 → 工作日历，延长 SYSTEM 日历。

<a id="yearly_config"></a>
### 年度配置（`yearly_config`）

按年度保存的配置（现金流量取数、应收应付的基本 / 对方 / 受控 / 结算方式科目、科目和科目编码级次、年度选项）在后续年度缺失时，写入会使用错误的缺省值或失败。启用年度有、后续某年度没有时：该年度不晚于 `as_of` 和服务器当年的 `fail`，更晚的年度只 `warn`。

**处理：** 在 U8 中逐项设置：基础设置中的科目和编码方案，应收款管理、应付款管理的科目设置，总账的现金流量取数设置。先在启用年度设好，再建立后续年度（建立时会复制）；已经建好的年度逐年补齐。

<a id="modules"></a>
### 系统启用（`modules`）

需要启用销售、采购、库存、应收、应付、总账、质量、生产订单、物料清单（`SA`、`PU`、`ST`、`AR`、`AP`、`GL`、`QM`、`MO`、`BO`）；存货核算（`IA`）可选，未启用时 `warn`。

**处理：** 以账套主管登录企业应用平台 → 基础设置 → 基本信息 → 系统启用，逐个勾选并填写启用日期（通常为启用年度的 1 月 1 日）。建账向导的最后一步也可以直接启用。API 没有对应的路由。

只使用部分模块时，未启用模块对应的单据和操作不可用，可忽略本项。

<a id="workflow"></a>
### 审批流和人员（`workflow`）

质量单据的审批要求来料检验单（QM03）和产品检验单（QM04）的审批流已发布并启用，且调用所用的操作员已关联到一个人员。

**处理：** 在 U8 审批流设计器中为两种检验单设计并发布审批流；在 U8 中将操作员关联至人员档案。

<a id="pu_opening"></a>
### 采购期初（`pu_opening`）

启用采购管理后，U8 要求先完成采购期初记账才能保存采购发票。体检查看采购启用年度 `GL_mend` 第 0 期的 `bflag_PU`。

**处理：** 在 U8 采购管理中执行期初记账。测试账套在开启复现写入后也可以调用 `openings/post`（`{"module":"pu","action":"post"}`，或命令行 `openings-post --module pu`）。

<a id="vendor_extradefine"></a>
### 供应商扩展自定义项表（`vendor_extradefine`）

部分建账模板建出的账套没有 `Vendor_extradefine` 表，新增供应商时失败。

**处理：** 在 U8 基础档案 → 自定义项中为供应商增加一个扩展自定义项，U8 会建出这张表。

<a id="defaults"></a>
### 缺省档案和编号规则（`defaults`）

要求：有本位币（缺失时 `fail`）；有缺省采购类型、末级的入库和出库收发类别、单据编号规则（缺失时 `warn`）。

**处理：**

- 币种、采购类型、收发类别：在 U8 基础档案中设置，或用档案接口 `archives/create`（`currency`、`purchase_type`、`rd_style`）。
- 编号规则：在 U8 单据编号设置中设置。

全部处理完后，体检 `overall` 应为 `ok`（`calendar` 临近到期时可以是 `warn`）。体检只读、不扫描单据表，几秒内返回，适合放进日常巡检。

## 升级与卸载 {#upgrade}

升级前查看 [变更日志](../CHANGELOG.md) 中的升级说明，先升级桥，再升级 API 服务。

| 部署方式 | 升级 | 卸载 |
| --- | --- | --- |
| Windows 安装程序 | [更新](windows.md#update) | [卸载](windows.md#uninstall) |
| Docker | [升级与备份](linux.md#8-升级与备份) | 在部署目录执行 `docker compose down` |
| 脚本 | [升级与卸载](manual-install.md#upgrade) | 同左 |

U8 升级或打补丁后，先运行[签名自检](manual-install.md#签名自检)，在测试账套上验证，再接受[兼容性自检](ref/system/compat.md)的新基线。
