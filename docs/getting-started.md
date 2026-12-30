# 部署

系统由两个服务组成：U8 连接服务（桥）安装于 U8 应用服务器，负责登录 U8 并执行读写；API 服务对外发布 `/v1/co/*`，可与 U8 连接服务同机部署，也可安装于其他 Windows 或 Linux 主机。

**须先仅开放测试账套。禁止在正式账套上试验写入。**

## 选择部署方式 {#choose}

除非需要独立部署 Linux 主机，推荐使用 Windows 安装程序将两个服务同机安装于 U8 应用服务器。

| 方式 | 适用场景 | 文档 |
| --- | --- | --- |
| Windows 安装程序（推荐） | U8 连接服务与 API 服务均运行于 Windows，或仅安装 U8 连接服务 | [Windows 安装与运维](windows.md) |
| Linux（Docker） | U8 连接服务运行于 U8 应用服务器，API 服务和事件推送服务运行于 Linux 主机 | [Linux 部署](linux.md) |
| 手动安装 | 从源码编译、自行维护服务定义，或按账套分流至多个连接服务 | [手动安装](manual-install.md) |

无 U8 时，可使用模拟桥试用接口，见 [开发](development.md#start)。

## 环境要求 {#requirements}

### U8 连接服务主机

| 项目 | 要求 |
| --- | --- |
| U8 | 已授权的 U8+ 安装。本项目在 U8+ V18.0 上验证，不阻止其他版本；使用前请自行核对 U8 许可（[常见问题](faq.md)） |
| 测试账套 | 专用测试账套，与正式账套隔离 |
| 主机 | 安装了 U8 应用服务器组件的 Windows Server（或安装了同版本 U8、可创建 U8 业务 COM 组件的 Windows 主机） |
| .NET Framework | 4.8（注册表 `Release` ≥ 528040）；编译使用系统自带的 `C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe`，无需安装 SDK |
| 位数 | 32 位（`/platform:x86`），与 32 位 U8 进程内 COM 组件一致 |
| PowerShell | 64 位 Windows PowerShell 5.1 或 PowerShell 7 |
| 服务账号 | LocalSystem；U8 弹出交互对话框时由看门狗处理（[架构](architecture.md)「超时和看门狗」） |
| 网络 | 监听 TCP 端口（缺省 18089），仅对 API 服务主机开放；使用 HTTP，须部署于受信任网段（[安全](../SECURITY.md)） |
| 数据库 | 缺省使用 U8 登录返回的连接串；专用 SQL 登录不得为 `sa`（[配置参考](configuration.md)「sql.json」）；幂等写请求使用独立[台账库](manual-install.md#幂等台账库) |
| U8 服务 | U8 自身服务处于运行状态 |

切勿将安装包放置于 U8 安装目录或 U8 所在的非系统盘，安装脚本会拒绝写入。

### API 服务主机

| 项目 | 要求 |
| --- | --- |
| 运行环境 | Windows 服务（安装程序自带 Python）、Linux（Docker 与 Docker Compose 2.20.2 及以上），或 Python 3.12 以上（[uv](https://docs.astral.sh/uv/)） |
| 网络 | 可访问 U8 连接服务端口（缺省 18089） |
| 身份提供方（可选） | 支持 client credentials 的 OIDC 提供方，主机可访问其 JWKS，见 [调用方认证](authentication.md) |

## 部署后核对 {#verify}

所有接口请求须携带调用方密钥或 OIDC 访问令牌；密钥签发、轮换与 OIDC 配置见 [调用方认证](authentication.md)。

在 API 服务主机上执行核对。缺省端口为 8080（Linux、源码）或 18090（Windows）；启用 HTTPS 时使用证书域名访问 `https://`。

```bash
curl -s http://127.0.0.1:8080/healthz

TOKEN='<调用方密钥>'
curl -s -H "Authorization: Bearer $TOKEN" http://127.0.0.1:8080/v1/co/health
```

- `/healthz` 无需令牌，应返回 `"configured": true`；后台探测启用时另返回 `"bridge"`（启动初期为 `"pending"`，正常后为 `"ok"`，被连接服务拒绝时为 `"refused"`）。
- `/v1/co/health` 返回复现写入开关（`replicated_writes`）、只读账套和各分流连接服务的状态，详见 [健康检查](ref/system/health.md)。

| 结果 | 原因 |
| --- | --- |
| 401 `unauthorized` | 调用方密钥未知、无效、已停用、已到期或来源地址不符（见审计 `auth_reason`）；或 OIDC 令牌无效 |
| 403 `forbidden` | 密钥或令牌无权限，或仅具只读权限却调用写路由 |
| 403 `account_not_allowed` | 账套不在 API 的 `U8CO_ACCOUNTS`、密钥/令牌范围，或 U8 连接服务的 `allowedAccounts` 中 |
| 403 `account_read_only` | 账套处于只读名单，却调用写路由 |
| 503 `unavailable` | 连接地址或连接密钥未配置、无法连接 U8 连接服务，或双方连接密钥不一致 |
| 422 `login_failed` | 登录检查时 U8 拒绝登录，`message` 为 U8 原文 |

核对通过后，按 [快速开始](guide/quickstart.md) 在测试账套上完成登录检查、读取、预演和首次写入。

## 开放更多账套 {#more-accounts}

Windows 部署请在 [Windows 客户端](guide/manager.md)的「账套与访问」「写入控制」页操作，两端同步修改并重启。Linux 及手动部署按以下项调整：

- **新增账套：** 同时加入 U8 连接服务 `config.json` 的 `allowedAccounts` 与 API 服务 `U8CO_ACCOUNTS`，重启双方服务。
- **只读开放：** 先加入双方的 `readOnlyAccounts` / `U8CO_READONLY_ACCOUNTS`，再加入白名单（[配置参考](configuration.md)「只读账套」「只读例外」）。
- **写入策略：** 为正式账套配置写入策略文件（`writePolicyFile` / `U8CO_WRITE_POLICY_FILE`），按账套、单据与操作逐项放行。
- **复现写入：** 结账、存货核算、期初等第二级写入缺省关闭，开启后仅对 `testAccounts` 生效；勿将正式账套列入 `testAccounts`（[已知限制](limitations.md)「写入分级」）。

## 升级与卸载 {#upgrade}

升级前请查看 [变更日志](../CHANGELOG.md)，先升级 U8 连接服务，再升级 API 服务。

| 部署方式 | 升级 | 卸载 |
| --- | --- | --- |
| Windows 安装程序 | [更新](windows.md#update) | [卸载](windows.md#uninstall) |
| Linux（Docker） | [升级](linux.md#升级) | `sudo u8co uninstall` |
| 手动安装 | [升级与卸载](manual-install.md#upgrade) | 同左 |

U8 升级或安装补丁后，须先执行 [签名自检](manual-install.md#签名自检)，在测试账套上验证后再接受 [兼容性自检](ref/system/compat.md) 的新基线。

## 账套准备 {#account-setup}

新建或引入的账套可能缺少补丁、年度、日历或基础设置，导致写入失败。执行只读体检 `reports/account_readiness` 可逐项排查；响应中的 `docs_anchor` 指向下文对应小节。修改数据库前，请 DBA 对相关库执行 `COPY_ONLY` 完整备份；每完成一项后重跑体检，确认状态变为 `ok`。

### 执行体检

体检需登录 U8，登录日期须位于已建年度内；仅含启用年度时，使用启用年度最后一天登录：

```bash
python3 -m co.client.u8co_client report-account-readiness --acc 801 --year 2026 --operator op001 --date 2026-12-31
```

也可调用 `POST /v1/co/reports/account_readiness`（可选 `as_of`，格式 `yyyy-MM-dd`，缺省为登录日期）。所需权限：账套主管，或具有总账「结账」`GL1512`、「凭证整理」`GL0202` 的操作员。

```json
{"ok": true, "overall": "fail", "as_of": "2026-12-31", "server_today": "2026-06-15", "acc": "801",
 "checks": [{"id": "calendar", "title": "工作日历", "status": "fail",
             "detail": "…", "fix_hint": "…", "docs_anchor": "getting-started.md#calendar", "safe": true}]}
```

`status` 取 `ok`、`warn`、`fail`、`unknown`；`overall` 取最差项（`fail` > `unknown` > `warn` > `ok`）。出现 `unknown` 时，请为 SQL 登录授予 `UFSystem` 的 `SELECT` 权限。字段说明见 [账套体检](ref/reports/system.md#account_readiness)。

| 检查项 | 说明 |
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

在 U8 安装补丁后新建或引入的账套可能缺少 `UA_PatchList` 及补丁新增列（如 `WFAudit.signatureid`），导致业务组件报「列名无效」。

**处理：** 在数据库服务器上以 32 位运行 `<U8 安装目录>\Admin\UFDBTMP\DBEnginSys.exe -all`，在「获取账套」中先全部取消，仅勾选目标账套（同时重放 UFSystem 和工作流库补丁，可重复执行）。

**判定：** 账套库无 `UA_PatchList`，或系统库有记录而账套库为空时 `fail`；缺 `signatureid` 列或条数少于系统库时 `warn`。

<a id="years"></a>
### 年度（`years`）

U8 登录按日期查询 `UFSystem..UA_Period`。仅含启用年度时，使用当天日期登录将返回 422 `login_failed`（「不存在的年度」）。体检要求 `as_of` 与服务器当天均位于已建年度内。

**处理：** 先补齐 [年度配置](#yearly_config)，再于「系统管理 → 年度账 → 建立」逐年建立至当年。完成后使用当天日期执行 `login-check` 验证。

<a id="prior_gl_close"></a>
### 之前年度的总账结账（`prior_gl_close`）

建立新年度后，若之前年度存在未结账总账月份，当年凭证无法记账（`gl/vouchers/post` 拒绝）。

**处理：** 在 U8 中按「采购、销售 → 库存 → 存货核算 → 应收、应付 → 总账」顺序逐月结账。测试账套开启复现写入后也可调用 `periods/close`（`{"action":"close","through":true,"fiscal_year":<本年>,"period":<上月>}`），见 [月末结账](ref/period/close.md#close)。

<a id="calendar"></a>
### 工作日历（`calendar`）

系统工作日历末日早于 `as_of` 或当天时 `fail`，不足 30 天时 `warn`；过期后按工作日排期的单据（如生产订单）会失败。

**处理：** 在「基础档案 → 工作日历」中延长 `SYSTEM` 日历。

<a id="yearly_config"></a>
### 年度配置（`yearly_config`）

后续年度缺失按年度保存的配置（现金流量取数、应收应付科目、科目与编码级次、年度选项）时，写入会失败或使用错误缺省值。该年度不晚于 `as_of` 或当年时 `fail`，更晚年度 `warn`。

**处理：** 在 U8 中逐项补齐科目及编码方案、应收应付科目和现金流量取数设置；建议先在启用年度设妥再建立后续年度。

<a id="modules"></a>
### 系统启用（`modules`）

须启用销售、采购、库存、应收、应付、总账、质量、生产订单、物料清单（`SA`、`PU`、`ST`、`AR`、`AP`、`GL`、`QM`、`MO`、`BO`）；存货核算（`IA`）可选，未启用时 `warn`。

**处理：** 以账套主管登录「企业应用平台 → 基础设置 → 基本信息 → 系统启用」勾选并填写启用日期（API 无对应路由）。仅用部分模块时可忽略未用模块。

<a id="workflow"></a>
### 审批流和人员（`workflow`）

质量单据审批要求来料检验单（QM03）与产品检验单（QM04）的审批流已发布并启用，且操作员已关联人员档案。

**处理：** 在 U8 审批流设计器中发布两种检验单的审批流，并将操作员关联至人员档案。

<a id="pu_opening"></a>
### 采购期初（`pu_opening`）

启用采购管理后，须先完成采购期初记账方可保存采购发票（检查 `GL_mend` 第 0 期 `bflag_PU`）。

**处理：** 在 U8 采购管理中执行期初记账。测试账套开启复现写入后也可调用 `openings/post`（`{"module":"pu","action":"post"}`）。

<a id="vendor_extradefine"></a>
### 供应商扩展自定义项表（`vendor_extradefine`）

部分建账模板缺少 `Vendor_extradefine` 表，导致新增供应商失败。

**处理：** 在「基础档案 → 自定义项」中为供应商新增一个扩展自定义项，U8 将自动建表。

<a id="defaults"></a>
### 缺省档案和编号规则（`defaults`）

缺失本位币时 `fail`；缺失缺省采购类型、末级出入库收发类别或单据编号规则时 `warn`。

**处理：** 在 U8 基础档案（或 `archives/create`：`currency`、`purchase_type`、`rd_style`）和单据编号设置中补齐。全部处理后，体检 `overall` 应为 `ok`。
