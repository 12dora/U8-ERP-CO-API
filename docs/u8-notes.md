# U8 行为说明

本文记录桥所依赖的 U8+ V18.0 行为：业务组件的调用形状、按引用参数、必填字段、写入的表、事务行为和已知陷阱。除另行注明外，各条均已在测试账套实测。升级 U8 或打补丁后，先在测试账套上复核（见 `CONTRIBUTING.md`）。

本文不是用友官方文档。组件名、方法名和参数来自已安装 U8 的运行时行为，官方未承诺其稳定性。

## 1. 名词

| 名字 | 说明 |
| --- | --- |
| CO（业务 COM 组件） | 各业务模块的 32 位 VB6 进程内 COM，如 `VoucherCO_Sa.ClsVoucherCO_SA`（销售）、`VoucherCO_PU.clsVoucherCO_PU`（采购）、`USERPCO.VoucherCO`（库存）、`UFAPBO`（应收应付）。数据以 ADO 行集持久化的 XML DOM 传递，即二次开发常说的「CO 接口」 |
| U8 API | 用友官方 .NET 接口框架（`U8EnvContext` + `U8ApiComBroker`，另行检查开放接口许可）。本项目不使用 |
| EAI | U8 的 XML 导入导出（`ufinterface` 报文）。本项目用于部分基础档案写入（直接调用档案导入组件，不使用另行检查许可的 EAI 分发器 `U8Distribute.iDistribute` 与凭证导入 `U8PzInsert.clsPZInsert`） |
| OpenAPI | 用友开放平台云端接口，需单独购买开通。本项目不使用 |

这些组件只能在装有同版本 U8 的 Windows 32 位进程里调用。许可问题见 `faq.md`。

## 2. 登录

```
U8Login.clsLogin.Login(子系统, 账套, 年度, 操作员, 口令, 日期 yyyy-MM-dd, 应用服务器, "")
```

- 返回 false 时读 `ShareString` 取原因；返回 true 后还要求 `LogState` 为字符串 `"0"`。
- `LogState`、`ShareString` 是登录组件（VB6 套间线程 DLL）按线程保存的「上一次错误」：同一线程上所有 `clsLogin` 对象共用，登录成功和 `ShutDown()` 都不清零。一次被拒的登录（口令错误、年度不存在、许可点数饱和）之后，同一线程上任何操作员的登录都返回 true，但 `LogState` 仍是上次的错误值（实测 `8888`），`ShareString` 仍是上次的原文。登录前、以及登录失败取走原因之后各调用一次 `ClearError()` 即可复位，不影响同一线程上已打开的登录（实测）。
- 清除之后仍是「登录状态不是 0」时，可能是同一操作员在同一台机器上已有登录（真冲突）。桥的处理见 [架构](architecture.md)「登录状态不是 0 自愈」。
- 年度是账套库 `UFDATA_<账套>_<年度>` 的年度，不是当前会计年度。
- 应用服务器填 U8 注册的应用服务器地址。填 `127.0.0.1` 有时取不到数据源，此时改用服务器在 U8 中登记的名字或地址。
- 登录成功后：`UfDbName` 是 OLE DB 连接串（与 U8 客户端相同），`cUserName` 是操作员姓名，`userToken` 是审批用令牌 XML（含 `cEmployeeId`，即操作员关联的人员编码）。
- 登录会在 `UFSystem` 中留下登录记录和站点计数。
- 用完在同一线程上 `ShutDown()`。

子系统：销售和质量 `SA`，库存 `ST`，采购 `PU`，应收 `AR`，应付 `AP`，总账 `GL`，基础档案 `AS`，生产订单审核、新增、删除 `MO`。

### 许可点数（加密点数）

「加密点数已饱和」表示加密服务器（许可服务器）拒绝了本次登录要占用的点。U8 按「工作站 × 子系统」占点，同一产品包内的模块共用该包的点数，计数方式以 U8「许可管理」显示的为准。本项目经 U8 业务组件登录，与 U8 客户端一样占用许可点数。

- 加密服务器地址：桥的 `licenseServer` 为空时，取 U8 应用服务器配置（`<u8Home>\AppServer\UFSoft.U8.Framework.Login.BO.config`）中登记的许可服务器，即 U8 自身使用的地址。
- 点数采样：可用时，桥经 U8 自带的本机许可客户端库读取当前已用和总数，按产品包统计，结果与「许可管理」一致（健康检查 `license_source` 为 `leases`）。库不可用、读不到或 `licenseLeases` 为 `false` 时，回落为统计 `UFSYSTEM..UA_TaskLog` 中登记的工作站数（`license_source` 为 `tasklog`）。`UA_TaskLog` 只列已登记的任务，许可服务器仍持有的点可能不在其中，因此回落时的数字只是下限。
- 状态：登录因饱和失败、重试后仍失败时返回 503 `u8_license_full`；已用接近总数时健康检查 `license` 为 `near`（阈值见 `licenseWarnFree`）。包内各模块显示整个包的数，因此某个模块「已饱和」即其所在的包已满。
- 配置项 `licenseRetries`、`licenseSampleMinutes`、`licenseLimits`、`licenseWarnFree`、`licenseServer`、`licenseLeases` 的含义见 [配置](configuration.md)。

## 3. COM 调用通则

### 按引用参数

- 尾部可选的 ByRef 参数不传。传 `Type.Missing` 会 `DISP_E_TYPEMISMATCH`（如 `USERPCO.Verify` 的 `MakeWheres`、`VoucherCO_Sa.Save` 的 `DomConfig`、`GetVoucherNO` 的 `DomFormat`）。
- 必须占位而调用方不用的 ByRef 对象槽，传 `new System.Runtime.InteropServices.DispatchWrapper(null)`；传普通 `null` 会 `DISP_E_TYPEMISMATCH`。
- 晚绑定调用只把契约中的下标标为 by-ref，不多标、不漏标：

| 调用 | by-ref 下标 |
| --- | --- |
| `VoucherCO_Sa.Save(头, 体, 模式, vNewID)` | `{3}` |
| `VoucherCO_PU.VoucherSave2(头, 体, 模式, 主键)` | `{3}` |
| `Delete(头, 体)`（销售、采购） | `{0,1}` |
| 销售 `OrderClose(头, bClose)` / `OrderClose(头, bClose, 行主键)` | `{0,1}` / `{0,1,2}`（订单 vt 12、发货单 vt 9、退货单 vt 10、报价单 vt 21 仅整单） |
| 销售 `GetVoucherNO(头, no, err)` | `{0,1,2}` |
| 采购 `GetVoucherNO(头, 卡片, err, no)` | `{0,1,2,3}` |
| 库存 `Update`（12 个参数） | `{4,5,6,7,8}` |
| 库存 `MakeOutVouch` | `{1,2,3,4,5}` |
| 调拨单 `Verify`（12 个参数） | `{2,3,4,5,6,7,8,10,11}` |
| 采购 `ClosePOItems` / `OpenPOItems` | `{2,3}` |
| 到货单 / 采购退货单 `CloseArrItems` / `OpenArrItems` | `{2}`（第 4 个参数 `bleCloseAll` 按值） |
| 请购单按行 `CloseAppItems` / `OpenAppItems` | `{2}`（第 4 个参数 `bleCloseAll` 按值） |
| 库存 `VouchClose` / `VouchOpen(短码, id, err, conn)` | `{2,3}`（传请求连接 `conn` 才留在外层 `CoTrans` 内，不传会自提交） |
| 库存 `VouchLineClose` / `VouchLineOpen(短码, id, 行主键, err, conn)` | `{3,4}`（仅领料申请单 `"64"` 支持；调拨申请单 `"62"` 报「对象不支持该属性或方法」） |
| 采购 `GetVoucherDataById(头, 体, "", id, "")` | `{0,1,4}` |
| 销售发票 `VerifyVouch(头, bool)` | `{0,1}` |

- `BodyCheck` 是普通调用，不加 by-ref；加了会把 DOM 换成无效对象。
- 单据关闭 / 打开（`vouchers/close`）**组件实测**汇总（通过 `comprobe` / 桥直接调用 U8 业务组件实测，非客户端卡片点验）：
  - 销售：`VoucherCO_Sa.OrderClose` 支持 `sale_order`（vt 12，整单 / 按行，组件实测可关闭未审核）、`dispatch`（vt 9，整单 / 按行，未审核被 U8 拒「单据未审核！」）、`sale_return`（vt 10，整单 / 按行，未审核被 U8 拒「单据未审核！」）、`sale_quote`（vt 21，仅整单，表体无关闭列，传行主键仍整单关闭，组件实测可关闭未审核）。组件实测表头未关闭但部分行关闭的销售订单调用整单 `OrderClose(head, false)` 被 U8 拒「当前单据没有关闭!」，故销售类整单打开要求表头已关闭。`sale_invoice`（vt 0）表头表体无关闭列、无关闭权限，`OrderClose` 空操作，U8 无关闭功能。
  - 采购：`purchase_order` 组件实测 `ClosePOItems` 拒绝未审核（「单据…未终审，不能关闭」）；`purchase_requisition` 整单走 `CloseApp` / `OpenApp`（未审核被 U8 拒「…尚未审核，关闭失败！」；组件实测 `CloseApp` / `OpenApp` 只写 / 清表头 `PU_AppVouch.cCloser`/`dCloseDate`/`dCloseTime`，不写也不清表体 `PU_AppVouchs.cbcloser`，且表头未关闭时 `OpenApp` 拒绝「单据…已经被删除或者尚未关闭，不能打开！」）、按行走 `CloseAppItems` / `OpenAppItems`（写 / 清 `PU_AppVouchs.cbcloser`/`dbCloseDate`）；`arrival` 与 `purchase_return`（红字 Init）走 `CloseArrItems` / `OpenArrItems`，组件实测未审核也可整单或按行关闭。`purchase_invoice` 表头表体无关闭列，组件无 `CloseBill*` 方法，U8 无关闭功能。
  - 库存：`USERPCO.VoucherCO.VouchClose` / `VouchOpen`（第 4 参传请求连接 `conn` 才留在 `CoTrans` 内，不传会自提交）支持 `material_app`（`"64"`）与 `transfer_request`（`"62"`），组件实测未审核也可关闭；`VouchLineClose` / `VouchLineOpen` 仅 `material_app` 支持，对 `transfer_request` 返回 false（「对象不支持该属性或方法」）。`purchase_in`（`"01"`）与 `sale_out`（`"32"`）无关闭列，`VouchClose` 返回 false（「对象不支持该属性或方法」），U8 无关闭功能。

### 签名自检

- 上表及其余调用点的实参个数、by-ref 下标汇总在 `co/bridge/src/SigTable.cs`，改调用点时同步修改。`--check-signatures` 按它读运行时类型库核对。
- VB6 类型库中 ByRef 参数标 `[in, out]`；`IXMLDOMDocument2*` 之类接口指针本身按值。自检把 `[out]`、`VARIANT*` / `BSTR*` / `IFoo**` 视为按引用。
- 与类型库不一致、以实测为准的：采购 `Delete` 的头、体在类型库中是 `[in]`，桥仍按 `{0,1}` 传；采购 `GetDefaultVTID` 的连接参数在类型库中是 `[out]`，桥按值传；调拨 `Verify` 第 9 个参数 `MakeWheres` 是 `out` 可选，桥传 `DispatchWrapper(null)` 且不标 by-ref。
- `ussaserver.dll`、`voucherco_sa.dll`、`U8Login.dll`、`Info_PU.dll` 等未登记可读的类型库，表中这些行不核对可选尾参数个数；审批代理等 .NET 组件一般无类型库，只确认已注册。

### 库结构在正常使用中的变化

兼容性自检按这些事实决定哪些不算差异。以下已实测（桥引用的视图、过程、函数和它们依赖的，共 186 个；库结构改动在测试账套上做）：

- 两个来源不同、对象修改时间不同的账套库，这些定义除换行和首尾空白外完全相同。对象的修改时间在脚本批量重建后都会变，不能用来判断内容。
- 这些对象里没有加密的定义。
- 视图列的标识列标志（`sys.columns.is_identity`）是建视图时推出来的，与基表现在的设置可以不同：按原文重建视图后它会变。
- 直接读取项目大类表（`fitemss%`）的视图由 U8 随大类增减改写，如 `vwNEfitemss`、`GL_AllItemClass`、`GL_AllItemName`。
- 复制得到的只读库里触发器可能全部停用，不能当作触发器状态的参照。

### DOM

- 数据是 ADO `Recordset.Save(dom, 1)`（`adPersistXML`）存入 `MSXML2.DOMDocument` 的行集 XML。行为 `//rs:data/z:row`，列为属性。
- MSXML 3 缺省使用 XSLPattern。要用 `local-name()` 等 XPath 函数，先 `setProperty("SelectionLanguage","XPath")` 并声明 `rs`、`z` 命名空间。属性名区分大小写，按该行集 schema 的写法（如 `SaleOrderQ` 中为小写 `cmaker`）。
- `GetDefaultVoucherDom`、`GetVouchData` 的空白模板只有 schema、没有 `z:row`，需自行 `createNode(1,"z:row","#RowsetSchema")` 挂到 `//rs:data`。也可用 `select '' as editprop, … where 1=2` 再 `Recordset.Save` 得到空白 DOM，然后补行。
- 表头 `z:row` 上主键属性必须存在，值可为空串（销售发票 `sbvid=""`、到货单 `id=""`）。缺失时 U8 回「使用 Null 无效」。
- 行状态写在 `editprop`：新增 `A`，修改 `M`，删除 `D`（节点保留），未改动为空串。新行去掉行主键，写 `irowno`。
- 会 `FinalReleaseComObject` 的辅助函数返回后，之前取得的 `z:row` 引用全部失效，需重新选取。
- 新增行可 `cloneNode(true)` 一行已加载的行得到合法节点，但不得留下种子行数据：只保留外键、`irowno`、`editprop`、本次要写的字段和算出的单位、金额。
- 修改人、修改日期等戳记，schema 中没有该属性就不要设。

### 时间戳 `ufts`

- `ufts` 取 `CONVERT(CHAR, CONVERT(MONEY, UFTS), 2)` 的原值，左侧带空格，只能去掉右侧空格。去掉左侧空格后 U8 报「单据已经被其他人修改或删除」。

### 不要用的调用

| 调用 | 原因 |
| --- | --- |
| `MakeVouchByWhere` | 各种参数形状均返回「类型不匹配」。销售出库用 `MakeOutVouch` |
| `AutoAddBodyRecord`（UFAPBO） | 报「未设置对象变量」 |
| `VouchCanSign`（UFAPBO） | 对已制单、已核销只回笼统的失败原因。改为调用前自行查库 |
| `SubmitApplicationMessage2`（审批代理） | 能建流程实例，但不改单据的审批状态 |
| `GetUnAuditTasks`、`GetTasks2` | 读的是消息中心提醒，有待办时也返回空。待办直接查 `Table_Task` |
| EAI `proc="delete"`（总账） | U8 回「暂不提供此项功能」 |
| EAI `proc="edit"`（档案） | 整张替换，需重新校验全部必填 |
| EAI `proc="Query"` | 把结果文件写进 U8 安装目录的 `Logs` |

## 4. 金额

CO 的 `Save`、`VoucherSave2`、`Insert`、`Update` 都不重算价税，金额和辅数量由调用方（桥）填好。

### 销售：单行 `BodyCheck`

`BodyCheck(键, 表体, 表头, 1)` 只能对单行表体调用；多行时 U8 读第 R 行、写第 0 行。做法：

1. `cloneNode(true)` 复制表体 DOM，删掉其他 `z:row`，写上要触发的属性。
2. 普通调用 `BodyCheck`。返回空串为成功，非空为 U8 原文。
3. 把临时行的全部属性拷回真实行。

一行的顺序：先 `iquantity`，再调用方给的单价键（有 `itaxunitprice` 用它，否则 `iunitprice`），调用方改了税率才调 `itaxrate`，然后再调一次单价键。`iquantity` 重算件数（数量 / 换算率）和扣率；行上已有单价时还重算无税单价、金额、税额、价税合计和本币各列。

单价键（`itaxunitprice`、`iunitprice`、`itaxrate`）的 `BodyCheck` 有时不改行，而是返回 `<R K="…" V="…"/>`，需把这些 K/V 写回真实行。

例：数量 100、含税单价 11、税率 13%，得到无税单价 9.7345、金额 973.45、税额 126.55、价税合计 1100。

参照生单时，先按本次数量 / 来源数量缩放来源行的金额列（保留 2 位），件数 = 数量 / 换算率，再跑一次单行 `BodyCheck("iquantity")`。

价税合计键：蓝字发票参照发货单的行请求给了 `isum` 时，桥在 `BodyCheck("iquantity")` 之后把行的 `isum` 写成请求值（2 位小数），再调 `BodyCheck("isum")`。U8 以价税合计为准反算含税单价（`isum / 数量`，6 位）、无税单价、无税金额、税额和本币各列，数量不变，与在发票卡片上改价税合计相同；按 `bsaleprice=1` 时 `imoney = round(isum / (1+r), 2)`、`itax = isum − imoney`。桥随后核对行的 `isum` 等于请求、`iquantity` 未变，保存后再回读 `iSum`。实测：价税合计 11300、数量 1000、税率 13% 得无税金额 10000、税额 1300、含税单价 11.3、无税单价 10，本币同原币，扣率 100。

表头汇率：U8 客户端允许在参照发货单的外币发票上改汇率。蓝字发票请求给了 `iexchrate` 时，桥在建表体之前把它写进表头 DOM，其后各行的 `BodyCheck("iquantity")`（以及 `isum`）按表头汇率算本币各列，桥不写本币列、也不重新锚定价格。提交前按表头 `iExchRate` 核对 `SaleBillVouchs`：`iNatMoney`、`iNatTax`、`iNatSum` 与 原币 × 汇率 相差不超过 0.01 + 0.005 × 汇率（U8 先折算还是先拆税未定，原币到分的舍入会按汇率放大），`iNatMoney + iNatTax = iNatSum`，`iNatUnitPrice` 等于 原币单价 × 汇率 或 本币无税金额 / 数量。**待在测试账套上实测**（用例 `sale-invoice-rate`）。

决定 `BodyCheck` 从哪个单价算的是行上的 `bsaleprice`（报价含税）：1 按含税单价，`isum = round(数量 × 含税单价, 2)`、`imoney = round(isum / (1+r), 2)`、`itax = isum − imoney`；0 / 空按无税单价（6 位），部分数量常差一分（13500 × 5.2 → 70200.01；实测 `bsaleprice=0` 时即使放回含税单价再按它 `BodyCheck`，2 × 1.5 仍得 2.99）。U8 界面新增行时取账套销售选项「销售报价是否含税」（`AccInformation` `cSysID='SA'`、`cName='bSalePrice'`，True / False，`cValue` 空时取 `cDefault`）写到行上，参照生单和冲销照抄来源行；手工录入的订单、发货单行是 1，不经界面写入、未设该列的行是 NULL / 0。桥照此在第一次 `BodyCheck` 之前写 `bsaleprice`（`SaleTaxFlag`，选项一个请求只读一次）：新增销售订单、无来源发货单 / 发票和修改时新增的行写账套选项（修改新增行先清掉种子行带来的值）；参照生单（发货单含修改新增行、销售发票）、退货单、退货申请、红字发票、红冲蓝字发票照抄来源行的明确值（0 / 1），来源为空时才写账套选项，来源没有含税单价时不写。所以值为 0 的行全额冲销仍然冲平；从 0 行参照生单仍按无税单价算，同 U8 界面。选项读不到或表体模板没有该列时不写，各记一次审计。

### 采购

采购的 `BodyCheck`、`BodyCheckEx` 不算金额。单价按存货单价小数位（`AA.iStrsPriDecDgt`，没有时 6 位；下面的式子以 6 位为例）、金额 2 位，舍入 `AwayFromZero`。`r` 为行税率 `ipertaxrate / 100`，`e` 为表头汇率 `nflat`。

| 行上 `btaxcost` | 算法 |
| --- | --- |
| 1（给了含税单价） | `isum = round(数量 × itaxprice, 2)`；`imoney = round(isum / (1+r), 2)`；`itax = isum − imoney`；`iunitprice = round(itaxprice / (1+r), 6)` |
| 0（给了无税单价） | `imoney = round(数量 × iunitprice, 2)`；`itax = round(imoney × r, 2)`；`isum = imoney + itax`；`itaxprice = round(iunitprice × (1+r), 6)` |

本币：`inatunitprice = round(iunitprice × e, 6)`，`inatmoney`、`inattax`、`inatsum` 同样乘 `e`，保留 2 位。桥里这组公式只在 `CurrencyCalc.FromPrice`（采购订单、请购单、到货、入库、发票的新增、生单、修改共用）：口径单价（给定或来源的那个单价）先取到单价位数再乘数量；按 6 位的账套，参照生单时来源单价第 6 位以后的部分仍参与算金额。以上是币种折算方式 `foreigncurrency.bcal = 1`（本位币 = 原币 × 汇率）；`bcal = 0`（本位币 = 原币 ÷ 汇率）的外币桥不支持，`CurrencyCalc.RequireMultiply` 拒绝。本位币自己的行 `bcal` 可以是 0，不作依据；`idec` 是汇率的小数位，不是金额的。折算方式只由它判断，总账、应收应付、指定汇率开票也调它；应收应付汇兑损益在 `ArapExGainSql.CheckCurrency` 只接受 `bcal = 1`；`bcal` 不是「是否计算汇兑损益」的开关。

### 库存

其他入库、其他出库按调用方本次送来的字段：只送 `iPrice` 时反算 `iUnitCost = round(iPrice / 数量, 6)`；否则行上有单位成本时 `iPrice = round(数量 × iUnitCost, 2)`。调拨单数量变化且行上已有 `iTVACost` / `iTVPCost` 时重算对应金额。

有计量单位组（`Inventory.iGroupType <> 0`）的存货必须带辅计量：辅计量单位（调用方给的，否则存货的库存辅计量，否则主辅计量）、换算率（`ComputationUnit.iChangRate`）、件数 = `round(数量 / 换算率, 6)`。缺失时 U8 返回「固定换算率的存货[x]的辅计量单位不允许为空!」。改了数量而调用方未送件数时重算件数：浮动换算按本行原来的数量与件数折算（`StockUnits.Before` / `EditAsk`），固定换算按换算率；换存货或换辅计量单位时，先清掉已加载的单位、换算率和件数再重填。

参照生单的行带来源的辅计量单位，不取库存辅计量；浮动换算另带来源的换算率（来源数量 / 件数），固定换算按单位档案（`StockUnits.SourceUnitCols` / `ApplySource`）：采购入库取采购订单行、到货单行（含修改时新增的来源行）、采购退货单行（红字）或来料检验单（`CUNITID`、`FQUANTITY`、`FNUM`），产成品入库取产品检验单。换算率只存 10 位小数，用它反算件数有尾差（数量 1、件数 3000 得 3000.0003），所以浮动换算的件数按来源的数量与件数折算，最后取 6 位。没有计量单位组的存货不写这几列，来源行上有主计量单位也不带。不带时 `Insert` 不报错，单据记成库存辅计量和它的档案换算率。已实测：固定换算（订单单位换算率 5、库存单位换算率 8）和浮动换算（换算率 2.5，订单链）。参照生产订单的材料出库仍取库存辅计量（客户端是否带子件的辅计量未核实）。

单价为负的红字出入库行（`08` / `09`）只改备注，U8 组件保存时返回「存货…单价不能小于零，请输入单价」（已实测）。

## 5. 应收应付（UFAPBO）

类型由 `cFlag` 和 `cVouchType` 区分：收款单 `Ap_CloseBill` 上 `AR`/`48`，付款单 `AP`/`49`，应收单 `Ap_Vouch` 上 `AR`/`R0`，应付单 `AP`/`P0`。同表还有供应商退款（`AP`/`48`，卡片 `AP48`，`ap_refund`）和客户退款（`AR`/`49`，卡片 `AR49`，`ar_refund`），组件和调用同收付款单，模板条件按本类型发（应付下 `cVouchType='48'`、应收下 `'49'`；48 / 49 与 AR / AP 不是一一对应）。

| 操作 | 调用 | 说明 |
| --- | --- | --- |
| 初始化 | `clsAccount_AP.Init(login, "AR"或"AP")`；收付款单 `clsCloseBill.Init(login, conn, acc, 子系统)` by-ref `{0,1,2,3}`；应收应付单 `clsAPVouch.Init(login, conn, acc)` by-ref `{0,1,2}` | `clsAccount_AP.Init` 返回 false 也可用，不看返回值 |
| 读取 | `GetVouchData(条件, 头, 体, vt, err)` by-ref `{1,2,3,4}`。收付款单条件 `<condition keytype='1' iID='…'/>`；应收应付单 `<condition keytype='1' cLink='…'/>`，`cLink` = `cVouchType + cVouchID` | |
| 空白模板 | `GetVouchData("<condition cVouchType='48'/>", …)`（应收应付单用 `R0` / `P0`） | 只有 schema，表头表体行都自行挂 |
| 新增 | `SaveVouch(头, 体, err, true)`。收付款单 by-ref `{0,1,2}`；应收应付单两个 DOM 按值，只有 `{2}` | U8 把新主键和单号写回表头 DOM。在请求连接的事务里可回滚，但单号记录（`VoucherHistory`）回滚后不退，只留断号 |
| 审核 | 收付款单 `Sign("<condition type='0' iID='…'/>", msg)`；应收应付单 `Sign("<condition type='0' cLink='…' cVouchType='…' cVouchID='…'/>", msg)`。by-ref `{1}` | 写审核人 `cCheckMan`、审核日期，并写往来明细 `Ar_Detail` / `Ap_Detail` |
| 弃审 | 收付款单 `CancelSign("<condition type='0' cVouchType='48' cVouchID='…' iID='…'/>", msg)`；应收应付单同审核条件。by-ref `{1}` | 删除往来明细 |
| 删除 | 收付款单 `DeleteVouch("<condition keytype='2' iID='…'/>", err)`；应收应付单 `<condition keytype='2' cVouchType='…' cVouchID='…'/>`。by-ref `{1}` | 尾部可选的 `Ufts` 不传 |
| 修改 | `GetVouchData` 读入，改表头和表体（改的行 `editprop=M`），`SaveVouch(头, 体, "", false)`，by-ref 同新增 | 返回 true，留在请求连接的事务里；不写往来明细，不写修改人 |

- 条件只发单张 `type='0'`。`type='1'` 是按日期批量审核，不要发。
- 退款单金额填正数，与收付款单相同；`Sign` 时 U8 在 `Ap_Detail` / `Ar_Detail` 写**负数**登记行（应付的收款单冲减应付、应收的付款单冲减应收），与 U8 客户端录入的退款单一致。核销视图、单据追溯中往来明细的类型按（`cFlag`, `cVouchType`）区分：应收 48 收款单、应收 49 客户退款，应付 49 付款单、应付 48 供应商退款。
- 应收单、应付单每一行表体都要带 `cexch_name` 和 `iExchRate`，只写在表头上保存会失败。
- 未审核且尚无往来明细的收付款单 / 退款单 / 应收应付单修改时，改表头往来单位 `cDwCode`、币种 `cexch_name` 或汇率 `iExchRate` 可经 `SaveVouch(…, false)` 保存；但收付款单 / 退款单修改 `cDwCode` 时 U8 组件不会自动同步表体 `Ap_CloseBills.cCusVen`，桥须将表体每一行 `cCusVen` 一并改写为新的 `cDwCode`。
- 外币应收单、应付单的行币种跟科目，不跟表头。表体科目不核算外币（`code.cexch_name` 为空）的行写表头外币，U8 回「第1行的币种与科目不一致」。U8 客户端录入的外币单据，收入、费用、税金科目行存 `cexch_name=人民币`、`iExchRate=1`、`iAmount_f = iAmount` = 本币（`iTax`、`iNoTaxAmount_f` 同本币列）；科目核算币种等于表头币种的行保留表头币种、汇率和原币。本位币单据若行科目核算外币，行上可显式指定该外币与汇率（原币按行汇率折本币，表头本币与原币取各行本币合计）；外币单据各行可显式给出本位币（汇率 1）或与科目 / 表头匹配的币种汇率。`bexchange` 是期末调汇标志，不表示核算外币，不参与判断。
- 外币应收单、应付单保存时 U8 同时检查两条，任一不符即回「借贷不平，不能保存。」：表头本币 = 各行本币之和，且表头本币 = `round(表头原币 × 汇率, 2)`（远离零取整，精确相等）。桥在两者有差额时把差额并到一行记本位币的行，没有可调的行则 400。
- 表头金额 = 行金额合计，新单的未核销金额等于金额。应收单表头 `bd_c=True`、表体 `False`，应付单相反。行金额含税：不含税 = `round(金额 / (1 + 税率/100), 2)`，税额 = 金额 − 不含税，原币和本币各算一次。各行税率相同时写到表头，否则表头为 0。
- 收付款单表头 `cCode` 是结算科目（存在且末级），表体 `cKm` 必须是本系统受控科目；应收应付单表头 `cCode` 必须是本系统受控科目，表体 `cCode` 不能是应收 / 应付受控科目。受控看科目表的 `cother`。
- 票据登记生成的收款单（`cSrcFlag`=C、`cCoVouchType`=50）在票据无处理记录、余额等于票面、无换票时可以弃审；修改、删除仍归票据删除。
- 汇兑损益的发票累计回写：新增时销售发票走 `Ussaupdispatch.clsWrite2Bill.UpdateBillForAR`，采购发票由 U8 直接改 `PurBillVouchs.iTotal`；取消时采购发票调 `Pu_Productinf.cls_ForAPsrv.UpdateBillForAP(ByRef DBconn As Connection, ByVal ctablename As String) As String`（by-ref `{0}`，返回空串为成功），临时表 `#ap_purbillHXdata`（`autoid`、`iexchsum`、`imoneysum`），回写 `PurBillVouchs.iOriTotal` / `iTotal`。采购一侧未经实测；桥调用后按 U8 公式核对，不符回滚 409。
- 能否弃审、删除，调用前查库：凭证号（`cPzID`）、是否手工单据（`cCoVouchType`、期初）、是否来自票据或网银（`cSrcFlag`、`cNoteNo`、`bFromBank` / `bToBank`）、核销（余额不等于金额或有核销人）、往来明细、`GL_mend` 的 `bflag_AR` / `bflag_AP` 结账标志。

### 票据登记：分包票据

分包票据（`AP_Note.bsubpackage=1`）与非分包票据的登记只有以下差别，其余列、收款单表体（`iType=0`、客户控制科目、金额 = 票面）、往来明细、条码 `csysbarcode`（不带区间）都相同：

- `AP_Note`：`bsubpackage=1`，子票区间 `csubnostart` / `csubnoend`（bigint；非分包为 NULL、`bsubpackage=0`）。号多为银行给的 9 到 10 位号，不一定从 1 开始；每个号 0.01 元，`(止 − 起 + 1) = 票面 × 100`。30 位的 `cVouchID` 是票据包号，与是否分包无关；`iChangeType` 是换票，不是新一代票据标志。
- `Ap_Note_AvailRange`（`AutoID`、`cNoteLink`、`cavailstart`、`cavailend`、`iavailamount`、`iavailamount_local`）：登记时写一行整段可用区间，`cNoteLink` = `cLink`，起止 = 子票区间，两列金额 = 票面。无外键，`AP_Note` 上无触发器，删票据时需自行删除。票据处理时按剩余区间重写，全部用完不留行；非分包票据无行。
- 收款单（48）：`cNoteNo` = `cCoVouchID` = `票据号-起-止`（通常不补零，偶见补零到 12 位）；非分包即票据号。
- 登记不写 `AP_Note_Sub`、`Ap_Note_HPDetail`、`AP_PayDetail`。U8 只校验子票区间的起止是否输入、是否合法，不校验区间与金额一致；桥在登记前 400（起止为 1 到 15 位正整数；区间不符时为「子票区间与金额不符：区间 N 张 = X.XX 元，票面 Y.YY（每张子票 0.01 元）」）。
- 票据对应的收款单按 `AP_Note.iCloseID`（= 收款单 `iID`）找，不按票据号；分包票据的后缀起止按数值比较（补零的也认）。登记查重时，收款单票据号为「票据号-起-止」也算已被引用（候选超过 200 张时 409）。删除票据同时删其可用区间，前提是可用区间仍为登记时的整段。

### 票据退回 9C（`notes/process` 的 `return`）

U8 的退回先 `Ap_Proc_CancelNo`（`CL` / `AR`，处理号 `CLAR` 补零到 17 位，如 `CLAR0000000000001`），再经 `UFAPBO.clsAPVouch.SaveVouch` 存一张应收单，然后写处理行和往来明细。桥同样经 `clsAPVouch.SaveVouch`（与 `vouchers/create` 的 `ar_bill` 同一路径；组件在开事务之前打开并取模板，保存在请求连接的事务里）生成应收单，再补写其余列、写处理行和往来明细，全部在一个事务里。`Ap_Vouch.Auto_ID` 不是自增列也无缺省值，主键由 U8 组件分配，桥不能自行 INSERT 应收单。

- 登记时的收款单（48）不动：不红冲、不改金额和余额，审核行照旧；之后的核销（`9P`）把新应收单作为对方单据挂在 48 上。
- 应收单（`Ap_Vouch` / `Ap_Vouchs`，`R0`）：`dVouchDate` = 退回日期，`cDwCode` = 票据的 `cEndorser`，部门、业务员取票据；表头摘要「转出票据{票据号}」（不带子票区间），表体一行摘要「票据转出」；表头 `cCode` = 应收控制科目（取登记收款单应收款行的 `cKm`，没有时取基本科目 `kzkm`），表体不给科目；金额 = 本次金额，税率 0，`bd_c` 表头 1、表体 0，汇率 1。`Auto_ID`、单号（`YS` + 日期 + 流水）、`cLink` 由 U8 分配（桥优先取组件写回表头 DOM 的值）。保存后在同一事务里补写 `SaveVouch` 不写的列：`cCoVouchType=50`、`cSrcNo` = 票据号、`iRAmount` = `iRAmount_f` = 0，审核列 `cCheckMan` = 操作员、`dverifydate` = 退回日期、`dverifysystime` = 当前时间；`dcreatesystime` 为空时补当前时间，`VT_ID` 为空时补卡片 `AR04` 的缺省模板，`csysbarcode` 为空时补「`||arr0|`单号」。应收单由此处于已审核状态，但没有 `cProcStyle=R0` 的审核行；`vouchers/verify` 对这类应收单（`cCoVouchType` 非空）的审核、弃审一律 409「单据由票据退回等处理生成，不能审核或弃审」，只能经取消处理撤销。
- `AP_Note_Sub`：`cProcStyle=9C`，`iAmount` = 本位币金额，`iExpense` / `iIntrest` = 0，`cBank` 空，`cCode` = 应收控制科目，`cCoVouchType=R0`、`cCoVouchID` = 应收单号（结算、贴现、背书写的 `cCoVouchType=48` 只是标记），分包票据带 `csbnstart` / `csbnend`。
- 票据 `iRAmount` / `iRAmount_Local` 减本次金额；分包票据重写 `Ap_Note_AvailRange`（同结算）。分包票据只能一次退回全部可用子票区间（票据有了 9C 后不能再做其他处理，部分退回会使剩余区间无法处理），否则 409「分包票据退回须退回全部可用区间…」；可用区间不止一段时请在 U8 客户端处理。
- `Ar_Detail` 两行，同处理号、`cProcStyle=9C`：应收单行 `cVouchType` = `cCoVouchType` = `R0`、借方、`iFlag=0`、`iExchRate=1`、`csign=Z`、科目 = 应收控制科目、带部门业务员、`dVouchDate` = `dRegDate` = 退回日期、`cCheckMan` = 操作员；票据行 `50` 贷方、`iFlag=3`、`iExchRate=0`、科目 = 票据科目、`cVouchID` = 票据号（分包票据为「票据号-起-止」，不补零）、`dVouchDate` = 票据签发日期。两行摘要相同，缺省为「退回」+ 客户名称 +「电子承兑」，调用方可给 `digest`。
- 检查：日期在会计年度内、不早于签发和收票日期及该票据已有的处理（不含 `*L`、`H*` 行）、所在期间未结账；金额大于 0 且不超过余额；已有 9C 的票据不再处理。`SaveVouch` 前后 `@@TRANCOUNT` 改变返回 504，U8 返回 false 时 409 `u8_rejected` 带原文。
- 制单（`arap/process/voucher`，PJ）：应收控制科目贷 −金额、票据科目借 −金额。取消（`arap/process/cancel`）删往来明细、处理行和应收单，加回余额和可用区间；应收单已被本批以外的往来明细引用（核销、转账等）时拒绝。不写 `9CL` 保留线索行。

### 应付票据（`flag` `AP`：登记、删除、结算 9A、退回 9C）

应付票据与应收票据由同一套 U8 逻辑处理，`cFlag` 在运行时决定 48 / 49、`Ar_Detail` / `Ap_Detail`。桥只实现与应收票据对称的部分，属第二级写入（复现 U8 界面的 SQL）：缺省关闭，`enableReplicatedWrites` 打开后也只对 `testAccounts` 中的账套开放（登录前和入队后各查一次；处理制单、取消处理、删除同样），见 `configuration.md`。`AccInformation` 的票据科目 `pjkm` 应付一侧（`cApCode`）可能为空，此时请求必须给 `note_km`。

- 登记：票据行同应收，`cFlag=AP`、`cLink` = `AP50` + 票据号、`csysbarcode` = `||ap50|` + 票据号、`cEndorser` = 供应商（请求的 `vendor`）、`cEndorserName` = 供应商名称；票据科目取请求的 `note_km`，否则 `pjkm` 的 `cApCode`。付款单（49）经付款单新增的同一路径（`ap_payment`，`clsCloseBill.SaveVouch`，模板取卡片 `RP02` 的缺省模板），表体一行 `iType=0`、科目 = 应付控制科目（`km` 或 `kzkm` 的 `cApCode`），表头科目（票据科目）在 DOM 中去掉、保存后补写；补写和解除的条件为 `cVouchType=N'49'`。
- 删除：同应收，删付款单（`clsCloseBill.DeleteVouch`）。
- 结算 9A（`PJJAP`）：处理行同应收（`cCoVouchType` 写标记 48），`Ap_Detail` 的票据 50 行记借方 `iDAmount`（应收为贷方）。制单：票据行借应付票据、银行行贷方，缺省凭证类别「付」。
- 退回 9C（`CLAP`）：同应收经 `clsAPVouch.SaveVouch`（`ap_bill`）生成应付单 `P0`（主键、单号由 U8 分配；保存后补写标记和审核列，`VT_ID` 为空时补卡片 `AP04` 的缺省模板，`csysbarcode` 为空时补「`||app0|`单号」），表头 `bd_c=0`、表体 1，表头科目 = 登记付款单应付款行的科目，没有时取应付 `kzkm`；处理行 `cCoVouchType=P0`；`Ap_Detail` 两行：应付单行贷方 `iCAmount`（`iFlag=0`、`iExchRate=1`、`csign=Z`），票据行借方。制单同应收退回换方向取负：应付控制科目借 −金额、应付票据贷 −金额。取消按处理行的 `cCoVouchType` / `cCoVouchID` 删应付单。
- `Ap_CancelNo` 没有 `PJJ` / `CL` + `AP` 的行时，桥在取号前补一行 0，`Ap_Proc_CancelNo` 由此编出 `PJJAP…`、`CLAP…`。未验证：这样编出的处理号、`P0` 单号与 U8 客户端处理时是否一致；退回的制单。
- 不支持：应付票据的贴现 9D、背书 9E，以及 `PJTAP` / `PJBAP` 的取消、制单，请求 400。
- 功能权限：`AP0504`（票据录入）/ `AP2403`（票据删除）。

### 发票的应付审核、应收审核

采购发票在应付款管理中的审核（`cPBVVerifier`）、销售发票在应收款管理中的审核（`cVerifier`）不走 `clsAPVouch`，而是 `UFAPBO.clsPub_AP`，登录子系统 `AP` / `AR`。U8 界面的封装（`UFAPSuite.clsPuAP.Sign_PurBill` / `clsSaAR.Sign_SaleBill`）自开连接和事务，桥不用它，直接调 `UFAPBO`：

| 步骤 | 调用 | 说明 |
| --- | --- | --- |
| 初始化 | `acc = clsAccount_AP`，`acc.Init(login, "AP"或"AR")` 按值，不看返回值；`pub = clsPub_AP`，`pub.Init(login, conn, acc, "AP"或"AR")` by-ref `{0,1,2,3}`，`conn` 为请求连接 | 省略 `conn` 报 `DISP_E_PARAMNOTFOUND`；传请求连接使审核落在桥的事务里 |
| 预检 | 采购 `PUVouchCanSign("01"或"02", cPBVCode, bCancel, msg)`，销售 `SAVouchCanSign("26"或"27", cSBVCode, bCancel, msg)`，by-ref `{3}`，`msg` 以空串起 | true 可审核；false 时 `msg` 为原因。弃审时 `bCancel=true` |
| 审核 | `Sign_PurBill(条件, msg)` / `Sign_SaleBill(条件, msg)`，by-ref `{1}`，`msg` 以空串起 | true 为成功；false 时 `msg` 为 U8 原文 |
| 弃审 | `CancelSign_PurBill(条件, msg)` / `CancelSign_SaleBill(条件, msg)`，同一条件，by-ref `{1}` | 清审核人、审核日期，删除原始往来明细行 |

- 条件：采购 `<condition type='0' PBVID='<PBVID>' cVouchType='01' cVouchID='<cPBVCode>' bneedcheck='1'/>`；销售 `<condition type='0' SBVID='<SBVID>' cVouchType='26' cVouchID='<cSBVCode>' bneedcheck='1'/>`。属性名区分大小写，值需转义；不带 `cLink`、`Ufts`、`bFirst`。
- 条件中缺 `PBVID`（销售 `SBVID`）时报「使用 Null 无效」（VB6 运行时错误 94），发生在任何 SQL 之前。`msg` 以 Null 起也可能报 94，一律以空串起。不要预先创建 `Info_PU` / `VoucherCO_PU`。
- 事务：`Sign_PurBill` / `CancelSign_PurBill` 在请求连接的事务里执行（`@@TRANCOUNT` 为 1），回滚可撤销全部改动。桥照常包 `CoTrans`，提交前核对审核人和登记行，提交后在新连接上回读。
- 采购审核写：`PurBillVouch.cPBVVerifier` = 操作员姓名、`dverifydate` = 登录日期；每张发票一条 `Ap_Detail`（`cFlag=AP`，`cVouchType` = `cProcStyle` = `01`/`02`，`cCancelNo` = `JZ` + 类型 + 单号，`iCAmount` = 金额，`cSign=Z`，`iPeriod` = 登录月份，`cCheckMan` = 操作员姓名，`cPZid` 空）。不生成凭证，也不自动核销。已应付审核的发票表体都有 `PurBillVouchs.cClue`（AP 线索号），U8 的条件另带 `cClue Is Null`。
- 销售审核写 `SaleBillVouch.cVerifier`（应收审核人；`cChecker` 是销售复核）、`dArverifydate`、`dArverifysystime` 和 `Ar_Detail` 行。
- 桥调用前查：已复核（采购 `cVerifier`、销售 `cChecker`）、未审核、`IsWfControlled` / `iswfcontrolled` 为 0、采购 `iNetLock` 为 0、表体无 `cClue`、登录日期所在年月 `GL_mend.bflag_AP` / `bflag_AR` 未结账；弃审另查：往来明细无 `cPZid`、无 `cProcStyle` 不等于单据类型的行、无以本单为对方单据（`cCoVouchType` / `cCoVouchID`）的行、审核登记行所在期间未结账。
- 往来科目：直接调 `Sign_*` 时原始往来明细行的 `cCode` 为空，而 U8 客户端审核时该列为往来控制科目。桥在同一事务里逐行调 `clsPub_AP.CusVenToCtrlKMForSAPU(往来单位, 币种, 销售 / 采购类型, 存货, "AR"|"AP")`（按值 5 个参数）补 `cCode`；销售 / 采购类型取 `SaleBillVouch.cVouchType` / `PurBillVouch.cPBVBillType`。给了存货时该函数先认存货分类的科目，科目币种与单据不同就返回空，不再看往来单位的设置（实测：外币发票，单位有外币科目而存货分类设的是本币科目）；桥此时把存货留空再取一次，得到往来单位自己的科目，与客户端审核的外币发票一致。两次都返回空则整笔回滚，409「取不到往来单位 … 的往来控制科目，请先在 U8 应收应付的科目设置里设好」，不猜科目。
- 功能权限：`AP050104` / `AR050104`。

### 核销（`U8ApCancel.cLsCancel`）

应收（应付）款管理的手工核销：收款单（付款单）对销售发票、应收单（采购发票、应付单）。组件为 VB6 的 `U8ApCancel.cLsCancel`（`ufcomsql` 目录），U8 界面和信用证模块都是拼一段 XML 交给它的 `Save`。.NET 侧无核销接口。

| 步骤 | 调用 | 说明 |
| --- | --- | --- |
| 初始化 | `hx.Init(login, "AR"或"AP", conn)` by-ref `{0,2}`，`conn` 为请求连接 | 返回 true。第二个参数只能是 `AR` / `AP`，不要传 `clsAccount_AP` |
| 核销 | `hx.Save(xml)` by-ref `{0}` | true 为成功。执行后参数被改写为 `<root/>` |

- 调用前不设任何属性（`dDate`、`cRPFlag`、`cSelectCols`、`bVouStyleZb` 都不设）：`Save` 自己从报文读 `bsamehx`、`cdwcode`、`crpflag`、`dhxdate`。把 `dDate` 按字符串设会在赋值时报 VB 错误 13。
- `hx.cCancelNo` 不可读（`DISP_E_UNKNOWNNAME`）。新核销号从 `Save` 之后新写的往来明细行取（`Auto_ID` 大于调用前最大值、`cProcStyle='9P'`、`cVouchType` / `cVouchID` 为收付款单）。
- 事务：`Save` 在 `Init` 给的连接上执行，不自行 `BeginTrans`（`@@TRANCOUNT` 为 1，回滚撤销全部改动）。桥照常包 `CoTrans`。核销号计数（`Ap_CancelNo`）回滚后可能不退，只留断号。
- 以 `AR` / `AP` 登录时，`Save` 不查登录日期、期间是否结账、单据锁（这组检查只在登录子系统为 `PO` 时启用）。桥自行检查：单据已审核、往来单位一致、余额够、核销日期不早于单据日期和应收（应付）启用日期（`AccInformation` 的 `dARStartDate` / `dAPStartDate`）、审批流和采购发票网络锁、核销日期所在期间未结账。不检查 `LockVouch` 表。
- 期间：`Save` 用 `SELECT iId, iYear FROM UA_Period WHERE cAcc_id=… AND dBegin<=日期 AND dEnd>=日期 AND (bIsDelete=0 or bisdelete is null)` 确定期间号，写入 9P 行的 `iPeriod`。会计期间不一定是自然月；桥同样按 `UFSYSTEM..UA_Period` 找期间，再查 `GL_mend` 该期的 `bflag_AR` / `bflag_AP`。
- 余额口径（与 `Save` 相同）：`Ar_Detail` / `Ap_Detail` 上 `cCoVouchType`、`cCoVouchID` 为被核销单据，`cDwCode` 为往来单位，`iBVid` 为行，`iFlag<3`（`iFlag` 为 NULL 的行不算，不要写成 `isnull(iFlag,0)<3`），`sum(iDAmount_f-iCAmount_f)`（应付相反）。被核销单据必须有原始行（已应收 / 应付审核）且余额不为 0。发票原始行的 `iBVid` 是 `SaleBillVouchs.AutoID` / `PurBillVouchs.ID`；应收单、应付单原始行 `iBVid` 为 0，按整单核销。
- 应付的往来单位看往来明细的 `cDwCode`，不看采购发票表头 `cVenCode`：开票单位 `cUnitCode` 可能与 `cVenCode` 不同，往来明细记的是 `cUnitCode`。

报文用 DOM 生成：

```xml
<canceldata cdwcode="C900001" crpflag="AR" dhxdate="2026-01-28" bsamehx="True">
  <close cdwcode="C900001" cexchname="人民币" cjsdnum="SK0000000001" crpflag="AR" djsddate="2026-01-05"
         bprepay="0" iexchrate="1" id="<Ap_CloseBills.ID>" ijsdhxamount_f="6.00" ijsdhxamount="6.00">
    <vouch cvouchtype="26" cvouchcode="SOZP0000000001" dvouchdate="2026-01-07" cinvcode="" cdigest=""
           iinvid="<iBVid>" cexchname="人民币" iexchrate="1" icancelamount_f="6.00" icancelamount="6.00"
           bcancelall="false" hxstyle="3"/>
  </close>
</canceldata>
```

- `vouch` 必须是 `close` 的子节点，每张被核销单据（按行核销时每行）一个。写成平级时 `Save` 找不到 `vouch`，会走「收付款单自己核销自己」的分支。
- **落行看核销方式。** 应收（应付）选项「核销方式」`AccInformation` 的 `iGatherVertStyle`（应付 `iDealVertStyle`）为 3 时按行核销：`Save` 把每个 `vouch` 的金额落在它的 `iinvid` 那一行，超过该行余额时返回 false、什么都不写；`iinvid` 为 0 时按行先后（`iBVid` 升序）分摊。为其他值（如 2）时不看 `iinvid`：每个 `vouch` 都按行先后冲有余额的行，同一次 `Save` 里各 `vouch` 都用 `Save` 之前读的余额。测试账套实测（事务内回滚）：

  | 账套核销方式 | 每行一个 `vouch`、乱序 | 只给后面一行 | 同一张发票两行各一个 `vouch` | 一个 `vouch` 超过所给行的余额 | `iinvid` 为 0 |
  | --- | --- | --- | --- | --- | --- |
  | 3 | 各落在所给的行 | 落在该行 | 各落在所给的行 | `Save` 返回 false | 按行先后分摊 |
  | 2 | 都从第一行冲起，第一行变负 | 落在第一行 | 第一行变负 | 按行先后分摊 | 按行先后分摊 |

  - `vouch` 带属性 `hxstyle="3"` 时这个 `vouch` 按行核销，不论选项和线程记住的方式：选项为 2 的账套上先做一次普通核销（记住 2）之后，`hxstyle="3"` 的 `vouch` 仍落在所给的行。它只管所在的 `vouch`：同一次 `Save` 里不带它的 `vouch` 照旧按行先后（整张 `iinvid` 0 的 `vouch` 与带 `hxstyle` 的行 `vouch` 混在一起，先后两种顺序都各按各的落），也不影响之后的 `Save`。`hxstyle="3"` 加在 `iinvid` 为 0 的整张 `vouch` 上仍按行先后分摊。写在 `close`、`canceldata` 上无效；`hxstyle` 为 1、2 不会把按行核销改回按行先后。
  - 选项 U8 只读一次：同一进程（探针只有一条线程，未区分进程与线程）里第一次 `Save` 时读到的值一直沿用，之后在本连接的事务里改选项、重新登录（新的登录对象和连接）、换新的 `cLsCancel` 都不再重读；进程里第一次核销之前在事务里改，按改后的值；提交后新开的进程按新值。是否按账套分别记住未实测（探针只能登录一个账套）。桥按操作员固定写线程、不分账套，所以不能靠选项：整张核销写一个 `vouch`、`iinvid` 为 0，两种方式下都按行先后分摊；按行核销每行一个 `vouch`；选项为 3 的账套上发票的每个 `vouch`（含整张）都带 `hxstyle="3"`。
  - 桥只在选项为 3 的账套上收按行核销（选项为 2 时 U8 客户端的核销界面也是一张发票一行），选项读库（`WriteoffSql.LineMode`）。选项为 2 的账套上，按行给的金额恰好等于按行先后分摊的结果时合并成整张核销，否则拒绝。
  - 选项为 3 的账套上，U8 客户端的手工核销也会不按 `iBVid` 先后落行（例如按发货日期先后核销各行）。
  - 改动之前桥在每张发票只写一个 `vouch`、`iinvid` 取第一行有余额的行：选项为 3 时金额超过第一行余额的整张核销被 U8 拒绝（`Save` 返回 false）。此前的实测（每张发票只能整张核销）是在选项为 2 的账套上做的。

- 红票对冲 `AP_JZ_Red` 的 `redvouch` / `bluevouch` 同样看线程记住的核销方式（实测，红字应收单对多行蓝字发票）：为 2 时按行先后（两行蓝字发票拆成两个 `bluevouch` 时 9N 行与请求不符，只给后面一行时落在第一行；整张一个 `bluevouch` 按行先后分摊；`iinvid` 为 0 同样）；为 3 时按 `iinvid` 落行，`iinvid` 指向第一行而金额超过该行余额时**蓝字一侧一行都不写，红字一侧照写、照样返回处理号**（桥的逐行核对会拦下、回滚），`iinvid` 为 0 时按行先后分摊。`bluevouch` 带 `hxstyle="3"` 时落在所给的行，但红字一侧不写，不要用。所以桥每张单据一个 vouch、`iinvid` 一律 0。应收冲应付、并账的处理行是桥自己写的，按给的行落账。多行红字发票（红字一侧两行以上）尚未在测试账套上实测，桥按同样规则处理，分摊不符时事务里核对回滚。取消 9N 时应收单 / 应付单表头余额 `iRAmount*` 按表头金额 `iAmount_f` 的符号加回 |借+贷|（实测：红字应收单表头金额为正，对冲时表头余额减少，处理行为正）。表头余额与往来明细上该单据的余额（`cCoVouchType` / `cCoVouchID` 即该单据、`iFlag<3`、跨往来单位合计）是两处独立的记账：测试账套全部已审应收单 / 应付单两者绝对值相等，红字单符号相反，桥取消处理时按两者绝对值的差额不变核对。
- `close` 的 `id` 是收付款单表体行 `Ap_CloseBills.ID`，不是表头 `iID`；`Save` 按它重读收付款单行，其余收付款单字段以库为准。`ijsdhxamount*` 是该行本次核销合计。
- `bcancelall` 必须带（小写 `false`），缺失报 VB 错误 13。数值、日期、布尔属性缺失同样报 13（缺失属性被转成空串后再 `CDbl` / `CCur` / `CDate` / `CBool`）。`vouch` 上的 `iexchrate`、`cexchname` 都要写。不要写 `guid`（空串进 uuid 字段报错）。
- 布尔：根上 `bsamehx="True"`，`bprepay` 写 `0` / `1`（收付款单行的 `bPrePay`），`bcancelall="false"`。金额不带千分位。日期 `yyyy-MM-dd`，不带时间。
- 外币：`close` 和每个 `vouch` 的 `cexchname`、`iexchrate` 都写收付款单的；`*_f` 为原币，`ijsdhxamount` / `icancelamount` 为本币 = 原币 × 收付款单汇率四舍五入到分，`close` 按合计折算、各 `vouch` 逐个折算、尾差按 0.01 从第一个 `vouch` 起摊（U8 自己的外币核销：收付款单冲减行始终等于各行本币之和；各行绝大多数等于自己的折算值，尾差落在某一行，八行的一批里有一行差 0.03）。单据自身汇率与收付款单不同产生的差额由期末汇兑损益 `9M`（`SYRAR…`）另记，不在 `Save` 里。一个核销号内不混用汇率。
- 写入：`Ar_Detail` / `Ap_Detail` 插 `cProcStyle='9P'` 行，带同一新 `cCancelNo`（`HXAR` / `HXAP` 加 13 位数字）：每个分到金额的被核销单据行一条（`cVouchType` / `cVouchID` 为收付款单，`cCoVouchType` / `cCoVouchID` 为被核销单据，`iBVid` 为该行，应收记贷方、应付记借方），另有一条收付款单自身的冲减行（`iBVid=0`，金额为负）；`Ap_CloseBills.iRAmt_f` / `iRAmt` / `iRAmt_s` 减核销额；`Ap_CloseBill.cCancelMan` 为空时写入；回写销售发票 `SaleBillVouchs.iExchSum`（`iMoneySum`）、采购发票 `PurBillVouchs.iOriTotal`（`iTotal`）、应收应付单 `Ap_Vouch.iRAmount*`。不生成凭证。
- 预收（`bPrePay=1`）行核销时 `Save` 可能另插 `Ap_CloseBills` 行（`iType=1`），余额核对需计入这些新行。
- 退款单核销（`AR 49` 客户退款、`AP 48` 供应商退款对红字发票或红字应收应付单）：调用方传正数金额，XML `<close>` 的 `ijsdhxamount*` 与 `<vouch>` 的 `icancelamount*` 必须写**负数**，`Save` 才按退款方向回写余额并写 `9P` 行。
- 按规则核销（`AccInformation.iHxRule != 0`）：
  - `iHxRule` 为位掩码（bit 0 部门、bit 1 业务员、bit 2 合同、bit 3 订单、bit 4 项目、bit 5 发货单；`AA_Enum` 中 `AR.HxRule` 为 0–63、`AP.HxRule` 为 0–31，不含 bit 32）。AR 6 个单比特（组合掩码由单比特探针推断）与 AP 5 个单比特（1/2/4/8/16）及 AP 组合掩码 31 均已在测试通道实测：`cLsCancel.Save`（AR 与 AP 相同）仅读取 `<vouch>` 上与往来明细表同名的规则属性 `cdeptcode` / `cperson` / `ccontractid` / `corderno` / `citem_class` + `citemcode`（AR 另含 `cdlcode`）用于定位目标单据余额，`<close>` 由 `Save` 按 `id` 重读 `Ap_CloseBills` 且忽略 `<close>` 上的规则属性，故桥不再在 `<close>` 上写规则属性；`<vouch>` 缺属性或不符时 `Save` 返回 false，一致时返回 true 并写 2 条 `9P` 行（两侧均为空时写空串返回 true）。
  - 实测 AP 下 `iHxRule=32` 被 `Save` 忽略（缺属性与不符均返回 true），故 AP 仅放开 `1–31`，超出部分（含 bit 32）409 拒绝（「应付账套核销规则 iHxRule=… 含 U8 应付不支持的条件」）；`Save` 本身不校验收付款单与目标单据的规则字段是否一致，因此手工核销与自动核销均由桥在 `iHxRule != 0` 时按共享位表（`ArapWriteoffRule.cs` / `WriteoffRuleSpec`）强制校验掩码键（手工不符直接 409），多行单据在启用位上各行值不同时手工核销 409 拒绝、自动核销跳过并在响应 `skipped` 中报告。
  - AP 选项 `bAPAutoCancelWithHxRule`（应付付款申请单自动核销未按核销规则核销）仅约束付款申请单触发的自动核销，桥不执行该流程且 `arap/writeoff/auto` 已按 `iHxRule` 校验掩码键并经 `cLsCancel.Save` 写入，因此桥不因该选项拒绝自动核销。
- 事务里的核对抛错时先看 `@@TRANCOUNT`：已为 0 说明数据库已回滚（如死锁牺牲品），未写入任何数据，返回 503。

### 自动核销（不用 `cLsCancel.AutoCancel`）

- `cLsCancel.AutoCancel(m_GECondition, m_JSDCondition, m_DJCondition, sXml, bReport, ByRef xmlReport, ByRef errMsg)` 在事务中调用时返回 true、`xmlReport` / `errMsg` 为空串，但不写任何 9P 行、余额不变（它依赖 U8 定时核销的上下文），不要用。U8 界面的自动核销同样不调它，而是自行配对后走同一个 `Save`。
- 桥同样自行按 U8 规则配对，每行收付款单拼一份 `canceldata`（一个 `close`、每张单据一个 `vouch`：同一张发票分到的几行合并，U8 按行先后分摊，与配对顺序相同），逐批 `Save`，全部在一个事务里。
- U8 的配对：同一往来单位下有余额的结算单（`cCoVouchType` 48 / 49，含退款单配同号红字单据）对有余额的发票、应收应付单；`iHxRule=0` 时不按维度配对，AR `1–63`（6 个单比特实测，组合掩码由单比特探针推断） / AP `1–31` 时按位掩码对应字段相等配对（空值与空值相等；超出 AR 1–63 或 AP 1–31 均 409），并在 `<vouch>` 上带齐对应 XML 规则属性。并账后明细余额落在其他单位名下的收付款单、或启用规则位上各行值不一致的多行单据在自动核销中跳过并在响应 `skipped` 中报告。桥的排序为单据日期、主键 / 单号、行。
- `Save` 不查日期、期间、锁（见「核销」），每一批由桥在事务里检查。
- 预收 / 预付行（`bprepay="1"`）缺省不纳入，请求 `include_prepay: true` 时纳入。外币只在同币种之间配对，不比较单据汇率。
- 桥每次最多 200 行单据，分到最多 20 批。

### 取消核销

- 没有可调用的组件。`cLsCancel.ACCJZ_Cancel(cType, cID, bKeepClue)` 传 `HX` / `AR` / `9P` 都返回 true 但不执行任何 SQL。U8 界面「其他处理 → 取消操作」直接执行 SQL，不开事务；列表条件 `cProcStyle=N'9P' and cVouchType<>cCoVouchType and cVouchType<>N'9O' and cpzid is null and cflag=N'AR'`。桥在一个事务里执行同样的 SQL（已实测核对）。
- 取消前检查：`GL_mend` 上核销批次所在会计期间 `bFlag_AR` / `bFlag_AP = 1` 时拒绝；存储过程 `AR_ExistUnAuditCloseBill`（无参数，全账套：`Ap_CloseBill.cFlag='AR'`、未审核、`iType<2`、无核销号）返回 1 时拒绝，应付侧无对应过程；`cPZid` 非空的核销需先删凭证。U8 用 `LockVouch` 给收付款单和发票加锁；桥不写、不查 `LockVouch`，靠事务内的 `UPDLOCK, HOLDLOCK` 和同侧串行。
- 本批之后同一单据上（作为对方单据或本单据，`Auto_ID` 更大、核销号不同）有审核登记（Sign）以外的任何处理时，不能取消前面的批次。桥不列举处理方式（实际会出现 `9P`、`9N` 红票对冲 `HRAR…` / `HPAP…`、`9M`、`9E`、`9I`、`9J`、`9A`、`9C`、`9D`、`BZ` 等），而是排除 Sign 行：`cProcStyle` 为 `26`、`27`、`R0`、`48`、`49`、`01`、`02`、`P0`，或等于该行的 `cVouchType`（如期初 `50`）。
- 按核销号读整批（取消时带 `UPDLOCK, HOLDLOCK`）一律带 `cProcStyle=N'9P' AND cCancelNo=? AND cFlag=?`：往来明细上含 `cCancelNo` 的索引只有 `INDEX_Ar_Detail_HXZD` / `INDEX_Ap_Detail_HXZD`（`cProcStyle, cCancelNo, cFlag`），只带 `cCancelNo` 会整索引扫描，在事务里还会把范围锁挂满整个索引、挡住所有往来明细插入。`HX` 前缀的核销号只出现在 `9P` 行上。
- 顺序（一个事务）：带锁快照整批 9P 行（单张收付款单或退款单、无合同、同币种同汇率、同期间、非收付对冲）→ 收付款单行 `Ap_CloseBills.iRAmt_f/iRAmt/iRAmt_s` 恢复：正常收付款单（`AR 48` / `AP 49`）加 `-(借+贷)`，退款单（`AR 49` / `AP 48`）加 `+(借+贷)` → `Ap_Vouch`（`R0` / `P0`）`iRAmount_f/iRAmount` 在 `cSign='F'` 时加 `-(借+贷)`、其余加 `+(借+贷)`，`iRAmount_s` 按 `iAmount_s * iRAmount_f / iAmount_f` 重算 → 销售发票：建 `#ap_SaleBillVouchHXdata(autoid, iexchsum, imoneysum)`，按 U8 原句填（含 `csign='F'` 分支保持 U8 原文），再调 `Ussaupdispatch.clsWrite2Bill.UpdateBillForAR(ByRef 连接, ByRef "#ap_SaleBillVouchHXdata") As String`（不调 `Init`；by-ref `{0,1}`；返回空串为成功，非空为错误原文；使用传入的连接，临时表和事务都是桥的）。它除 `SaleBillVouchs.iExchSum/iMoneySum` 外还回写 `so_sodetails`、`dispatchlists` 的累计核销和 `sa_creditsum.fblsum`，不要只改发票 → 采购发票：经 `#ap_PurBillVouchHXdata` → `#billtmp` 回写 `PurBillVouchs.iOriTotal/iTotal`，不调 `UpdateBillForAP` → 收付款单各行 `SUM(iRAmt_f-iAmt_f)` 均为 0 时 `Ap_CloseBill.cCancelMan=NULL, bPrepay=0` → `DELETE ... WHERE cProcStyle=N'9P' AND cCancelNo=… AND (cflag=… OR cbustype=N'代理进口')`。提交前另校验 `0 <= |iRAmt_f| <= |iAmt_f|`（同号）独立不变量。
- 实测 `AccInformation` 的 `bAR2Cancel` / `bAP2Cancel` 含义为「提升取消核销回写销售发票效率」/「提升取消核销回写采购发票效率」，不是「保留线索」开关；取消始终走删行路径。`bCancelKeepAddAll` 是存货核算的选项，与此无关。
- 临时表要在不带参数的批里建（`Connection.Execute`；带参数的语句走 `sp_executesql`，其中建的 `#` 表出了那层即消失），批内用 `SET NOCOUNT ON` / `OFF` 包住，避免行数消息把后续语句卡在结果集里。
- `Ap_CloseBills` 上的触发器 `TR_Ap_CloseBills` 在不同账套可能启用或停用，不能假定一致。
- 功能权限：取消核销、取消处理为 U8「取消操作」`AR0807` / `AP0807`。

### 应收冲应付（`9I` / `9J`）与并账（`BZ`）补充

- U8 样本与测试通道核查结果：`BZ`（并账）仅见发票与应收应付单（`26`、`R0`、`01`、`P0`），无 `48` / `49` 样本；`9I` / `9J` 中无既有 `48 ↔ 49` 或既有 `48 ↔ 蓝字 P0` 样本（仅见单侧应收 / 应付在对方为空时由 U8 自动生成 `49` / `48` 预收付单，以及 AR `48` 在应付为空时由 U8 自动生成 `P0` 应付单、`cCoVouchType='9I'`、`iFlag=1` 贷方）。因此 `arap/transfer` 与 `arap/merge` 暂不放开 `48` / `49` 及 `generate_prepay`（未取得 U8 样本或尚无对应 `arap/process/cancel` 取消链路）。

### 制单、取消制单（桥拼分录 + U8 应用服务）

- 没有无界面的制单组件：U8 界面的凭证由总账组件写入；`MakeVouchers` 签名不明；`U8ApCancel.cLsCancel.SaveAccVouch*` 只做核销制单；`UFAPBO.ClsAccVouch.CreateAccVouchByPush` 是暂估应收。都不要用。
- 桥的做法：按 U8 规则拼分录，经本机 U8 应用服务 `U8FAGHttpPool` `voucher/SaveVoucher`（`GlSaveSvc.Insert`，带 `coutsysname` = `AR` / `AP` 及全部来源列与受控锁标志，自行提交，不能包 `CoTrans`）保存并按 `coutno_id` 与发送前 `i_id` 高水位回读核对，再在桥的事务里执行与 U8 相同的回写。一张单据一张凭证，或同类型多张单据合并为一张（见下文「合并制单」）。以下分录规则已与 U8 客户端生成的凭证逐张核对。
- 往来科目取原始往来明细的 `cCode`（来自控制科目设置 `AP_CtrlCodeSet`，见「发票的应付审核、应收审核」）。销售发票收入 / 销项税、采购发票采购 / 进项税、应收应付单税金：先查对方科目设置 `AP_OppCodeSet`，无匹配行时用基本科目设置 `Ap_InputCode`（`cNote_f`：`xssrkm` 销售收入、`xssjkm` 应交增值税、`cgkm` 采购、`cgsjkm` 采购税金、`kzkm` 控制、`prekm` 预收付、`pjkm` 票据；`cFlag` R / P，`cArCode` / `cApCode`，`iyear`）。税额按基本科目，不按税率区分科目。存货分类按前缀匹配、组合键的优先级是桥定的规则，未与 U8 客户端逐项对照。
- 金额：销售发票往来 = 明细 `iDAmount`（= 表体 `iNatSum`），收入 = 表体 `iNatMoney`，税 = `iNatTax`；采购发票 `iMoney` / `iTaxPrice` / 明细 `iCAmount`；收付款单全部取往来明细：`iFlag=6` 结算行（`cCode` 为现金、银行或票据科目，带 `cSSCode`），`iFlag=0` 往来行，`iFlag=3` 票据登记行（与结算行同科目同金额，不出分录，只回写 `cPZid`）；应收应付单对方 = 表体 `Ap_Vouchs.cCode`、`iNoTaxAmount`，税 = `iNatTax`。明细 `iBVid` 即发票表体主键。
- 同科目同辅助项合并，只在一张单据之内（往来行在合并凭证里也不跨单据合并，见下文「合并制单」）：多行应收明细合成一行借方；收入按科目 + 项目（存货）合并，税金按科目合并。选项 `AccInformation` 的 `cCaption`：`bYPzKMHB`「应收单(应付单)表体科目合并」、`bSPzKMHB`「收付款单制单表体科目合并」，缺省都是 True。**销售发票不看这两个选项，总是合并**：两个选项都是 False 的账套里，有 2 行以上往来明细、由 U8 制单的销售发票凭证 236 张全部是往来行数 = 不同（往来科目，客户）数（实际都是 1 行）、收入行数 = 不同（科目，存货）数、税金行数 = 不同税金科目数，另 1 张价税合计为 0 没有往来行，1 张逐行一条（制单人与日期看是桥此前在选项关时拼的，不算 U8 自己的制单）；选项为 True 的账套 746 张同样形状，例外只有 7 张外币发票（往来科目核算外币，往来按存货分行；桥不支持外币制单）和 1 张没有往来行的。例：6 行同一存货的发票，凭证 3 行（往来、收入带存货项目且数量为 6 行之和、销项税），6 行往来明细的 `ino_id` 都是 1。应收单、收付款单在选项为 False 的账套里没有多行（同科目）制单的数据，桥仍按选项（False 时每行一条分录）；采购发票所有账套应付选项都是 True，桥按 `bYPzKMHB`，选项为 False 的行为未观察到。借方在前。摘要为往来明细的 `cDigest`。凭证类别：银行收款「收」、付款「付」，票据收款和发票、应收应付单「转」（`dsign` 只有收付转，不用总账的 `cSignDefaultCw`）。`doutbilldate` 等于 `dbill_date`。
- 辅助项只按科目要求填：`1122*` 客户、`2202*` 供应商、`6001*` 项目（大类 `ch` 存货核算，`fitem.ctable='inventory'`，项目编码即存货编码），`1401` / `2221*` 无；部门、个人不从发票抄到往来行。有客户 / 供应商的行 `cname` 为业务员姓名，无业务员时写 `-`。现金流量挂在对方行上，项目取自 `GL_CashItemDataSource`（`cDataSource` 科目前缀，`bDir` 1 借方、0 贷方，注意起止日期）：收款 `1122` 贷方 → `01`，付款 `2202` 借方 → `04`。
- 来源列：`coutsysname` = AR / AP，`coutsign`（发票、应收单同 flag；付款单 `RP`；收款单桥写 AR；应付单写 `AR`），`coutno_id` = 外部业务号，`coutbillsign` = 单据类型，`coutid` = 单号，`coutaccset` = 账套号，`ioutyear` / `ioutperiod` = 制单日期的年月，`bvouchAddordele=1`，受控科目（`code.cother` 非空，`AR` / `AP`）行 `bvalueedit`、`bPCSedit`、`bCusSupInput` 为 0、`ccodecontrol` = `cother`，其余行这三列为 1、`ccodecontrol='! AR AP #'`（应收、应付两侧，发票、收付款单、应收应付单相同；U8 客户端修改凭证时照抄不重算），`doutdate` = 该行来源单据的单据日期（`doutbilldate` 是制单日期），`ctext1` / `ctext2` 为 NULL，`GL_CodeRemark` 通常每个分录一行（少数 U8 凭证没有；桥一律写），`bvouchmoneyhold=0`，`iprice=0`（U8 制单带数量也不写单价；U8 客户端修改凭证保存后才按总账选项 `iPriceDecDgt` 写舍入后的单价），`idoc` ≥ 1。`voucher/SaveVoucher`（`GlCarry`）保存时即原样写入来源表头列、逐行来源与受控锁标志、`GL_CashTable.csign` 及 `cpzchcode`，不留 `GL_mvcontrol` 锁行；回写事务再补 `iprice=0`、`GL_CodeRemark`（幂等，只改未记账的这一张）并回写往来明细与单据。
- 外部业务号不是 `GL_accvouch` 的最大号，而是 `Ap_CancelNo`（`cType='PZ'`，`cFlag` AR / AP / GL / IA 各一行）加一；格式为 AR / AP 加 13 位补零。U8 客户端取号是先读后 `update … where iCancelNo<n`，读时不等待其他会话的 `UPDLOCK`，两边可能取到同一个号；桥带锁取号（已占用则往后跳），提交前再核对，撞号则回滚、删除本凭证、409。
- 防重复制单：`voucher/SaveVoucher` 自行提交，之后任何一步出错都返回 504，此时凭证可能已在总账而往来明细还没有 `cPZid`。因此制单前另查总账：已有 `coutbillsign` = 单据类型、`coutid` = 单号、`coutsysname` 为本系统或 `GL` 的凭证，且其 `coutno_id` 未被本单任何往来明细引用，即 409 并点名该凭证（存货核算的凭证可能也带发票的 `coutbillsign` / `coutid`，按制单系统排除）。`coutid` 不总是单号本身：U8 客户端修改凭证后各行改成「单号 分录号」（单号右补空格后接分录号，U8 制单有时也这样写），客户端插入的行为 NULL；按单据找凭证行一律认「等于单号，或以单号加空格开头」（`LIKE` 通配符转义），是否回写看往来明细的 `cPZid`。
- 退款单（供应商退款 `AP`/`48`、客户退款 `AR`/`49`）：审核时写的往来明细为负数。U8 生成的退款凭证：供应商退款两行都在借方，往来科目（带供应商）借 −金额、银行科目借 +金额；客户退款两行都在贷方，往来科目（带客户）贷 −金额、银行科目贷 +金额；往来行在前，借贷合计可以为 0。桥照此生成红字分录；凭证类别供应商退款「收」、客户退款「付」；`coutsign` 为 `RP`；摘要缺省「收<供应商>退款」/「付<客户>退款」。现金流量挂在非现金行上，沿用该行的列和符号，项目方向按分录所在列取（含负数）。往来明细只认 `iFlag` 0 / 3 / 6，其他行或借贷不平 409。
- 现结 / 现付发票（往来明细有本发票 `cVouchType`/`cVouchID` 的 `cProcStyle='XJ'` 行）：仅在配置了 `enableReplicatedWrites=true` 且账套在 `testAccounts` 里的测试账套上走无界面 U8 制单引擎（`U8ApVoucher.Voucher_Proc.AP_ZD(list, bCheck=true, bHide=false)`）实现制单与取消制单（`arap/voucher`、`arap/voucher/delete`），在取得真实 U8 现结发票样本完成比对前不向非测试账套开放；非测试账套（正式账套）在 `arap/voucher`（单张或 `ids`）与待制单清单 `arap_pending_vouchers` 中保持原有 409 `state_mismatch`「现结发票请在 U8 客户端制单」与原待制单原因不变（新增现结发票仍拒绝）。进入引擎前先按发票自身原始行校验未制单与登记期间未结账（409）；保存后同步回写 `Ar_Detail` / `Ap_Detail`、发票表体 `cClue`（按 `isnull(cClue,'')=''` 保护；对 `iLink in (0,1,5,6)` 且 `AR`/`AP` 受控科目行同步写 `SaleBillVouchs.cIncomeSub` / `PurBillVouchs.cDebitHead` 及项目大类 / 编码 / 名称 `cItem_Class` / `cItemCode` / `cItemName` / `cItem_CName`，与 U8 一致）与关联 `Ap_CloseBill.cPzID`。
- U8 无界面制单引擎（`U8ApVoucher.Voucher_Proc`，桥 `ArapZdEngine` / `ArapZdSweep`）：
  - `AP_ZD(list, bCheck=true, bHide=false)` 可在 session 0 无界面运行（< 1s），内部经独立 `UfDatabase` 连接执行科目解析、`#ARPZ_hb` 合并与 `Ap_Proc_CancelNo` 取号，结果写入 `TmpZD1` / `TmpZD2`（表名不带方括号，防 `<TmpZD1>_fl` 语法破坏）与 `$vp.Pubzz.WbTableName`（`[tempdb]..[tmpuf_..._GL_VouchOther..._AR|AP]`）后直接返回 `False`。**禁止调用** `bCheck=false`、`AP_ZD_One`、`PZCancel`、`PZModify`（在 session 0 会弹出 `FrmZDKJ` / `US_PZ` 模态窗体挂死）。
  - 锁与挂死恢复（多桥同机同库严格隔离）：每个桥实例按「服务名 + 监听端口」的 SHA-256 前 6 位小写十六进制生成实例标签 `<tag>`（绝不使用主机名），将工作站命名为 `U8CO_<tag>_<12hex>`（≤ `LockVouch.cWorkStation` 的 30 字符上限）、临时表命名为 `tempdb..U8CO_<tag>_TmpZD[12]_<12hex>[_fl]`。调用 `AP_ZD` 前先查 `LockVouch`（`cVouchType='ZD'` 及目标批次号 / 单号），若被其他工作站持有直接 409「单据正在 U8 中制单，请稍后重试」。若 `AP_ZD` 意外挂死（例如未预见的模态对话框），桥的 `Watchdog` 在 3 分钟后将健康检查置 503、最多等 75 秒让其余工作线程收尾，随后强制结束进程（`FailFast`）由 Windows 服务恢复动作拉起。服务启动时 `ArapZdSweep`（使用独立 SQL 应用名 `u8co-zd-sweep`，以及未配 `sql.json` 时的首次登录 `NoteLogin` / 首次引擎调用 `SweepCurrentOnce` 兜底，进入即登记库为已处理，跳过或失败不再重复起线程；进程内有任何引擎调用在途时完全跳过清扫，引擎 `Enter` 则等待运行中的清扫结束，启动阶段异步不阻塞）仅清扫本实例 `<tag>` 的残留对象：① `tempdb` 仅删除严格匹配 `U8CO[_]<tag>[_]TmpZD[12][_]<12hex>[_fl]` 且 `tempdb.sys.tables.create_date` 超过 10 分钟的孤儿表；② `LockVouch` 表无时间戳列（仅含 `AutoID`/`cVouchType`/`ID`/`cAuth`/`cUser`/`cWorkStation`），因此仅在本桥 `allowedAccounts` 对应的在线 `UFDATA_<acc>_<year>` 账套库中，于桥（重）启动后每库执行一次，仅删除严格匹配 `U8CO[_]<tag>[_]<12hex>` 的锁行（`ZzPub` 的 `tmpuf_*` 常规/异常路径在 `finally` 精确删除，硬崩溃遗留交由 SQL Server 重启回收，清扫任务绝不碰其他桥实例或非本桥账套库）。
  - 规范化与边界保护：`AP_ZD` 返回后先断言请求连接 `@@TRANCOUNT == 0` 再进入保存；`WbTable` 有行但 `TmpZD1` 或 `TmpZD2` 缺失或为空时 fail closed 拒绝 500（固定错误文案）；`TmpZD1` 超 5000 行或 `TmpZD2` 超 200 行拒绝 409；按 `TmpZD2` 剥离 `WbTableName.coutid` 尾部 `cmergeno`，按 `code` 清理多余辅助项 / 非外币科目外币列 / 数量列 / 非现金银行非 `48`/`49` 行 `csettle`；对 `9P` / `9G` / `9H` / `XJ` 若 `TmpZD1` 存在 `iLink` 为 3 或 6 且受控科目为 `AR` / `AP` 的行（U8 保存时会为这类行补插 `iFlag=3` 派生往来明细），在保存前拒绝 409「U8 需要为该批次补记往来明细，桥暂未实现，请在 U8 客户端制单」；合并单据回写中未匹配到分录的 `iFlag=0` 行拒绝 409（不写 `ino_id=0`）；处理制单回写后核对本方每条非 `iFlag=6` 往来明细均已写入 `ino_id > 0`（`ProcEntryMismatch`）；坏账回写事务内重读 `iJtStyle` / `iBadAccDeal` 防止路由后变更。预演停在 `GlDryRun.SaveStop`（`U8FAGHttpPool voucher/SaveVoucher`）之前，不写总账凭证和单据回写，但已调用 U8 引擎并消耗一个外部业务号（`Ap_CancelNo` 不回退）且在调用期间短暂写入后清理 `LockVouch`。
  - 参数化回写范围：覆盖已解锁 AR/AP 核心分支——`Ar_Detail` / `Ap_Detail`（`cPZid`、`dPZDate`、`cGLSign`、`iGLno_id`、`isignseq`、`ino_id`，原始行另经 `ArapVoucherFill` 回写项目与摘要）、`SaleBillVouchs` / `PurBillVouchs`（仅 `2*` / `0*` / `XJ` 样式，带 `isnull(cClue,'')=''` 保护、`iLink in (0,1,5,6)` 过滤及受控行 `cIncomeSub` / `cDebitHead` + 项目四列，`9P` / `9G` 绝不写发票表体 `cClue`）与 `Ap_CloseBill` / `Ap_Vouch` 表头；不包含 U8 保存时的 `iFlag=3` 派生行补插（已前置 409 拒绝）以及外贸 / 合同 / 服务模块的附属回写表（`CM_Balance`、`SR_AGJSSerItems`、`IM_AgentSettleDetailCost`、`EX_INVOICE`、`AP_SecurityDeposit` 等）。
- 对方分录的借贷方向：U8 制单引擎只看单据方向，不看科目性质。测试账套 `use_engine` 预演：手工应收单的对方科目含损益类借方性质（营业成本、销售费用）、损益类贷方性质、资产类借方性质时，全部是贷方正数；应付单的对方科目不论性质全部是借方正数；与桥相同。应收单与销售发票合并引擎不收（上面的混合限制）。`U8ApVoucher.dll` 不读 `code.bproperty`（余额方向）和 `code.cclass`，应收选项里没有这类开关，总账选项 `KmDCCtrl`（科目方向控制）为否；凭证导入组件原样保存，也不换方向。账套里人工经客户端生成的应收单凭证，损益类借方性质科目都是借方负数，而同类的资产类科目两种方向都有，换了方向的分录仍在原位置（贷方分录之后），据此判断是在凭证界面手工改的。桥缺省同引擎，要换方向由调用方给 `opposite_accounts`（`ArapVoucherOpposite`）。
- 外币与红字单据制单：外币单据按往来明细和表体的原币金额与汇率写入外币分录（科目核算外币时写原币与汇率，本币科目只写本币）；红字发票与红字应收应付单照明细列方向记负数（红字）分录、表体数量为负时照带负数。
- 分录上的档案值按总账新增的规则再查一遍（部门末级、人员、客户、供应商、结算方式存在，现金流量项目未关闭）：`GL_CashItemDataSource` 可能指向已关闭的项目，不拦截则导入器要么笼统拒绝、要么照写。
- 回写：往来明细 `cPZid`、`dPZDate`、`cGLSign`、`iGLno_id`，`ino_id` 是该明细行所在分录的分录号（按行不按科目：辅助项不同或不合并时，同科目的几行明细各自是 1、2、3；合并成一行时都指向那一行），往来行、票据结算行有值，票据登记行（`iFlag=3`）跟同科目的结算行，银行 / 现金结算行为 NULL；`isignseq` = 凭证的会计期间（制单时写，不是审核时：单据登记期间与制单日期所在期间不同时取凭证的期间；审核登记、未制单时为 NULL；桥取消制单时清空（按数据推断：没有凭证的行都是 NULL，U8 自己取消制单是否清空未直接观察到）；处理行制单时同样写凭证期间），本单全部原始行都写；`csign` 不动。发票表体 `cClue` = 外部业务号（覆盖应付审核时写的线索号）、`cPZNum` = 类别 + `-` + 四位补零凭证号、`dSignDate`，销售 `cIncomeSub` / 采购 `cDebitHead` = 往来科目；`Ap_CloseBill` / `Ap_Vouch` 表头 `cPZID`、`cPZNum`、`doutbilldate`。
- 回写往来明细的辅助项、摘要：U8 客户端制单、修改凭证后，把原始往来明细（`Ar_Detail` / `Ap_Detail`，`cProcStyle = cVouchType`）按所在往来分录改写——`cItem_Class`、`cItemCode` = 分录的项目辅助项（往来科目不核算项目时为 NULL），`cItemName` 同（有项目时取项目档案名称：档案表取自 `fitem.ctable`，项目大类 `fitemss<大类>` 用 `citemcode` / `citemname`，存货核算 `inventory` 用 `cInvCode` / `cInvName`），`cDigest` = 分录摘要，后者只在应收 / 应付选项 `bFillbackDigest`（制单时回写摘要）为 1 时写，选项没有或为 0 时桥不动 `cDigest`。审核（`Sign_SaleBill`）按发票表体写进明细的项目和摘要因此在制单后被覆盖。桥的回写（`ArapVoucherFill`）只改本次刚写了 `ino_id` 的那批行，且要求分录科目等于明细的 `cCode`（科目对不上的不动，由凭证重做的提交前后核对拒绝）；`cCode` 不写（实测客户端行的 `cCode` 本来就等于分录科目）；与 `ino_id` 同一事务，重做同用。取消制单把 `ino_id` 与 `cPZid` 一起清（没有凭证的原始行 `ino_id` 都是 NULL；核销行 `9P` 另当别论）。账套库实测：全部已制单的原始明细行逐列对分录，应收、应付、发票、收付款单、其他应收应付单均无差异（只有此前未回写的桥制单行例外）。未验证：往来科目核算项目时的写法和名称列（实测账套没有）、选项为 0 时客户端是否保留审核时的摘要。
- 合并制单（`ids`）：合并选项（`bUniteDigest` / `bUniteSettle` / `bUniteNote` / `iUniteDefine`）全部关闭时仍走原有桥路径（每张各组各的分录、不跨单据合并，支持同侧混合类型及 `income_accounts` / `line_digests`；混合类型不收 `line_digests`，`income_accounts` 只收一张销售发票加一张应收单、键只认发票的行）；任一合并选项开启且未传 `income_accounts` / `with_arap_verify` 时经 `ArapZdEngine` 调用 U8 `#ARPZ_hb` 规则跨单据合并（如多张收款单应收贷方合并为一行、`idoc` = 单据张数、`TmpZD1`/`TmpZD2` 将各原明细行 `ino_id` 映射到合并后的分录）。核销制单（`9P`，批次前缀 `HXAR` / `HXAP`）已接入 `ArapZdEngine` 并升为第一级写入，受选项 `bHXNeedZd` 控制（关闭时 409，与 U8 界面一致）。`GL_accvouch.inid` 为 `smallint`，应收应付制单与处理制单的分录上限为 1000 行，`income_accounts` / `line_digests` 上限跟随 `LineCap.MaxLines`（缺省 500）。
- 取消制单（U8 删除凭证后的回写）：`SaleBillVouchs` / `PurBillVouchs` 按 `cClue` 清三列；`Ar_BadPara`、`AR_RZDetail`（连同 `cGLSign`、`iGLno_id`）、`Ap_Vouch`、`Ap_CloseBill`（连同 `cPreCode`）、`Ap_Note_Sub`、`CM_Balance` 按 `cPZID` 清；往来明细清 `cPZid`、`cGLSign`、`iGLno_id`、`isignseq`。桥支持单据原始行（含现结 `XJ`）及全部已支持的处理制单批次（`9I`、`9J`、`BZ`、`9M`、`9N`、`9A`/`9C`/`9D`/`9E`、`9F`/`9G`/`9H`、`9P`）生成的凭证；其中核销 `9P` 同 U8先删 `cProcStyle=N'9P' and iFlag=3` 派生行再清其余行凭证号。凭证本身按总账删除的规则删 `GL_CashTable`、`GL_CodeRemark`、`GL_accvouch`。U8 删除凭证的拒绝原文：「此凭证已记账，不能删除」「此凭证已审核，不能删除」「此凭证已经出纳签字，不能删除」「此凭证所在期间已结账，不能删除」。弃审前需先取消制单（`CancelSign` 拒绝有 `cPZid` 的单据）。
- 未验证：收款单的 `coutsign` 应为 AR 还是 RP。
- 功能权限：`AR0508` / `AP0508`（生成凭证）。

### 坏账处理

坏账计提、发生、收回及其取消、制单属第二级写入（复现 U8 界面执行的 SQL，已实测核对），开放条件同「应付票据」。正式账套请在 U8 客户端操作。

- 功能权限：计提 `AR050601`，坏账发生 `AR050602`，坏账收回 `AR050603`；取消走「取消操作」，制单走「制单处理」。没有可调用的组件：发生、收回的往来明细由 U8 用记录集 `AddNew` 写入（同转账 9I），参数行由 SQL 更新。处理方式名称在 `AP_VouchType_base`：9F 计提坏账、9G 坏账发生、9H 坏账收回。
- 处理号：三种都用 `Ap_CancelNo` 的 `cType=N'HZ'`、`cFlag=N'AR'`，即 `HZAR` + 13 位补零（如 `HZAR0000000000001`），无单独计数行；区分种类看往来明细的 `cProcStyle` 或参数行的 `cCancelNo`。
- 坏账准备参数 `Ar_BadPara`：每年一行（`iYear`、`iJtStyle` 计提方法、`nJtRate` 比率、`nQcYe`、`cHzCode` 坏账准备科目、`cDyCode` 对方科目、`dJtDate`、`iJtAmount`、`iRemainAmount`、`cProcStyle`、`cCancelNo`、`cPZID`）。科目只在这一行上，不在基本科目设置里。没有参数行时 `AccInformation` 应收的 `iBadAccDeal` 仍可能有值，U8 提示未设置坏账参数。账龄区间在 `Ar_BadAge`，`AccInformation` 的 `BadAgeAnalyseDate=1` 时按收款条件的信用天数推后。
- 坏账发生（9G）：可选单据 26 / 27 / 28 / 29 和 `Ap_VouchType like N'R%' and <> N'RZ'`（含期初 R0），不含收付款单；只选正余额，金额大于 0 且不超过余额。每张单据（行）一行 `cProcStyle=N'9G'` 的贷方明细（`iCAmount` / `iCAmount_f`，`cVouchType = cCoVouchType` 为原单据，`cCode` 为原单据的应收科目，`iBVid` 为发票行，`dRegDate = dPZDate`，`cPZid` 空），余额回写同转账：应收单 `Ap_Vouch.iRAmount*`，发票 `#ap_SaleBillVouchHXdata` + `UpdateBillForAR`。参数：`update Ar_BadPara set iRemainAmount=iRemainAmount-(金额) where autoid=(select max(autoid) from Ar_BadPara)`，不按年度；没有参数行时 U8 改 0 行仍保存，桥 409。
- 坏账收回（9H）：选该客户、该币种、未审核（`cCheckMan is null`）、未核销（`cCancelNo is null`）、`iType=0` 的收款单（48），不另建应收单。一行 `cProcStyle=N'9H'` 的借方明细挂在收款单上（`cVouchType = cCoVouchType = N'48'`，`iCoClosesID` 为收款单行），收款单表体 `iRAmt*` 清零；参数 `iRemainAmount += 金额`（同样按 `max(autoid)`）。取消时整张收款单复原（`iRAmt=iAmt`），因此收回金额必须等于收款单全部余额。
- 坏账收回经审核组件：U8 客户端做的 `9H` 只写借方处理行、用 SQL 填审核人，不写收款单自身的审核行（贷方），客户往来余额 Σ(`iDAmount`−`iCAmount`) 会多出收回金额。桥做坏账收回时在同一事务里先用 `UFAPBO.clsCloseBill.Sign` 审核收款单（写审核行 `cProcStyle=N'48'`、`cCancelNo=N'AR48'+单号`、`cCheckMan`、`dverifydate`），再写 `9H` 行（`cCode` 取收款单行的应收科目 `Ap_CloseBills.cKm`；表头 `cCode` 是结算科目，只在制单时作借方银行科目）、清零 `iRAmt*`、加参数余额，提交前核对该收款单的往来明细借贷相抵；取消时若收款单存在审核行（`@signed=1`）则调用 `CancelSign` 弃审，若为 U8 客户端所做、无审核行（`@signed=0`）则跳过 `CancelSign` 直接在事务里清空 `Ap_CloseBill.cCheckMan`/`dverifydate`/`dverifysystime` 并恢复 `iRAmt*`。`9H` 凭证（借 银行 / 贷 坏账准备）同时是该收款单的收款凭证，制单时一并回写收款单的审核行（如有）和表头 `cPzID` / `cPZNum` / `doutbilldate`，取消制单一并清掉。
- 计提（9F）与直接转销法（`iJtStyle=4`）：缺少登录年度 `Ar_BadPara` 参数行时，因未观察到 U8 计提自动补插的具体列值，桥不自动插行（9G / 9H 保持 U8 的 `max(autoid)` 行为并要求当年行已存在；9F 缺少当年行 409）。直接转销法（`iJtStyle=4`）计提（`9F`）与 `arap/bad_debt` 坏账发生 / 收回处理本身维持 409 拒绝；对已有 `9G` / `9H` 批次的制单（`arap/process/voucher`）已接入 `ArapZdEngine` 放开（引擎按 `AccInformation.AR.iBadAccDeal=4` 读取 `Ap_InputCode` 中 `cNote_f='hzrzkm'`、`cArCodeName=<币种>` 的损益科目（如资产减值损失类末级科目）；`9H` 要求 U8 标准双行 `Ar_Detail` 形态，单行不平时引擎平衡校验 409 拒绝）。基数 1/2/3 与增量更新同前。
- 制单：9F 取参数行（`dJtDate` 非空、`cPZid` 空），9G / 9H 取往来明细；凭证来源 `coutsign` 为 `JT`，取号族 `HZ`。分录：本币非直接转销法 9F / 9G / 9H 沿用原有路径（9F 借 `cDyCode` 贷 `cHzCode`；9G 借 `cHzCode` 贷原单据应收科目；9H 借收款单结算科目贷 `cHzCode`）；外币 `9G` 与直接转销法（`iJtStyle=4` / `iBadAccDeal=4`）下的 `9G` / `9H` 走 `ArapZdEngine` 生成分录并自动清理非外币科目上的多余外币列。回写：9F `Ar_BadPara.cPZID`（取消制单 `Update Ar_BadPara Set cPZID=null Where cPZID=…`），9G / 9H 往来明细的 `cPZid` / `cGLSign` / `iGLno_id`（`9H` 连同收款单审核行与表头）。
- 未与 U8 客户端对照：计提方法 3 的取数区间、取消坏账收回时参数余额的修改次数、9H 制单的借方银行科目、9F 制单是否写 `iFlag=3` 行。

## 6. 销售

登录 `SA`。`USSAServer.clsSystem`：`Init(login)`、`INIMySAInfor()`；然后 `VoucherCO_Sa.ClsVoucherCO_SA.Init(vt, login, conn, "CS", clsSystem)`，之后才设 `bManualTrans = true`。

| 单据 | VT | 卡片 | 数据来源 |
| --- | --- | --- | --- |
| 销售订单 | 12 | `17` | `SaleOrderQ`（`saleorderq.id=?`） |
| 蓝字发货单 | 9 | `01` | `Sales_FHD_T`（`sales_fhd_t.dlid=?`） |
| 退货单（红字发货单） | 10 | `03` | 同蓝字发货单（卡片 03 与 01 的扩展列相同） |
| 销售专用发票（`cVouchType` 26） | 0 | `07` | `SaleBillVouchZT` |
| 销售普通发票（27） | 2 | `13` | 同上 |
| 退货申请单 | 34 | `SA31` | `SA_ReturnsApplyMain` / `SA_ReturnsApplyDetail`（`GetVoucherData` 可读，桥直接查表） |

扩展列：`select cextendfield, cextendjoin from voucherextendinfo where cardnumber=? and cextendtype='T' and bextend='2'`，SQL 前加 `'' as editprop`。

| 操作 | 调用 | 要点 |
| --- | --- | --- |
| 读取 | `GetVoucherData(头, 体, id, true, "", (short)0)` | 第四个参数让 U8 按操作员数据权限过滤 |
| 审核、弃审 | `VerifyVouch(dom, bool)` | 空串为成功。「已审」看审核人 `cVerifier` 和审核日期 `dverifydate` 均非空；`iverifystate` 不能作审核标志 |
| 订单新增 | `GetDefaultVoucherDom` 取模板，`GetVoucherNO` 取号，`Save(头, 体, 0, vNewID)` | 表体要有预完工日期 `dPreMoDate`；组件不补预发货日期 `dPreDate`（不带则存空），桥按表头预发货、单据日期补；多计量单位存货要补计量单位组、单位、换算率、件数 |
| 订单修改 | `GetVoucherData` 读入，按 `editprop` 标行，`Save(头, 体, (short)1, vNewID)` | U8 不写修改人、修改日期，需自行写 |
| 订单关闭、打开 | `OrderClose(头, bClose)`（整单）或 `OrderClose(头, bClose, iSOsID)`（一行；多行逐行调，每次重新装表头） | 组件实测 `OrderClose` 可关闭未审核订单，接口按组件实测放开（审批在途仍 409 `workflow_enabled`）。整单关闭写表头与全部行关闭人；表头未关闭但部分行关闭时整单 `OrderClose(头, false)` 被 U8 拒「当前单据没有关闭!」，须按行打开 |
| 发货单 ← 销售订单 | 来源视图 `sale_RefSOVouch_T`（`id=?`）、`sale_RefSOVouch_B`（`isosid=?`），只拷目标 schema 中有的属性，跳过主键、单号、`ufts`、制单审核关闭人、累计数量等列。表头 `cvouchtype=05`、`breturnflag=0`、`editprop=A`，`GetVoucherNO` 取号后 `Save(…, 0)` | CO 自行增加订单行累计发货数 `iFHQuantity` |
| 发货单 ← 多张销售订单（`sources`） | 同上一行，同一组件、同一 `Save`：表头照第一张订单的 `sale_RefSOVouch_T` 抄，表体每行照自己的 `sale_RefSOVouch_B` 抄，`isosid`、`csocode`、`cordercode`、`iorderrowno` 写该行自己的订单 | 实测保存、修改、审核、变更、生成销售出库、弃审、删除成功，`Save` 留在调用方的事务里；各订单行 `iFHQuantity`、`iFHMoney` 分别回写和退回，出库行 `iorderdid`、`iordercode` 是自己的订单。`Save` 不核对各行的订单与表头是否一致：另一客户的订单行也照存，表头仍是第一张的客户，所以由桥核对。U8 客户端生成的单据也是这样：表头订单号、业务员取第一行的订单，各订单的业务员、表头自定义项可以不同，其余表头字段相同；桥照此，业务员取第一张来源 |
| 发货单删除 | `Delete(头, 体)`，删除前把每行 `editprop` 标为 `D` | 累计发货数回退 |
| 发货单修改 | VT 9 的 `GetVoucherData` 读入，表头、改的行 `editprop=M`，`Save(头, 体, (short)1, "")` by-ref `{3}` | 返回 null 为成功，留在请求连接的事务里；U8 按数量差调整订单行 `iFHQuantity`，但不重算金额、不写修改人，由桥处理 |
| 发货单销售单位 `cUnitID`（生单 / 修改 / 变更） | 参照订单生单（状态 0）、未审核修改（状态 1）、已审核变更（状态 2）均可在 `DispatchLists` 写入同计量单位组的 `cUnitID`、档案换算率 `iInvExchRate` 与 `iNum = round(iQuantity / iInvExchRate, 6)`，不改数量、单价和金额 | 实测：订单行保持原 `cUnitID`，但 U8 将发货行 `iNum` 直接累计入 `SO_SODetails.iFHNum`（不按订单单位折算），修改 / 变更单位时 `SO_SODetails.iFHNum` 同步更新为新件数，删发货单后退回 0（与 U8 客户端实单一致）。已审核发货单变更（状态 2）实测：（a）无下游单据时 `op:update` 换单位与 `op:add` 指定单位均被 U8 接受，发货行、订单行 `iFHNum`、`CurrentStock` 一致；（b）已有出库单（已审或未审）且单位与发货单相同，U8 拒「已经出库，不可以修改存货及其属性！」；（c）已有已审出库单且出库单单位已等于目标新单位，U8 仍拒「已经出库，不可以修改存货及其属性！」；（d）已有销售发票（未复核或已复核），U8 拒「已经开票，不可以修改存货及其属性！」 |
| 退货单 ← 蓝字发货单 | VT 10 的 `GetNegaVouchData("05", 头, 体, 蓝字 DLID, err, true)`，by-ref `{0,1,2,3,4,5}`，返回 U8 生成的整张红字 DOM（`breturnflag=1`、`bneedbill=1`，`ivtid` 为蓝字模板，表体为原行全数取负，`autoid` / `autoid2` / `dlid` 为原单主键，不挂订单）。可保存的 DOM：表头 `editprop=A`、`dlid=""`、去掉 `ufts`、`ivtid` 按卡片 03 重取、`cdlcode` 取号、`csocode` = 订单号、`bneedbill` 0 或 1；表体只留要退的行，`editprop=A`、`autoid` / `dlid` 空，`iquantity` / `inum` 为负的退货数，`funsignquantity` / `funsignnum` 为正，`iretquantity` / `fretqtywkp` / `fretqtyykp` 为 0，`icorid` = 原 `iDLsID`、`ccorcode` = 原单号，`isosid` = 原 `iSOsID`、`csocode` = `cordercode` = 订单号、`iorderrowno` = 订单行号。`GetVoucherNO` + `Save(…, 0)` | 保存后 U8 对原发货行检查（在回写之后计算）：`CASE WHEN ABS(iSettleQuantity) - (ABS(iQuantity) - ABS(fretqtywkp)) > 0 THEN ABS(iQuantity)-ABS(fretqtywkp) ELSE ABS(iSettleQuantity) END - ABS(fretqtyykp) < 0` 时报「退货数量不能大于应发货数量」。表头 `bneedbill=1` 按已开票退货，退货数加到原行 `fretqtyykp`；`bneedbill=0` 按未开票退货，加到 `fretqtywkp`。U8 还回写原行 `iRetQuantity` 加、订单行 `iFHQuantity` 减、`fretquantity` 加，都在本事务里，桥提交前核对 |
| 退货单审核、删除 | 同发货单，VT 10；删除前每行 `editprop=D` | |
| 退货单 ← 销售订单（只挂订单行）、无来源退货单 | `GetNegaVouchData` 只收已有的 05 单据，不能从订单做。桥用 VT 10 的 `GetDefaultVoucherDom(conn, "03", 头, 体)` 模板：参照订单时表头、表体抄 `sale_RefSOVouch_T` / `sale_RefSOVouch_B`，表头 `breturnflag=1`、`cvouchtype=05`，表体数量为负、挂 `isosid` / `csocode` / `cordercode` / `iorderrowno`、不挂 `icorid`；无来源时表体不挂 `isosid` / `icorid`。`GetVoucherNO` + `Save(…, 0)` | 只挂订单行（实测）：退的是已发货的货，不指明发货单。U8 保存时订单行 `iFHQuantity`（累计发货数量）减退货数、`fretquantity` 加退货数，在本事务里；U8 不检查上限，超过累计发货数量时 `iFHQuantity` 成负数，所以桥在保存前按 `iFHQuantity` 拦。删除时两者退回。U8 数据里全数退回的订单行 `iFHQuantity` 为 0。无来源（未实测）：U8 数据里的无来源红字行 `iCorID=iSOsID=0`，账套打开 `SA.bMustSO_ptxs` 时也有。自己拼的红字行挂 `isosid` 时 U8 报「退货数量不能大于应发货数量」（见上一行的检查） |
| 销售发票 ← 发货单 | 来源视图 `Sales_FHD_T`、`Sales_FHD_W`（`idlsid=?`）。表头必须带 `sbvid=""`、`idisp=1`，表体 `cbdlcode` = 发货单号 `DispatchList.cDLCode` | CO 写发货行累计开票数 `iSettleQuantity`。来源视图无 `idisp`，不写则为列缺省 0，U8 视为先开票，之后修改报「先开票不可以参照发货单」 |
| 销售发票 ← 多张发货单（`sources`） | 同上一行，同一组件、同一 `Save`（VT 0 / 卡片 07）：表头照第一张发货单的 `Sales_FHD_T` 抄，表体每行照自己的 `Sales_FHD_W` 抄，`cbdlcode` 写该行所属发货单号。实测（含部分开票）：保存成功，`Save` 留在桥的事务里（调用前后 `@@TRANCOUNT` 0 → 1，由桥提交），两条发票行的 `iDLsID`、数量（含部分开票）、`cbdlcode` 都与请求一致；预演回滚后指向这两条发货行的发票行数和 `iSettleQuantity` 不变；删除照常 | 多来源时 U8 界面写的表头 `cDLCode` / `cSOCode` 未观察，桥写第一张的 |
| 销售发票表体扩展自定义项 `cbdefineN` | 在 `SaleBillVouchs_extradefine`（按 `AutoID`），不在组件 DOM 的可写列里，桥在 `Save` 之后、提交之前写入并回读 | 销售发票的 `GetVoucherData` 表体 DOM 可能自带发票模板的扩展列，`float` 列的属性值是二进制浮点文本，与库里的十进制值不同。销售发票读取与订单、发货单一样并入扩展表（`SaleExtraRead.MergeLoad`），扩展表的值覆盖 DOM 里的同名列；`float` / `real` 扩展自定义项按数量、单价同一规整（6 位小数、`AwayFromZero`，`StockUnits.Price`）后返回和比较（`SaleExtraRead.Clean`） |
| 红字销售发票 ← 退货单 | VT 1（26）/ 3（27）。先试 `GetNegaVouchData("26" 或 "27", 头, 体, 退货单 DLID, err, true)`，by-ref `{0,1,2,3,4,5}`；返回 false、没有表头或表体 `idlsid` 不含全部请求行时，改用同蓝字的 `GetDefaultVoucherDom`（卡片 07 / 13）加参照视图 `Sales_FHD_T`、`Sales_FHD_W`（两视图都含退货单，数量为负）。表头 `sbvid=""`、`cvouchtype`、`idisp=1`、`breturnflag=1`、`cdlcode` = 退货单号；表体 `idlsid` = 退货行、`cbdlcode` = 退货单号、`iquantity` 为负。`GetVoucherNO` + `Save(…, 0)` | 红票 `iVTid` 同蓝字。退货行 `iSettleQuantity` 等于发票数量（负）；原蓝字发货行 `fretqtyykp` 在退货单保存时已写，红票不再加；订单行 `iKPQuantity` 为净数（蓝票 − \|红票\|），在保存时回写，复核、弃复不再变 |
| 红字销售发票 ← 蓝字发票（红冲） | `Init(1 或 3, …)`（26 → VT 1，27 → VT 3），`GetNegaVouchData("26" 或 "27", 头, 体, 蓝字 SBVID, err, true)`，by-ref `{0,1,2,3,4,5}`。传**蓝字发票的 `SBVID`** 返回 true 和整张红字发票 DOM：表头 `sbvid=0`、`csbvcode` 空、`breturnflag=1`、`cvouchtype` 和客户同蓝字；表体为蓝字行取负，`autoid` 是**蓝字行的主键**（需清掉），`idlsid` 为空。传对应发货单 `DLID` 返回 false。桥按请求保留行、改数量，`GetVoucherNO` + `Save(…, 0)` | U8 无可用的红蓝发票关联列（`iSBVID` 通常为 0）：桥在红字行 `SaleBillVouchs.iSBVID` 写蓝字行 `AutoID` 作关联，剩余数量按它算，保存后核对；蓝字发票被红冲后桥拒绝弃复、删除、修改。发货行 `iSettleQuantity`、`fVeriBillQty`，订单行 `iKPQuantity` 只记审计，实测新增、修改、删除红字发票都不变。复核时 U8 按红字发票生成已审核的红字发货单并写行上的 `iDLsID`，弃复时删除并清空（实测）。未复核时可用状态 1 保存修改（数量、单价、`isum`、删行），`iSBVID` 保留、表头 `idisp` 保持 0（实测） |
| 退货申请单新增、修改、删除、审核、弃审 | `Init(34, login, conn, "CS", sys)`；读入 `GetVoucherData(头, 体, ID, true, "", 0)`（表体 `iquantity` 为负，带 `idlsid` / `cdlcode`）；新增取空白模板挂发货行（`idlsid`、`icorid`、`cdlcode`），`GetVoucherNO` + `Save(头, 体, 0, "")`；修改 `Save(…, 1, "")`（表体行 `editprop` 为 `M` / `D` / `A`，不动的行清空；加行 `irowno` 取现有最大值加 1）；删除每行 `editprop=D` 后 `Delete(头, 体)`；审核 `VerifyVouch(头, bool)` | VT 34 的 `Save`、`Delete`、`VerifyVouch` 转给 .NET 的 `SaVoucherService.clsSaVoucherService`，它在传入连接上自行 `BeginTrans` / `Commit`，**不看 `bManualTrans`**；外层包事务时 `Save` 报「SaveVoucher:无法在此会话中启动更多的事务。」。所以该卡片的写入不包事务，按自行提交的组件处理（检查在调用前做完，之后核对失败一律 504）。数量在卡片上为负。实测：一次保存里改数量并加行、删行都可行，两行可挂同一发货行 |
| 退货申请单关闭、打开 | `GetVoucherData` 读入后 `OrderClose(头, 关闭)` / `OrderClose(头, 关闭, AutoID)`，全部 by-ref，返回空串为成功 | 与 `Save` 不同，**不自行提交**：在请求连接的事务里调用，回滚后 `cCloser` / `cSCloser` 还原（实测），同其他销售单据的关闭。整单关闭写表头和各行；行全部关闭时 U8 同时写表头关闭人，打开任一行清掉表头关闭人；已关闭再关返回「当前单据已经关闭！」。组件不检查审核状态（未审核单据也能关），桥同其他销售单据要求已审核。关闭部分行后仍能弃审，已关闭的行能改、能删。U8 保存申请单时，已关闭行的数量仍占发货行的可申请数量（超过时「退货申请数量不能大于可申请数量!」）；已关闭且部分退货的申请行只按未退数量占用（实测） |
| 退货单 ← 退货申请单 | 同退货单 ← 蓝字发货单（VT 10，`GetNegaVouchData("05", …, 申请行所挂的蓝字 DLID, …)`），只保留申请行对应的发货行（红字模板每发货行一行，几个申请行挂同一发货行时桥在改写前复制模板行），表体另写 `irtnappid` = 申请行 `AutoID`、`crtnappcode` = 申请单号，表头 `bneedbill` 取申请行的 | U8 保存时回写申请行已退数量 `fretqty`（负数，更负），在本事务里，桥提交前核对；删除退货单、修改退货单（`Save` 改数量、删行）时 U8 同样回写（实测），桥在提交前核对 |
| 销售发票复核、弃复 | 表头 SQL `SaleBillVouchZT … where sbvid=?`，`VerifyVouch(头, bool)` | 写复核人 `cChecker`；`cVerifier` 属应收审核（见「发票的应付审核、应收审核」）。应收已审的发票弃复时 U8 返回「单据已经在应收系统审核」，需先应收弃审 |
| 销售发票删除 | `Delete` 前把每行 `editprop` 标为 `D` | 不标 `D` 也能删，但 `iSettleQuantity` 不回退 |
| 无来源发货单 | VT 9 的 `GetDefaultVoucherDom(conn, "01", 头, 体)` 取模板，调用方字段写进种子行，单行 `BodyCheck` 算价税，`getDefaltVTID` + 制单人，`GetVoucherNO` + `Save(头, 体, 0, vNewID)` by-ref `{3}` | 表头 `cbustype=普通销售`、`cvouchtype=05`、`breturnflag=0`，表体不写 `isosid`。销售选项 `SA.bMustSO_ptxs`（普通销售必有订单）为 TRUE 时桥 409 |
| 先开票销售发票 | 同上，VT 0 / 卡片 07（26）或 VT 2 / 卡片 13（27）；表头 `idisp=0`、`sbvid=""`，表体不写 `idlsid` | 保存后没有发货单；复核（`VerifyVouch`）时 U8 生成已审核的发货单（`DispatchList.SBVID`、`cSBVCode` 指回发票，`iSettleQuantity` = 数量），写发票表头 `cDLCode`、表体 `iDLsID`、`cbdlcode`；弃复时删掉发货单并清空这几列。未复核时用 `Save` 状态 1 可改数量、单价、单号，可删行（表头 `idisp` 保持 0）。以上均已实测（修改用专用发票）。选项同无来源发货单 |
| 红字先开票销售发票 | 同先开票，VT 1（26）/ 3（27），表头 `breturnflag=1`、`idisp=0`，表体数量为负 | 复核、弃复、修改、删除同蓝字，生成的是红字发货单（退货单）。选项：`SA.bMustSO_ptxs` 单独打开时 U8 照常保存；与 `SA.bMustSO_thbydd`（退货必有订单）同时打开时 U8 拒绝「…必有订单没有参照订单或发货单生成。」，无来源退货单同样；只打开后者不拒绝。以上均已实测 |
| 销售发票修改 | 同发货单修改，VT 按 `cVouchType`（26 → 0，27 → 2） | 参照发货单的发票若 `iDisp=0`，保存时 U8 报「单据[..]第1行 存货[..]的记录不正确，先开票不可以参照发货单！」；修改时写 `idisp=1` 并补表体 `cbdlcode` |

销售出库（`USERPCO.VoucherCO`，登录 `ST`）：`MakeOutVouch(DLID, new DispatchWrapper(null), errMsg, conn, domMsg, true)` 返回布尔，一次生成该发货单剩余的全部行，不能指定部分数量；跨仓库时一张发货单生成多张出库单。`vouchers/generate` 的 `sale_out`（含带 `lines` 按行部分生成与批号 / 货位拆行）在同一个桥事务里完成：`MakeOutVouch` 之后在请求连接上用可更新游标装载视图 DOM（`StockDomLoad`，不调另开连接的 `USERPCO.Load`），再在同一事务里 `Update` / `Delete` 改回应出数量与批号货位，核对后统一提交，失败整笔回滚（见「销售出库按行部分出库」）。新单据按发货单号 `cDLCode` 在 `rdrecord32` 上找：调用前记下 `max(ID)`，调用后在事务连接上取更大的 `ID`，没有则 409 回滚。

无来源销售出库（仅当账套未启用销售管理时）走 `USERPCO.VoucherCO` 的 `Insert("32", …)`，同其他出库单：表头 `cvouchtype=32`、`cbustype=普通销售`、`csource=库存`、`brdflag=0`、`vt_id=87`，表体不写 `iDLsID`。账套已启用销售管理（`AccInformation` 的 `SA` / `dSaleStartDate` 非空）或库存选项 `ST.bSAcreat`（销售出库单由销售系统生成）打开时桥拒绝。修改销售出库单（来源为库存或发货单）换仓库统一由 `SaleOutWhRule` 遵循库存选项 `ST.bCanModifySaleoutWh`：关闭时 409 拒绝；开启时仅放行无货位 / 序列号 / 批次 / 跟踪记录（`iOriTrackID`）的单据，按档案校验目标仓存在、未冻结、未停用且非货位仓，并在同一事务内验证 `rdrecord32.cWhCode` 与旧仓 / 新仓 `CurrentStock.fOutQuantity` 迁移（组件实测 `USERPCO.Update("32")` 自身不检 `ST.bCanModifySaleoutWh`，由桥统一按选项与单据形态拦截）。

### 取号与新单主键

- `GetVoucherNO` 给的是建议号，不保证没被占用：发货单与退货单（红字发货单）同表同编号，实测给出过一张已有退货单正在用的号。`Save` 在号已被占用时不报错，自行改用下一个空号保存。
- 因此新单只认 `Save(头, 体, 0, vNewID)` by-ref 槽给的新主键（其次表头 DOM 的主键属性），单号按主键从库里读；不能按取号时的号回查主键（会认到那张已有的单据，类型也可能不对）。实测参照销售订单生成发货单时 `Save` 给出了正确的新主键。桥的做法见 `architecture.md` §5（`SavedVoucher`）。
- 全部新增和生单都按上条认定新单：销售、采购、库存、应收应付单据在提交前认定（退货申请单除外：U8 在保存中自行提交，提交后认定，认不出 504 `outcome_unknown`）（`SavedVoucher`），U8 没给主键时只在保存前最大主键之后、本类型、本制单人（表头上没有制单人时不限）里恰好一张才认，否则 409 `u8_rejected` 并回滚；保存后的行数、来源回写核对也按认定的主键取行。实测：把取号流水退到已占用的号后生成材料出库，U8 改用下一个号保存，主键和单号都是新单的。
- 其他报检单、合并检验由 U8 在自己的连接上提交，提交前认定不了：在新连接上按保存前最大主键之后、本操作员建的单据找，其他报检单的表头表体一次读出，须表体相同且唯一；对不上或有单据读不到表体时 504 `outcome_unknown`。

### 销售单据的系统时间戳

U8 销售组件（`VoucherCO_Sa`）保存时：DOM 里带了 `dcreatesystime`，按给的值落库并截成日期（零点）；没带时自己写带时分秒的服务器时间。`dverifysystime`、`dArverifysystime` 也按 DOM 原样写，蓝字发票若从参照视图带上来源发货单的复核时间，未复核也有值。因此桥新建销售单据（发货单、退货单、销售发票、退货申请单、销售订单）时，这些系统时间列与 `dmoddate`、`cmodifier` 不从来源行、参照视图或蓝字单复制，并从目标行（模板种子行、红字 DOM）上删掉（不分大小写），由 U8 保存时自己写；复核类时间由复核组件写，未复核的单据为空。修改时 `dmodifysystime` 写数据库服务器当前时间，创建时间不动。销售出库（`MakeOutVouch`）和采购到货单由 U8 自己写，不受影响。

### 发货单、销售发票的立账字段（`bcredit`、`dcreditstart`、`icreditdays`、`dgatheringdate`）

- U8 的 `USSAServer` 在保存销售发票时检查「到期日不能小于单据日期，请检查！」（资源 `U8.SA.xsglsql_2.errmsg.DateGatheringdate`）及「到期日不能小于立账日」（`errmsg.Gatheringdate`），**仅在表头 `bcredit=1`（本单为立账单据）时触发**。
- U8 界面遵循「发货单与销售发票恰有一方立账」，由单据的收付款协议 `AA_Agreement.iLZYJ`（立账依据）决定（与 U8 界面手工开具的单据核对过，规则以外只有零星历史例外）：
  - **协议 `iLZYJ=0`（发货后 N 天 / 款到发货）**：发货单 `bcredit=1`，`dcreditstart = 发货日期 + iPLNum`，`icreditdays = dblZQNum`，`dgatheringdate = dcreditstart + icreditdays`（款到发货 `iPLNum`、`dblZQNum` 都是 0，三列都是发货日期）；发票 `bcredit=0`，保留从发货单抄来的三列（到期日可以早于发票日期，U8 不拒绝；应收审核后 `Ar_Detail.dGatheringDate` 沿用该到期日）。来源发货单没有到期日（旧桥生的发货单）时，发票按发货日期补算同一组值。
  - **协议 `iLZYJ=1`（开票后 N 天）**：发货单 `bcredit=0`、三列为空；发票 `bcredit=1`，`dcreditstart = 发票日期 + iPLNum`，`icreditdays = dblZQNum`，`dgatheringdate = dcreditstart + icreditdays`（例：发票日期 `2026-12-12`、`iPLNum=3`、`dblZQNum=60` 得立账日 `2026-12-15`、到期日 `2027-02-13`）。个别协议刚建立时 `iPLNum` 与后来不同，手工单据按当时的值，规则不变。
  - **没有收付款协议**：发货单、发票都是 `bcredit=0`、三列为空（手工无协议发票有少量 `bcredit=1` 的历史例外，桥按多数规则处理）。
- `VoucherCO_Sa.Save` 不会替我们算这三列：测试账套实测，发货单、发票在 `bcredit=1`、三列为空时照样保存成空，也不报错。所以桥自己算（`SaleCredit`，发货单与发票共用的唯一决策点），且**只算纯天数协议**（立账方式 `iLZFS`、月结 `iMon`、结算日 `iDay1–3`、立账基准 `iLZJZ`、账期方式 `iZQ`、节假日 `iGDSZR1–3` 这十列都必须等于 0，**NULL 不算 0**，按非纯天数处理；`iPLNum`、`dblZQNum` 是 0 到 3650 的整数，NULL 读成 0）；协议不存在、`iLZYJ` 不是 0 / 1、或条款不是纯天数时 409 `state_mismatch`（message 带协议编码），不猜到期日，请在 U8 界面处理。`iLZYJ=1` 且条款不是纯天数的协议若今后出现，用该协议的订单参照生发货单不受影响（发货单留空），但参照生发票会被拒。e2e 挑单用同一个判法（`invoice_credit_sql.PLAIN_ZERO_COLUMNS`，离线测试核对与桥的列清单一致）。
- 范围：发货单参照销售订单生单（`vouchers/generate type=dispatch`，协议取订单的 `cGatheringPlan`）、发票参照发货单生单（`type=sale_invoice`，含多来源）、以及改单据日期（见下）。无来源新建的发货单 / 发票不动；退货单（红字发货单）与红字发票见下一条。
- **多来源蓝字发票（`sources`）照 U8 界面选表头来源**：各来源协议相同（含都没有协议）时表头照第一张来源（请求顺序）抄，逐张来源的到期日不同时发票只带第一张的（手工多来源发票即如此，要按到期日分开开票的由调用方拆单）；协议不同时（界面实有：没有协议的发货单与开票后协议的发货单一起开）表头的协议号和立账字段取 **DLID 最大（最新）** 的那一张来源，立账与否按它的协议定——最新的是开票后协议，发票 `bcredit=1`、日期按发票日期；最新的没有协议，发票没有协议、`bcredit=0`、三列为空。不因另一张来源没有协议而拒绝（HEAD 与以前同样 200）。两张来源都有协议、协议不同、且得出的发票结果冲突（`bcredit` 不同，或都立账而日期不同）的，U8 界面没有这类单据，400 `bad_request`（`field=sources.<index>.id`）。
- **重复立账拒绝**：发票要立账（`bcredit=1`）而某张来源发货单已经立账（`DispatchList.bCredit=1`，如发货后协议的发货单，或协议在发货之后才改成开票后的发货单）时，同一笔会立两次账，桥不生成：409 `state_mismatch`，message 以「重复立账：」开头并带来源发货单的 DLID 和协议号，请先在 U8 处理发货单的立账标志。这一检查先于「结果冲突」。
- **改单据日期重算**（`vouchers/update` 的 `head.ddate`，发货单非退货、销售发票）：立账字段由 `SaleCredit.ApplyEdit` 按新日期重算（同生单的规则，同一个决策点）——发货单协议 `iLZYJ=0` 的 `bcredit=1`、立账日 / 到期日跟着新发货日期走（款到发货的到期日 = 新发货日期，不会出现到期日早于单据日期而被 U8 拒绝），协议 `iLZYJ=1` 的发货单仍清空；发票协议 `iLZYJ=1` 按新发票日期重算立账日、到期日，协议 `iLZYJ=0` 的发票三列是发货单的，不随发票日期变；没有协议、日期没变的单据不动。协议取单据上现有的 `cgatheringplan`。
- **退货单（红字发货单）与红字发票**与蓝字单据同一规则、同一决策点（`SaleCredit`），立账日按红字单据自己的日期起算，不沿用来源单据抄来的值（按手工红字单据核对：红字发货单协议 `iLZYJ=0` 的 `bcredit=1`、立账日 = 红字发货单日期 + `iPLNum`（与来源蓝字发货单的立账日不同）、到期日 = 立账日 + `dblZQNum`；`iLZYJ=1` 与无协议 `bcredit=0`、三列为空；红字发票协议 `iLZYJ=0` 的 `bcredit=0` 且三列与来源红字发货单相同，无协议 `bcredit=0`、三列为空；`iLZYJ=1` 的红字发票没有手工样本，照蓝字发票规则）。退货单参照蓝字发货单、参照退货申请单、参照销售订单生单时调 `SaleCredit.ApplyDispatch`（协议取 U8 做出的红字表头上的 `cgatheringplan`）；红字发票参照退货单生单（`GetNegaVouchData` 与参照视图两条路）调 `SaleCredit.ApplyInvoice`，来源是该退货单自己的协议、日期、到期日与 `bCredit`；红冲蓝字发票（`source_type=sale_invoice`）以蓝字发票自己的协议、日期、到期日为来源。协议条款不是纯天数时的 409 与蓝字单据相同。退货申请单 `SA_ReturnsApplyMain` 只有协议号 `cgatheringplan` 和信用状态 `icreditstate`，没有立账字段，不处理。e2e：`sale-return-credit` 退货日期取今天、来源发货日期早于今天，核对协议 `iLZYJ=0` 的红字发货单 `bcredit=1`、立账日 = 今天 + `iPLNum`，开票后与无协议 `bcredit=0` 且三列为空；退货类挑单不再排除带协议的发货单。
- 请求的 `head.ddate` 在入口校验一次，必须是 `yyyy-MM-dd`（空则取登录日期），否则 400 `head.ddate`。

### 发货单生成的销售发票：关联销售出库单、本单位开户银行

- **出库行关联**（`SaleOutLink`）：销售出库单先于发票存在时，U8 界面开的发票把发货行对应的出库行记在发票行上（`SaleBillVouchs.isaleoutid` = 出库行 `rdrecords32.AutoID`、`cbsaleout` = 出库单号），表头 `SaleBillVouch.csaleout` = **第一行**的出库单号（第一行没有关联就留空，不取后面行的），出库行 `fSettleQty`（已开票数量）= 关联它的发票行数量之和。手工发票逐行核对：出库行都是发货行（`rdrecords32.iDLsID`）唯一的那一行，全部已关联；出库行 `fSettleQty` 与关联发票行数量合计一致（一张出库行可对应多张发票，开票多少记多少）。参照视图 `Sales_FHD_W.isaleoutid` 恒为空，所以桥生的发票以前这几项全是空，出库单在 U8 里显示「未开票」，桥自己的「出库单已开票不能删、改」检查（`StockCo` 按 `isaleoutid` 查）也认不出这类出库单。
- 桥现在按发货 / 退货行找出库行（带符号：`take > 0` 找 `iQuantity > 0` 且剩余 `>= take` 的第一行，`take < 0` 找 `iQuantity < 0` 且剩余 `<= take` 的第一行），把 `isaleoutid`、`cbsaleout`、`csaleout` 写进发票 DOM；没有匹配的出库行时显式清空行上 `isaleoutid` / `cbsaleout`（U8 客户端「参照原发货单生成退货单」会把原蓝字出库行抄进退货行 `DispatchLists.isaleoutid`，不清空时 `Sales_FHD_W` / `GetNegaVouchData` 会带进发票行，导致 `Save` 误扣原蓝字出库行的 `fSettleQty`）。**`VoucherCO_Sa.Save` 见到这些字段就自己累加出库行 `fSettleQty`**（测试账套实测，保存后回读恰好多出本次数量），所以不另写库；保存后、提交前桥回读核对：关联已落库；`fSettleQty` 读到「保存前 + 本次数量」就什么都不写（U8 已记，不叠加），读到仍是「保存前」（U8 没记）才由桥在同一事务里补记并再回读，读到其它任何值（别的发票同时开、取整）一律不写、409 `u8_rejected` 回滚；同时核对来源发货 / 退货行 `DispatchLists.isaleoutid` 指向但未被本次发票关联的原出库行 `fSettleQty` 未变动（变动则 409 回滚）。删发票时 U8 自己把关联出库行的 `fSettleQty` 按 `−b.iQuantity` 退回，桥在同一事务内核对回退。发货 / 退货行没有同方向出库行（先开票后出库）或剩余不够时不关联；表头 `csaleout` 取首行 `cbsaleout`（蓝字或红字，首行无关联则清空），混开发票与独立红字发票（`source_type=sale_return`）同一规则，P02 一致性校验同样覆盖。
- 关联之后，对这张出库单的删除与大部分修改仍被桥拒绝，**都是 HTTP 409，错误码 `state_mismatch`，message「单据已有下游单据」**：`vouchers/delete`（`sale_out`）、`vouchers/update`（`sale_out`，含表头非自定义项、表体行、改单号以及带 `dispatch` / `reverify` / `unverify` 的复合修改，拒绝发生在任何改动之前，出库单审核状态不变）。**实测例外**：未审核且已有下游销售发票关联（`SaleBillVouchs.isaleoutid`）时，仅修改表头自定义项（`cdefine1`–`cdefine16` 或表头扩展自定义项 `chdefineN`，无其他表头字段、表体行、改单号或复合修改）在测试账套上实测被 `USERPCO.VoucherCO.Update("32")` 接受（下游发票未复核与已复核均返回 `true`，正常写入 `cModifyPerson` / `dModifyDate` 与表头自定义项，不改动表体数量、`fSettleQty` 与发票行 `isaleoutid` 关联），桥据此放行。其他修改（改数量、日期、备注、仓库等）仍须先删除或撤回发票，发票删除后恢复。
- **删除本修复前写入的旧逻辑错票**：退货行误挂原蓝字出库行（`isaleoutid` 为原蓝字出库行、`cbsaleout` 为空）且原出库 `fSettleQty` 被扣减的混开发票，经桥删除时 U8 按 `−b.iQuantity` 恢复原蓝字出库行 `fSettleQty`、红字出库行保持开票前状态，`SaleOutLink.CaptureDelete` / `VerifyDelete` 同一规则核对通过（由 `sale-invoice-red-out-link` 子用例 (e) 覆盖）。
- **红冲已关联出库行的蓝字发票**（`type=sale_invoice, source_type=sale_invoice`）：测试通道实测，红字发票行不带 `isaleoutid` / `cbsaleout`，出库行 `fSettleQty` 不因红冲减少（仍是蓝字发票开出的数量，删红字发票不变），删蓝字发票后回到开票前；手工发票里没有红冲蓝字发票的数据可对照，这是 U8 `GetNegaVouchData` 的行为，桥不另行处理。
- **本单位开户银行 `cBCode`**（`SaleBank`）：U8 里没有「默认开户银行」选项（`UA_BankDef` 为空，销售选项里也没有），客户端元数据通过 `select top 1 cBCode from Bank where bBFlag=0` 取本账套首个未停用的开户银行（`Bank` 无聚集索引，不加 `order by`；空表或全部停用时不填）。桥在销售发票、退货单、红字发票、蓝冲红及无来源销售单据中统一复用 `SaleBank.Fill` / `Pick`（来源有值照抄，来源为空取首个未停用银行）；发货单参照订单照抄来源（来源为空保持空）；销售订单新增由 `SaleCardDefaults` 按账套元数据执行。
- e2e：`sale-invoice-credit` 每个分支生单后核对 `isaleoutid`、`cbsaleout`、`csaleout`、`cBCode`（期望 = 来源发货单的 `cBCode`，为空取 `Bank` 首个未停用银行 `where bBFlag=0`）、出库行 `fSettleQty` 增加本次数量（部分开票），发票还在时删除、修改、复合修改该出库单都 409 `state_mismatch` 且提示有下游单据，删发票后 `fSettleQty` 回到生成前；开票后协议的发票把日期往前改后立账日、到期日重算。分支 d 款到发货：订单 → 早几天发货的发货单（`bcredit=1`、到期日 = 发货日期）→ 审核 → 出库 → 发票（日期晚于到期日仍 200，`bcredit=0` 保留到期日）；分支 e / f 多来源协议不同（e1 没协议 + 开票后、开票后的最新；e2 开票后 + 没协议、没协议的最新；f 发货后已立账 + 开票后合开 409 重复立账）。账套里没有对应的订单（或成对订单）时分支写明跳过。`sale-dispatch-credit` 的每个分支都把发货日期从本月内今天之前改到今天，核对立账字段重算；`sale-red-from-blue` 带销售出库单，核对上一条红冲的行为。出库行的挑选与桥一致（剩余可开票数量够用的第一行）。

### 销售订单新增的元数据缺省与单元格联动

- U8 客户端新增销售订单（卡片 `17`）时，表头与表体的缺省值和联动字段来自账套元数据表，而非硬编码：`sa_voucherfieldconfig`（新增缺省 `addnewdefaultvalue` 与参照查询 `fillselectsql`）、`SA_ReferFillConfig`（参照回填列映射 `bcellcheckfill=1`）、`SA_VoucherCellCheck`（单元格变更后的 `calc` / `refercellcheck` 规则）。`SA_GridCellCheck` 的 `ckey` 是网格名（非卡片号），销售订单卡片无对应行，桥不查询该表。
- 新增缺省前缀：`0:` 为常量或 `[T,列]` / `[B,列]` 字段引用（如表体 `dpredate`、`dpremodate`、`itaxrate` 引表头，`kl` / `kl2` 为 `100`，`bgift` / `borderbomover` 为 `0`）；`1:` 为运行时标记（`@curdate` 取登录日期，`@username` 取操作员姓名，`@bsaleprice` 取账套销售选项 `SA.bSalePrice`，`@ciyear` 取登录年度）；`2:` 为只读 SQL（如本单位开户银行 `select top 1 cbcode/cbname/cbaccount from bank where bbflag=0`，默认销售类型 `saletype where bdefault=1`，本位币 `foreigncurrency where iotherused<>0`）。
- 单元格联动：按表头 → 表体顺序执行调用方显式传入字段的参照回填（`fillselectsql` 中的 `'[T,列]'` / `'[B,列]'` 一律经词法切分后参数化为 `?`，如传入 `ccuscode` 回填 `ccusname`、`cinvoicecompany`、`cdepcode`、`cpersoncode`、`cgatheringplan` 等，传入 `cinvcode` 回填 `cinvname`、`busecusbom`、`borderbomover` 等）以及可确定解释的 `calc` / `refercellcheck` 规则（如 `ddate` 晚于表头 `dpredatebt` / `dpremodatebt` 时抬高表头日期，`cinvcode` 带入表头预发货 / 预完工日期到表体）。金额与数量仍归单行 `BodyCheck` 与 `SoUnits`；未支持的缺省形式、条件变量或组件函数一律跳过并记入审计，不猜测。
- 元数据 SQL 安全与容错：元数据中的 SQL 文本按不可信输入处理，须通过严格词法与单语句 `SELECT` 语法校验（拒绝注释、分号、多语句、标识符内引号、跨库或三段名、子查询、集合运算；仅允许卡片元数据实际使用的 `ISNULL` / `UPPER` 两个纯标量函数、最多两张 `dbo` 表/视图的 `INNER`/`LEFT JOIN` 及 `CASE`），并要求对象属于销售单据新增缺省与参照回填实际引用的 U8 标准档案表/视图白名单（`SaleCardDefaultsExpr.AllowedObjects`，共 24 个），保留字（含 `RETURN`、`REVERT` 等语句起始词）不得作别名或列名；再在当前账套库 `sys.objects` / `sys.columns` 中逐一核对对象名与列名后才执行，否则跳过并记入审计。执行的语句只取首行（缺 `TOP` 补 `TOP 1`，已有 `TOP n` 改为 `TOP 1`），元数据与对象列语句的命令超时均为 5 秒，超时按该语句失败跳过并记审计；元数据表单表最多读 2000 行，超出时仍用前 2000 行并记审计。每条元数据语句前后核对 `@@TRANCOUNT`，若事务计数变化或丢失立即中止请求（事务仍在报 409，丢失或不可读报 504，幂等台账记 claimed 而非已执行）；事务完好时的缺表、缺列、超时或无查询权限跳过该来源并记入审计，不中断下单。
- 桥的单一属主为 `SaleCardDefaults*`（在 `SaleOrderCo.Create` 的 `SoDom.Apply` 之后、`SaleCalc` 之前调用一次）：元数据表与表结构按请求实时读取（每表每请求一次、同请求内对重复的 `(sql, 参数)` 与对象名记忆化，不做跨请求缓存），调用方显式传入的值始终优先。
- 本单位开户银行的下游口径：销售订单新增由元数据 `2:select top 1 cbcode from bank where bbflag=0` 填入；发货单参照订单照抄来源（来源为空保持空）；销售发票、退货单、红字发票、蓝冲红及无来源销售单据由 `SaleBank` 在来源为空时按同一条 U8 语句 `select top 1 cBCode from Bank where bBFlag=0` 取首个未停用银行（`Bank` 无聚集索引，不加 `order by`）。

### 写后一致性：含税报价、报价单生订单、无来源立账

- 含税报价 `bsaleprice`：参照视图 `sale_RefSOVouch_B`、`Sales_FHD_W`、`sale_QuoToSOMain_B` 把该列取成 `case when bsaleprice=1 then 1 else 0 end`，来源行为 NULL 时目标行落 0（U8 客户端同样落 0，手工发货单实测如此）。写后一致性按 `SaleTaxFlag.Expected` 核对（与 `Keep` 同一决策）：来源有值照抄；来源 NULL 时接受视图值 0，也接受不经视图的路径由 `Keep` 取的账套选项；新增行等于账套选项。订单行带报价单来源（`SO_SODetails.iQuoID`）时按参照行核对。
- 报价单生订单：报价单参照视图没有开户银行，桥在这条路径用 `SaleBank.Fill` 补空值（语句同客户端新增销售订单的缺省 `select top 1 cbcode from bank where bbflag=0`）。不用 `SaleCardDefaults.Apply`：它按调用方传入的字段做参照回填与联动，会覆盖参照视图已抄好的值；这里只需要银行缺省。
- 无来源发货单 / 先开票发票的立账：表头协议号只来自表头模板（调用方不能传 `cgatheringplan`），所以通常不立账；模板带协议号时才走 `SaleCredit.ApplyDispatch` / `ApplyInvoice`。副本里没有无来源蓝字发货单的立账实例，此路径须在测试通道核对。
- 发票立账的决策只在 `SaleCredit.DecideInvoice`：`ApplyInvoice` 写库与写后一致性都调它。

### 已审核发货单的表头修正（`vouchers/head_fix`）

- 原因：U8 对已审核、并且已有下游销售出库单或销售发票的发货单不让改收货地址和业务员（客户端界面如此，`vouchers/update` 也只改未审核、没有下游的发货单），U8 没有修改入口，因此另开受控 SQL 路由，只动这两个描述列，不走 `EditMore` / `SaleEditMore`，也不碰金额、数量、日期、部门、单据状态、审核人和总账。
- 只修正已审核的发货单：未审核的（`cVerifier` 为空）409 `not_audited`，先于其它检查、预演也一样；未审核的发货单 U8 本来就允许改，用 `vouchers/update`。
- 涉及的表和列：发货单表头 `DispatchList.caddcode`、`cPersonCode`；下游销售出库单表头 `rdrecord32.caddcode`、`cPersonCode`（经 `rdrecords32.iDLsID` = `DispatchLists.iDLsID` 找到）；下游销售发票表头 `SaleBillVouch.caddcode`、`cPersonCode`（经 `SaleBillVouchs.iDLsID` 找到）；业务员还冗余在往来明细 `Ar_Detail.cPerson` 里，一张发票的明细行是 `cVouchType` = 发票的 `cVouchType`、`cVouchID` = 发票号 `cSBVCode` 的那些行（发票行本身，以及 `9M`、`9N`、`BZ`、`9J` 等调整行）；同一发票的收款、核销行 `cVouchID` 是别的单据号，不属于它，不碰。`DispatchList` 与 `SaleBillVouch` 上的触发器只对审核、复核列起反应，改这两列不会联动其它表。
- 只在值「一致」时才改下游（保证回滚时每一行都能恰好改回去）：出库单当且仅当它的所有行都来自这张发货单、并且表头当前值等于发货单的旧值才更新；发票当且仅当没有外来行（来源是别的单据或没有来源，`iDLsID` 为 NULL 的行也算）、表头当前值等于发货单旧值、并且它的其它来源发货单都已经是新值才更新。几张发货单合开一张发票时，逐张修正这几张发货单，改最后一张时发票才跟着变，之前一直保持原样；被跳过的行在响应里写明 `shared`（有别的来源或别的发货单还没改）、`differs`（当前值与旧值不同）或 `already_new`（当前值已经是新值，不更新也不是错误）。判断按字段分开，一行可以只更新其中一个字段。往来明细只在发票被更新、并且改的是业务员时同步，且只改 `cPerson` 等于旧值的行。
- NULL 与空串：下游表里的 NULL 与 `''` 比较时视为相同；清空（`addr_code` 为空串）写 NULL，不写空串，这样原来为 NULL 的地址补填后可以清回 NULL。值的归一化：比较时去首尾空白、不分大小写（U8 编码查找不分大小写），写入档案里的规范写法；库里原来带多余空白或大小写不同的值，改过再改回后是规范写法，不是原来的字节。
- 业务员为空的发货单不允许改业务员（409 `person_empty`）：改了之后回滚要把业务员写回空，而 `person_code` 不能为空，无法回滚。
- 业务员须属于发货单部门（`Person.cDepCode` = `DispatchList.cDepCode`），因为路由从不改部门，部门与业务员不一致会让部门维度的统计互相矛盾；业务员在发货单日期必须有效（`dPValidDate`、`dPInValidDate`，列为空按有效）。收货地址须是这张发货单客户的 `CusDeliverAdd` 里的编码。
- 不碰：销售订单 `SO_SOMain`（订单上的业务员、地址是下单时的值）、各 `…History` 表、总账凭证 `GL_accvouch`、应收汇总 `Ar_Sum`、应收应付结算单据 `Ap_CloseBill*`、送货地址文本 `cShipAddress`，以及调用方系统里按这些列做的数据。修改人、修改日期也不写；`ufts` 行版本随更新自然变化。
- 并发与回读：行锁 `UPDLOCK, ROWLOCK`；单据锁与 `vouchers/update` 修改发货单相同（`DocLocks`），免得与生单、审核、弃审并发；写后在同一事务内回读，与请求不符回滚返回 504。
- 回滚靠 `undo`：正向响应记下实际写了哪些行（出库单、发票的表头主键，`Ar_Detail` 的 `Auto_ID`），反向调用（`fields` 与 `expect` 对调）把它原样带回，下游只恢复这些行，每行当前必须等于 `expect`，不再判断 shared / differs。只靠重新判断不能保证恰好改回：合并发票的另一张发货单已经是新值时，正向会更新发票，而反向的判断会因为其它来源发货单还不是旧值把它跳过；出库单本来就是新值（`already_new`）时，反向的判断会把它当作可改的行改走。`Ar_Detail` 只会是被更新发票自己的行，`Auto_ID` 逐个记录。
- 权限与锁：功能权限「发货单变更」`SA03020113`；数据权限按发货单表头的客户、部门、原业务员，以及销售类型（`cSTCode`，与读取发货单的规则一致），新业务员另按人员权限。红字发货单（`bReturnFlag=1`）同时取 `sale_return:<id>` 单据锁。收货地址存在性检查带 `UPDLOCK, HOLDLOCK, ROWLOCK`。

### 已审核发货单、销售订单的变更（`vouchers/change`）

- U8 客户端的「变更」不是单独的组件，是同一张卡片的变更模式（发货单按钮 `changeorder`、订单 `changeorders`，功能 id `SA03020113` / `SA03010105`）。`VoucherCO_SA` 没有变更开关属性，区别只在 `Save` 的 `VoucherState`。
- 测试账套实测：已审核单据 `Save(头, 体, 1, "")` 被拒（「发货单[..]已经审核,不可以修改!」「…已经审核,不能修改」）；`Save(头, 体, 2, "")` 保存成功，单据仍为已审核，表头 DOM 里写的 `cchanger` 落到 `cChanger`。状态 3–6 实测与 2 相同，桥用 2。`bManualTrans` 下留在桥的事务里，回滚有效。
- U8 自己的核对：发货单数量可以增加（超过已出库也行），低于已出库被拒「发货单[..]存货[..]数量小于已经出库数量」；订单数量低于已发货被拒「销售订单[..]第1条记录数量小于已经发货数量…」。桥不再查下游，把这些文字原样作 409 `u8_rejected`。
- 变更历史表（`DispatchListHistory` / `DispatchListsHistory`、`SO_SOMainHistory` / `SO_SODetailsHistory`）实测保持 0 行：只有打开销售选项「变更历史」时 U8 才写，桥不写。变更原因发货单写 `DispatchList.cChangeMemo`（订单表头没有这一列）。
- 桥复用修改管线（DOM 的 `editprop`、单行 `BodyCheck`、来源累计数核对），提交前另核对仍为已审核。
- **销售链修改/变更与生单能力实测（测试账套）**：
  - **发货单修改 / 变更（VT 9，状态 1 / 2）与已开票防护**：未审核、已审核无下游、已有已审出库单下，表体价格/税率/折扣（`itaxunitprice`、`iunitprice`、`isum`、`itaxrate`、`kl`、`kl2`、`idiscount`、`iquotedprice`）经单行 `BodyCheck`（桥限制每次仅允许一个驱动价/折扣键，含 `iquotedprice` 实测由 `BodyCheck("iquotedprice")` 返回 `<R K="..." V="..."/>` 重算全部价税与扣率；`BodyCheck("itaxrate")` 固定含税单价与价税合计重算无税金额与税额；`HeadCheck("itaxrate")` 不级联到行、表头与行税率不一致时报「金额合计乘表头税率不等于税额」）+ `Save` 均被 U8 接受，同步更新 `DispatchLists` 金额及 `SO_SODetails.iFHMoney`（按原币 `iSum` 差值回写，提交前加锁核对；不动 `rdrecords32` 存货成本）；已开票发货行（`iSettleQuantity != 0`）虽然 COM 未拦截，但 U8 界面不允许改价且不动已开票金额，桥在保存前拒绝 409（含经表头 `itaxrate` 级联）并禁止已有下游发票的发货单修改 `cgatheringplan`。表头 `cgatheringplan`（发货单与退货单）修改后由桥调用 `SaleCredit` 重算立账与信用日期（实测 U8 客户端退货单同蓝字发货单填充立账列）；表头 `cdepcode`、`cpersoncode` 在已有出库单和发票时 `Save` 状态 2 接受（只更新 `DispatchList`，不连带改下游；连带改业务员用 `vouchers/head_fix`）；表头扩展自定义项 `chdefineN` 在变更（状态 2）同一事务里写入与回读正常。`cbustype` 被 U8 拒绝；已有出库单后改 `cinvcode` / `cwhcode` 被 U8 拒绝；未出库前 COM 不校验 `cinvcode`/`ccuscode` 与来源订单一致，桥继续禁止修改。
  - **未审核生单增数量、`SA.bOverOrder` 与 `op=add`**：实测 `AccInformation` 销售超订单控制选项仅 `SA.bOverOrder`（有无超订单发货控制）：为 `False` 时 U8 接受超订单发货（修改状态 1 与变更状态 2 均实测放行）；为 `True` 时 U8 严格按 `SO_SODetails.iQuantity` 封顶（即使存货档案设置了超发货上限比例，COM 仍报「保存发货单出现错误.订单号...累计发货数量（件数）或累计退货数量（件数）已大于可发货数量（件数）！」），桥对 `update` / `change` / `op=add` 统一遵循 `SA.bOverOrder` 判定（为 `True` 时 409）。退货单（VT 10）增数量与参照本单已有来源蓝字发货单 `op=add`（复用 `SaleGen.PrepareReturnRow` / `PinReturnLink` 完整克隆行并补齐关联与计量列）均被 U8 接受并回写 `DispatchLists.iRetQuantity`、`fretqtywkp` 及 `SO_SODetails.iFHQuantity`、`iFHMoney`、`fretquantity`，超余量时 U8 报「第1行存货...退货数量不能大于应发货数量!」；销售发票（VT 0 蓝字、VT 1/3 红字）增数量与参照本单已有来源 `op=add` 均被 U8 接受并回写 `DispatchLists.iSettleQuantity`、`iSettleNum` 与 `SO_SODetails.iKPQuantity`、`iKPMoney`（原币 `iSum` 差值），同时由 `SaleOutLink` 在加锁下关联匹配出库行并校验 `rdrecords32.fSettleQty`（实测蓝字与红字发票增减数量时 U8 `Save` 自动调整已关联 `isaleoutid` 的 `fSettleQty`，超关联出库数量时 U8 报「累计开票数量已大于出库数量！」；未找到匹配出库行时显式清空 `isaleoutid`/`cbsaleout` 并核对原蓝字出库行未变动）。退货单与销售发票 `op=add` 仅允许参照本单已有的来源发货单/退货单且要求客户/业务类型/币种/汇率/税率一致，并禁止对已立账发票追加已立账发货行（防双立账）。
  - **退货单与销售发票改价 / 税率与红字发票修改**：退货单与未复核销售发票（蓝字 VT 0 及参照退货单的红字 VT 1 / VT 3，均已实测）均接受单驱动价、折扣、`isum` 修改，并支持表头 `itaxrate` 级联到全部保留行重算（显式传入的行 `itaxrate` 须与最终表头税率一致）。只改行 `itaxrate` 而不改表头 `itaxrate` 时 U8 报「单据超过整单容差，无法保存」。发票 `cvouchtype`（`26`↔`27`）COM 虽能改列值但不切换模板 `iVTid` 和单号前缀，桥保持拒绝。
  - **销售报价单（`sale_quote`，卡片 16）无变更功能**：实查元数据 `AA_FormButtons_lang`，`SA_16voucher` 全部按钮不含「变更」（销售侧仅 `SA_01/03/05/06/17/26voucher` 与 `saleplanvoucher` 有变更按钮），且 `SA_QuoMain` 无 `cChanger` / `cChangeMemo` 列（已审核报价单 `Save` 状态 1 被拒「报价单[...]已经审核,不能修改」）；因此不接入 `vouchers/change`。
  - **生单覆写与销售出库表体扩展自定义项**：发货单参照订单生单支持行价格/税率/折扣覆写（单驱动，经 `BodyCheck` 重算）。销售出库单参照生单支持表头 `ddate`（早于发货单审核日期时 U8 拒绝）、`cmemo`、`cdefine1`–`16`（走 `SalePins` 按日期 / 数值 / 文本列类型校验并回读）、`chdefine1`–`99` 与行表体扩展自定义项 `cbdefine1`–`99`：在 `MakeOutVouch` 同一事务内经 `StockDomLoad.Load` + `Update("32")` + `SalePins` 写入并核对；测试通道实测 U8 客户端「参照发货」（`MakeOutVouch`）自身即将发货单行扩展自定义项带入销售出库单，桥据此对 `DispatchLists_extradefine` 与 `rdrecords32_extradefine` 的交集 `cbdefineN` 列动态查询 `INFORMATION_SCHEMA.COLUMNS` 并在复制前逐列核对类型与目标列容量（长度 / 数值与日期范围），将来源行值沿 `iDLsID → AutoID` 复制到新出库行（覆盖拆行与部分出库，调用方显式传入的 `lines[].cbdefineN` 优先生效，写后逐项回读核对；来源值因目标列类型或容量放不下时跳过该列并在响应 `skipped_extras` 中报告，不阻塞整笔生单）。

### 销售订单表头自定义项回写（`vouchers/so_defines`）

- 原因：已审核、已有下游单据的订单，U8 界面和 `vouchers/update` 都不让改（`SaleOrderCo.RefuseWritable`）。本路由只改调用方指定的表头文本自定义项 `SO_SOMain.cDefine1`–`cDefine16`，列的含义由调用方决定，桥不作假设。
- 只动 `SO_SOMain` 这一行的请求列，外加修改人 `cModifier`（操作员姓名，没有姓名用编码）、修改日期 `dModDate`（登录日期）、修改时间 `dmodifysystime`——这三列按 `sys.columns` 查到才写（列名取自 SaleEdit 写销售订单 DOM 时设的同名字段）。不碰表体 `SO_SODetails`、各 `…History` 表、金额、审核、关闭；已开出的发货单、发票上的值是生单时复制的，不指定 `cascade` 就不跟着改。
- 空值等价：NULL、空串、空白和调用方在 `empty_values` 里给的词都是空，彼此等价；其余比较去首尾空白、区分大小写。`fields` 的值不能是空或 `empty_values` 里的词（本路由不清空）。`expect` 的键集合必须与 `fields` 完全一致，与当前值不符 409 `state_mismatch`，`detail.current` 是所请求各键的原值（NULL 为 null）。所请求的列都已等于目标值 → `changed=false`，不写订单；否则只写有差异的列。
- 列与长度：所请求的列须是 `SO_SOMain` 上的文本列（`INFORMATION_SCHEMA.COLUMNS` 的 `DATA_TYPE` 为 `char`、`nchar`、`varchar`、`nvarchar`）；长度取列宽（nvarchar 按字符）与表头自定义项设置 `UserDef_Base.iLength`（`cClass=单据头`、`cDicDbName` 为列名）中较小的正数，超出 400 `bad_request`（`field` 为 `fields.cdefineN`）。
- 锁定人：`cLocker` 非空且不是本操作员（按姓名，同 `VoucherLockGate`）→ 409 `state_mismatch`「单据已被 X 锁定」，`detail.reason=locked`、`detail.locker`。
- 并发与回读：行锁 `UPDLOCK, ROWLOCK`，`UPDATE … WHERE ID=? AND ufts=<读到的值>`；单据锁同修改销售订单（`sale_order:<id>`）；写后同一事务内回读，ufts 没变而值不对 409 `state_mismatch`（没写），ufts 变了而值不对 504 `outcome_unknown`。预演（validate）跑完全部检查后回滚。
- 权限：功能权限是销售订单卡片 `SA_17voucher` 的「变更」按钮所需的「销售订单变更」`SA03010105`（按 `AA_FormButtonAuths` 与 `UA_Auth_lang` 登记；`SA03010113` 是「销售订单弃审」）；数据权限按订单表头客户、部门、业务员、销售类型。
- 下游连带（`cascade=true`），同一事务、订单写完之后。关联列与 `head_fix` 一致：发货单 / 退货单 `DispatchLists.iSOsID` = `SO_SODetails.iSOsID`；销售出库单 `rdrecords32.iDLsID` = `DispatchLists.iDLsID`（再经发货单行找订单行）；销售发票的直接 `SaleBillVouchs.iSOsID` 与经 `SaleBillVouchs.iDLsID` 的发货单行 `iSOsID` 各自解析，两条指向不同订单算冲突；两条都没有时（红冲蓝字发票，见上文「红字销售发票 ← 蓝字发票」：红字行 `iDLsID` 为空、桥在 `iSBVID` 写蓝字行 `AutoID`）经 `iSBVID` 一跳到蓝字行（排除自指），蓝字行再按直接 / 发货单两条解析，不再往下跳。所有链接值 0 当缺省（`NULLIF(…,0)`，同 `SaleOrderCo` 把发票 `iSOsID=0` 当没有链接）。先发货后开票、先开票后发货（U8 自动生成发货单）两种流程的出库单都挂在发货单行上，所以不另查 `rdrecords32` 上指向订单或发票的列。
- 来源解析与判定：每张下游单据收集全部来源订单（明细逐行取来源，找不到来源订单的行记为「无来源」）：任一来源订单写后在所请求的任一列上与目标值不同、或有无来源行 → 跳过（`mixed_sources`），几张订单合并的单据要等每张来源订单都已是同样的目标值之后才会跟着改；所请求的列都已是目标值 → `unchanged`；表头有 `cLocker` 列（按 `sys.columns` 查）且被别人锁定 → `locked`。下游表头缺少所请求的列、列不是文本类型，或列宽放不下要写入的值 → 400 `bad_request`（字段名 + 单号），什么都不写。链接给了却找不到行（悬空）、冲突、没有链接的行都算「无来源」。
- 锁：顺序固定，都持有到提交——本订单表头 → 表体关联行及其找到的订单行 `SO_SODetails`（发现与收来源，`UPDLOCK, HOLDLOCK`，可串行化范围锁，按类型、单据主键；一张单据的不同来源订单超过 200 张 409 `too_many_downstream`，在锁其它订单和任何写入之前，预演同样）→ 其它来源订单表头（`UPDLOCK`，ID 升序）→ 下游表头（`UPDLOCK, ROWLOCK`，按类型、主键）；锁表头后重读表体复查：已不指向本订单的剔除，来源集合变了 409。发现查询按链接做 OR 条件，可能扫描整张表体表并持有范围锁到提交，事务应保持短。两个连带请求按不同顺序碰到同一批单据时仍可能死锁，属已知风险；被选为死锁牺牲者的请求整个事务回滚（订单和下游都不改），返回错误，可原样重试，并发的连带请求建议由调用方串行化。其余 `UPDLOCK, ROWLOCK` 读表头后 `UPDATE <表> SET <请求列> WHERE <主键>=? AND ufts=<读到的值>`（表上没有 `ufts` 列时不带该条件），写后回读：值不对且行版本没变 409，变了 504。
- 下游只改所请求的表头列：不写 `cModifier` / `dModDate` 等修改人类列、审核人、复核人，不碰表体、金额、数量、日期、状态、各 `…History` 表、往来明细和总账。下游单据三类合计超过 200 张，或一张单据的来源订单超过 200 张，409 `too_many_downstream`，什么都不写（绝不截断）。

### 销售发票行税额拆分修正（`vouchers/tax_fix`）

- 原因：在发票卡片上改无税金额时，U8 按 `BodyCheck("imoney")` 以新的无税金额重算这一行，单价（无税单价、含税单价、本币单价）随之改变（待在测试账套上实测核对）；复核后的发票 `vouchers/update` 又会 409。调用方要的只是「价税合计、数量、单价不变，只调无税金额与税额的拆分」，所以本路由用受控 SQL，不经组件。
- 只写 `SaleBillVouchs` 的四列：`iMoney`、`iTax = iSum − iMoney`、`iNatMoney = round(iMoney × SaleBillVouch.iExchRate, 2)`、`iNatTax = iNatSum − iNatMoney`。本币按「原币 × 汇率」，与表体本币列的算法一致（`BodyCheck` 一节的 `e`）；外币发票的本币拆分待实测核对。
- 不动：数量、价税合计（原币、本币）、各单价与报价、折扣、扣率、累计收款 `iExchSum` / `iMoneySum`（核销回写列）；表头各列的值不变，只做 `cMemo` 自赋值以推进 `ufts`（见下文「并发」）。表体另有合同质保金金额列（`fpasum`、`fnatpasum`、`ftaxpasum`、`fnattaxpasum`）和零售金额列，不由本路由维护。
- 状态门槛：蓝字（`bReturnFlag=0`）、未作废（`cInvalider` 为空）、`cVerifier` 为空、`Ar_Detail` 没有本发票（`cFlag=AR`、`cVouchType` = 发票类型、`cVouchID` = 发票号）的任何行、表体各行 `cClue`、`cPZNum` 为空（应收审核同样以表体 `cClue` 判断已处理，见应收审核一节）。复核只写 `cChecker`、`dverifydate`，不写往来明细；应收审核才写 `cVerifier` 和原始往来明细，原始行的 `iDAmount` 等于价税合计（不随无税金额变）；制单按表体 `iNatMoney`、`iNatTax` 取收入与税额。所以在应收审核之前修正，后续审核、制单自然用新的拆分。
- 期间门槛（有意控制）：状态校验通过后、预演回滚与任何写入之前，按表头 `dDate` 所在会计期间经 `SalePeriodGate` 检查销售管理结账标志（`GL_mend.bflag_SA`），已结账、日期不在任何会计期间里或该期间没有 `GL_mend` 行一律 409 `period_closed`（`field` 为 `id`），`dry_run` 同样拒绝。与单据改日期的 `SalePeriodGate` 同属有意控制；U8 发票卡片 `Save` 在销售管理已结账月份里仅修改金额时的行为尚未在测试账套上实测。
- 并发：表头行 `UPDLOCK, ROWLOCK`（应收审核要写表头，被挡住），请求的行 `UPDLOCK, ROWLOCK`；单据锁同修改销售发票。写四列之前 `UPDATE SaleBillVouch SET cMemo=cMemo WHERE SBVID=? AND ufts=<读到的值>` 推进表头 `ufts`（同暂估成本录入对入库单表头的做法；`head_fix`、`so_defines` 写表头列时 `ufts` 也随之推进），命中行数不是 1 时 409 `state_mismatch`、不写；这样 U8 客户端里先前打开的修改界面保存时按 `ufts` 报单据已被修改，不会用旧值覆盖。写后同一事务回读四列与价税合计，不符回滚 504。`SaleBillVouch` 上的触发器是否对 `cMemo` 自赋值起反应未核对，待在测试账套上实测。
- `SaleBillVouchs` 上的触发器是否对这四列起反应未核对，待在测试账套上实测。

### 扩展自定义项表与「落库字段」核对（销售订单新增、修改，发货单参照订单生单，蓝字销售发票参照发货单生单）

- 扩展自定义项不在单据主表里，在 `<表名>_extradefine`：表头 `chdefineN`、表体 `cbdefineN`（N 为 1–99，随账套的自定义项设置建出），与 `cdefine1`–`16`（表头）、`cdefine22`–`37`（表体，在主表里）是两套。与销售有关的表和主键：`SO_SOMain_extradefine`（`ID`）、`SO_SODetails_extradefine`（`iSOsID`）、`DispatchList_extradefine`（`DLID`）、`DispatchLists_extradefine`（`iDLsID`）、`SaleBillVouch_extradefine`（`SBVID`）、`SaleBillVouchs_extradefine`（`AutoID`），一行对应主表一行，主表行没有扩展项值时可以没有这一行。质量单据的同类表见「质量单据新增」：那里 U8 组件按模板字段名自己写扩展表；销售 CO 的 `Save` 是否同样写 `SO_SODetails_extradefine` / `DispatchList_extradefine` / `DispatchLists_extradefine`，以及发货单参照订单生单时 U8 是否把订单行的 `cbdefineN` 抄到发货单行的扩展表（桥拷进 DOM 的参照视图 `sale_RefSOVouch_B` 带不带扩展列取决于 `voucherextendinfo`），**未在 U8 上验证**；桥不依赖它，调用方要的值在请求里明确给出。
- 列是否存在因账套而异：扩展表和其中的列随自定义项设置建出，账套可能没有这张表。桥不写死列宽和类型，运行时按 `INFORMATION_SCHEMA.COLUMNS` 取（文本按字符计长度，数值、日期按类型解析）；表或列不存在时 400，消息写明表名和列名。
- 读出：`GetVoucherData` 和参照视图带不带扩展项取决于 `voucherextendinfo` 的设置，不可靠。`vouchers/load` 和预演的 `docs` 由桥另查上面这些表，把扩展列（小写列名）并进表头、表体；已有非空值时不覆盖。`vouchers/load` 另按落库核对字段的主表列（库里实有的列）查一次表头和表体，补上组件 DOM 没带的值（只并进组件返回的行）。
- 桥的做法：落库核对字段按「家族」处理，同一家族里账套实有的任何一列都适用——销售订单和发货单表头 `cdefine1`–`16`、`caddcode`，销售订单表体扩展 `cbdefineN`（N 为 1–99，不接受前导零），发货单表头扩展 `chdefineN`、表体扩展 `cbdefineN`（按来源订单行 `iSOsID` 找本次的 `iDLsID`，行数、数量同发票一样核对；请求没有表体扩展项时不核对行），蓝字销售发票表头扩展 `chdefineN`（`SaleBillVouch_extradefine`，按 `SBVID`）、表体扩展 `cbdefineN`；只有请求里给了的字段才校验、写入、回读比较，没给的不读。列须在账套里存在，保存前按 `INFORMATION_SCHEMA.COLUMNS` 检查。扩展自定义项一律不放进 DOM，`Save` 之后、提交之前在同一事务里由桥写入（有行 `UPDATE`，没有行 `INSERT` 主键和该列），不依赖组件。纯标注的主表列（`cAddCode`、`cDefine1`–`16`、表体 `cWhCode`）在模板（行集 schema）里有就交给组件，没有的同样在 `Save` 之后由桥 `UPDATE`。参与 U8 计算的列只走组件：`cUnitID`、`iNum`（数量、换算率、金额）和 `cGatheringPlan`（U8 保存时按协议生成收付款计划和到期日），模板里没有时保存前 400，桥从不用 SQL 补写；`Save` 不重算数量、件数和换算率，所以计量组可能变的行（新增的每一行；修改时带了数量、件数、换算率、单位、单位组或存货的行，只改换算率或单位也算）先走单行 `BodyCheck`（给了数量按 `iquantity`，只给件数按 `inum`）；换单位而没给换算率时按单位档案重填换算率。保存后对这些行逐行核对：请求给了的 `iQuantity` / `iNum` / `iInvExchRate` 原样落库（`BodyCheck` 按一个键算会改掉另一个，不许悄悄替换）；有换算的存货单位属于存货的计量单位组、换算率大于 0，固定换算时等于单位档案的换算率；固定和浮动换算都要 `|iQuantity − iNum × iInvExchRate|`：请求明确给了其中两个或三个时不超过数量小数位（`iStrsQuanDecDgt`）的半个单位（`|iQuantity − iNum × iInvExchRate| ≤ 0.5 × 10^(−数量小数位)`，decimal，无额外容差）；只给了一个、由组件算出另一个时，把算出值按被算字段自己的小数位（件数 `iNumDecDgt` 或数量）用 `AwayFromZero` 舍入后须与落库值相等（不容差）。件数等请求数值与计算路径同一解析，认指数写法（如 `1E+01`）。未实测：浮动换算时 `BodyCheck(iquantity)` 是保留换算率重算件数还是保留件数重算换算率；两种结果都由保存后核对兜住。日期类型的扩展列按列的实际类型写入：`date` 列 `CONVERT(date, ?, 23)`，`datetime` / `smalldatetime` 再包 `CONVERT(datetime, …)`，`datetime2` 用 `CAST(CONVERT(date, ?, 23) AS datetime2)`（不经 `datetime`，否则 1753 年以前的日期溢出）；只收 `yyyy-MM-dd`，不依赖会话的日期格式。之后逐项回读，与请求值不同（数值按数值、日期按日期、文本去首尾空白后不分大小写比较）回滚 409 `u8_rejected`，消息写明字段路径、请求值和保存值。组件已自行结束事务时（`@@TRANCOUNT` 为 0）不再补写，504 `outcome_unknown`。
- 数值类扩展列（及桥补写的纯标注数值列）的值按 `nvarchar` 参数绑定，SQL Server 只做隐式转换：`'3.0'` / `'1E+01'` 转 `int`、`'1E+01'` / `'1,000'` 转 `decimal` 都报错（Msg 245 / 8114），而那时已在 `Save` 之后。所以桥在保存前按十进制写法解析（不收千分位、括号负数、货币符号，400），按列类型核对范围、精度、小数位，再改写成纯文本：整数类型写整数（`3.000`、`1E+01` → `3`、`10`），其余写不带指数、去尾零的十进制。只走组件的 `cUnitID`、`iNum`、`cGatheringPlan` 不改写。
- 删除：U8 组件 `Delete` 是否连带删除 `<表>_extradefine` 行**未在 U8 上验证**。发货单、销售发票（蓝字 `SaleEdit.RunGone`，先开票 `SrcLessSaDel`，红字 `SaleGenRedDel`）的删除由桥在同一事务里处理：`Delete` 之前记下表体行主键，`Delete` 成功之后删表头扩展表（按单据主键）和表体扩展表（按记下的行主键）的行，再提交；U8 已删过时是 0 行，U8 拒绝或预演时随事务回滚，U8 已自行提交（`@@TRANCOUNT` 为 0）时不删、审计记一笔（`SaleExtraDrop`）。销售订单、退货单的删除尚未接入。
- 发货单修改（未审核，`vouchers/update`）与变更（已审核，`vouchers/change`）的表头扩展 `chdefineN`：桥从表头拿出这些键（不进 DOM），保存前按 `INFORMATION_SCHEMA.COLUMNS` 校验 `DispatchList_extradefine`（同生单），销售组件 `Save`（状态 1 或 2）成功之后、提交之前在同一事务里写入（按 `DLID`，有行 `UPDATE`，没有行 `INSERT`）并回读，不符回滚 409；之后才做修改的回写核对。空值同生单等于没给，修改与变更都不能把扩展项清空。`Save` 本身是否读写 `DispatchList_extradefine`、审核（`VerifyDispatch` 路径）是否改动它未在 U8 源码确认，但由桥写在 `Save` 之后并通过 e2e 回读核对。
- 销售出库单修改（未审核、来源发货单，`vouchers/update` 走 `StockEditSrc`）的表头扩展 `chdefineN` 与表体扩展 `cbdefineN`：表头扩展表 `rdrecord32_extradefine`（主键 `ID`，对应 `rdrecord32.ID`），表体扩展表 `rdrecords32_extradefine`（主键 `AutoID`，对应 `rdrecords32.AutoID`）。两者均使用与发货单同一套 `SalePins` 列目录校验、写入与回读机制：桥从表头与表体 `op=update` 行抽出这些键（不进库存 DOM），库存组件 12 参 `Update` 成功之后、来源累计数核对之前，在同一事务里写入（有行 `UPDATE`，没有行 `INSERT`）并逐项回读，不符回滚 409；空值等于没给。可以只改表头 `chdefineN` 或只改行 `cbdefineN`：此时 DOM 标 `editprop=M`、`Update` 照常调用。实测：库存组件 `Update` 不清掉已写的扩展行；审核、弃审（`USERPCO.VoucherCO.Verify` / `UnVerify`）不动扩展行；删除出库单后扩展行连带删除（e2e 核对无残留）；`vouchers/load` 将两张扩展表的非空值并入表头与表体。来源为库存的销售出库单走 `StockEdit`，表头与表体扩展项均未接入，400。
  - **已有下游销售发票时的表头自定义项修改（实测）**：未审核、来源为发货单的销售出库单被下游销售发票引用（`SaleBillVouchs.isaleoutid` 指向 `rdrecords32.AutoID`，即下游闸门 `StockCo.RefuseShip` 的唯一触发条件，不涉及存货核算表）时，测试账套实测 `USERPCO.VoucherCO.Update("32")` 接受仅改表头 `cdefine1`–`cdefine16` / `chdefineN`（`rdrecord32_extradefine`），无论下游发票未复核或已复核均返回 `true` 且不改动 `fSettleQty` 与 `SaleBillVouchs.isaleoutid`。桥仅对这类表头自定义项修改（`StockEditSrc.HeadCustomOnly`）放过下游发票检查，其余任何表头字段（如 `cmemo`、`ddate`、`cwhcode`、`ccode`）、表体行（含 `cbdefineN`）及复合修改（`dispatch` / `reverify` / `unverify`）保持 409 `state_mismatch`「单据已有下游单据」。
  - **已审核销售出库单修改自定义项（实测拒绝）**：查 `UFMeta`（`AA_FormButtonAuths` / `AA_FormButtons_lang`，卡片 `ST_Voucher_0303`、列表 `ST_List_0303` 及 SA / IA 对应窗体）仅有「修改」（`ASM0202`）与编辑态网格「批改」，无「变更」或「修改自定义项」按钮；`UFSystem` 的 `UA_Auth` / `UA_Menu` 无对应权限或菜单；`AccInformation`（`ST` / `IA` / `SA` 及全局）无允许审核后改自定义项的选项。测试账套实测 `USERPCO.VoucherCO.Update("32")` 对已审核销售出库单（无论有无下游发票、无论检查标志取真假）一律返回 `false`，原文「该单据已经审核，不能修改」；已有下游发票的已审核出库单调用 `USERPCO.VoucherCO.UnVerify("32")` 返回 `false`，原文「存货…，已生成销售发票」。因此桥保持已审核拒绝（未开票时仍可通过 `reverify: true` / `unverify: true` 在同一事务里先弃审再改）。
- 新增订单的表体行按 `SO_SODetails` 的 `iRowNo, iSOsID` 顺序与请求行一一对应（行数和存货编码都要对上）；修改时 `op=update` 行按 `line_id`，`op=add` 行是保存后新出现的 `iSOsID`，按同一顺序对应。
- 哪些列组件会落库、哪些要桥补写取决于账套的单据模板；桥的回读保证了两种情况下结果都与请求一致，否则整单回滚。

## 7. 采购

登录 `PU`。先初始化 `Info_PU.ClsS_Infor`，再 `VoucherCO_PU.Init`。

| 操作 | 调用 | 要点 |
| --- | --- | --- |
| 订单、到货单审核、弃审（先装载） | `GetVoucherDataById`，`ConfirmPO` / `CancelconfirmPO` / `ConfirmArr` / `CancelconfirmArr` | 空串为成功 |
| 订单新增 | 空白 DOM：`zpurpoheader`、`zPurpotail` 视图 `where 1=2` 各加一行。`GetVoucherNO(头, "88", err, no)` 取号，`VoucherSave2(头, 体, (short)2, "")` | 第 4 个参数返回新主键 |
| 订单修改 | `GetVoucherDataById` 读入，`editprop` 同销售，`VoucherSave2(头, 体, (short)1, "<POID>")` | 改过和新增的行重算金额 |
| 订单关闭、打开 | `ClosePOItems(头, 体, errMsg, 整单?)` / `OpenPOItems` | 返回处理的行数（short），`errMsg` 空且大于 0 才算成功。按行时先从 DOM 删掉其他行，第 4 个参数 false。全部行关闭后才写表头关闭人 |
| 到货单删除 | `Init` 的 VT 为 2，读入后 `Delete` | U8 自行回退订单累计到货 |
| 到货单关闭、打开 | `Init` 的 VT 为 2，`GetVoucherDataById` 读入，`CloseArrItems(头, 体, strErr, 整单?)` / `OpenArrItems`，by-ref `{2}` | 签名同 `ClosePOItems`，但第 4 个参数按值。无专用存储过程。桥不看返回值，`strErr` 非空作 409；提交前在同一事务里核对行关闭人 `cbcloser` 到达目标状态，按行时另核对未选行未被改动。表头写 `ccloser`、`dclosedate`（无关闭时间列），行写 `cbcloser`、`dlineclosedate`；关闭人为操作员姓名。按行关闭后表头何时写关闭人未验证 |
| 到货单修改 | `Info_PU.ClsS_Infor.Init(login, "普通采购", "CG")`，`VoucherCO_PU.Init(2, login, conn, info, true, "0", "普通采购", 0, "", "CG")`，`bOutTrans=true`；`GetVoucherDataById(头, 体, "", id, "")` by-ref `{0,1,4}` 读入，`editprop=M`，`VoucherSave2(头, 体, (short)1, "<ID>")` by-ref `{3}` | 返回 null 为成功，`@@TRANCOUNT` 仍为 1；U8 按数量差调整订单行 `iArrQTY`，不重算金额（桥按订单修改的算法算）。`sBillType` 传空串时报「类型不匹配」 |
| 到货单 ← 采购订单 | `VoucherCO_PU.Init(2, login, conn, info, true, "0", "普通采购", 0, "", "CG")`。空白 DOM 取 `GetVoucherDataById(头, 体, "", 0, "")` 的 schema 再挂行。`GetVoucherNO(头, "26", err, no)`。行上写 `corufts`（不在 schema 中也照写，U8 回写订单时用它做并发核对）。`VoucherSave2(…, 2, "")` | 第 6 个参数 `sBillType` 必须为 `"0"`。传空串时保存也成功，但 U8 不写临时明细表，订单累计到货 `iArrQTY`、`fPoArrQuantity` 不回写，之后按 U8 规则也删不掉 |
| 到货单 ← 多张采购订单（`sources`） | 同上一行：表头照第一张订单抄（`cpocode` 是第一行的订单，U8 界面生成的单据如此），每行 `iposid`、`cordercode`、`corufts` 取自己的订单 | 实测保存、审核、删除成功，各订单行 `iArrQTY`、`fPoArrQuantity`、`iArrMoney` 各自回写和退回；U8 界面生成的单据里各订单的部门可以不同 |
| 采购订单 ← 请购单 | 同订单新增。每行另写 `iappids`（请购单行 `AutoID`）、`csource`=`app`、`cupsocode`（请购单号）和 `corufts`（请购单行 `dUfts` 的时间戳文本，不在 schema 中也照写） | U8 执行 `PU_CheckAPPByPO`：核对时间戳、审核状态和超请购，再回写请购单行 `iReceivedQTY`、`iReceivedNum`。它不检查请购单和行是否关闭，由桥在调用前拒绝。实测：两张请购单合成一张订单，改数量（未审核修改、已审核变更）、删行、删单时 `iReceivedQTY` 相应增减；超请购报「存货[x]下达数量超过了所参照请购单的数量不能保存！」；时间戳不符报「所参照请购单已被他人操作不能保存！」。订单币种与请购单不同时组件照样保存，不看 `bCopyVouchCanUseDiffCurrency`，由桥按该选项拒绝 |
| 无来源到货单 | 同到货单 ← 采购订单的 `Init`、空白 DOM、取号、`VoucherSave2(…, 2, "")`；表头不写 `cpocode`，表体不写 `iposid` / `cordercode` / `corufts`，价税由桥按采购公式算 | 采购选项 `PU.bPTHavePO` 为 True 时桥 409（与无来源采购入库同一选项）。U8 要求部门（「部门不能为空」），桥取请求或供应商分管部门 |
| 采购发票 ← 采购入库单 | `Info_PU.ClsS_Infor.Init(login, "普通采购", "CG")`；`VoucherCO_PU.Init(4, login, conn, info, true, 单据键, "普通采购", 0, "", "CG")`，`bOutTrans=true`。单据键 `purbill`（专用）或 `ppurbill`（普通），不是 `01` / `02`。空白 DOM 同到货单。`VoucherSave2(…, 2, "")` | 新行写 U8 加载出的发票的整套属性，布尔写 `True` / `False`。普通发票：税率 0、`idiscounttaxtype=1`、`btaxcost=False`。U8 回写入库行 `iSumBillQuantity` 和订单行 `iInvQTY` |
| 采购发票删除 | 同一 `Init`，`GetVoucherDataById(头, 体, "", PBVID, "")` 读入，`Delete(头, 体)` | 累计开票数回退 |
| 采购发票复核、取消复核 | 同一 `Init`，`SetVerifyMode(true)`，`GetVoucherDataById(头, 体, "", PBVID, "")` by-ref `{0,1,4}` 读入；复核 `ConfirmBill(头, false)` by-ref `{1}`（第二个参数为 `out bTask`），取消复核 `CancelconfirmBill(头)` | 空串为成功，否则为 U8 原文。复核写 `cVerifier`、`cAuditDate`、`cAuditTime`、`iverifystateex=2`（条件带 `isnull(cVerifier,'')=''`），取消复核清掉。两者在桥的事务里可回滚。这是采购管理的复核，不是应付审核（见「发票的应付审核、应收审核」） |
| 红字采购发票 ← 红字采购入库单 | 同蓝字，只把 `VoucherCO_PU.Init` 第 5 个参数 `bPositive` 换为 false（`sBillType` 仍为 `purbill` / `ppurbill`，VT 4）；表头 `bnegative=True`，行 `ipbvquantity` 和金额为负，`rdsid` 为红字入库行 `AutoID`，无订单行时不写 `iposid` / `cordercode`。`bNegative=1` 的发票删除、复核、取消复核、修改同样用 `bPositive=false`；修改时数量按符号 −1 写负数，入库行 `iSumBillQuantity` 随数量减少朝 0 移动 | 红字入库行开票后 `iSumBillQuantity` 为负，等于发票行数量（桥按此核对）。组件无 `GetNegaVouchData` |
| 采购发票 ← 多张采购入库单 | 同单张，表体各行写各自的 `rdsid`；表头 `cInCode` 只写第一张入库单号 | 每条入库行、订单行分别回写。红字入库行可以负数量放在蓝字发票里（`bNegative=0`），复核、弃审、删除正常 |
| 采购发票 ← 采购订单 | 同参照入库单，表体写 `iposid` / `cordercode`，不写 `rdsid`、`UpSoType`；红字用 `bPositive=false`、数量为负 | 只回写订单行 `iInvQTY`（红字减少），删除后还原。组件不核对订单数量：1000 的订单行开 3000 也保存成功；已关闭的订单、订单行同样能开 |
| 采购发票（无来源） | 同一 `Init`、空白 DOM、取号和 `VoucherSave2(…, 2, "")`，表体不写 `rdsid`、`iposid`；价税由桥按采购公式算 | 无回写。组件不核对采购选项 `PU.bPTHavePO`（为 True 时蓝字、红字都保存成功）；桥按选项的含义拒绝蓝字，与到货单一致，红字放行 |

- 到货单、采购发票参照生单时，自定义项、表头备注、行备注由调用方写进 DOM，组件不从来源单据带出；已有的参照单据里这些列与来源相同，桥照此复制。部门、业务员、采购类型、付款条件、发运方式、开票单位的编码由 `VoucherSave2` 核对（「业务员录入不正确，请检查！」等）。
- 参照到货单、采购订单生成采购入库时，保质期存货的行没有批号或生产、失效日期，`USERPCO.VoucherCO.Insert` 拒绝（「有保质期管理，请输入失效日期」「有批次管理，请输入批号」）；来源行没有时由请求写到入库行上即可保存（实测）。
- 采购管理没有启用日期的账套（`AccInformation` 的 `PU` / `dPUStartDate` 为空）：订单、到货、退货、入库都能保存，采购发票的 `VoucherSave2` 报「类型不匹配」。同一写法在有启用日期的账套上正常。`Info_PU` 读取这个日期，补上后不再报「类型不匹配」；采购期初未记账（`GL_mend` 第 0 期 `bflag_PU` 为 0）时接着回「系统尚未做期初记账或单据所在会计月已经结账」。接口在调用组件前回 409。已实测。
- 用视图 `where 1=2` 做采购发票的空白 DOM，`VoucherSave2` 报「类型不匹配」；单据键写错报「列前缀 '' 无效」。
- U8 有时在 `VoucherSave2` 里自行提交事务（本连接 `@@TRANCOUNT` 回到 0）。回写核对要放在提交之前，并处理这种情况（见 `architecture.md`）。
- 采购订单模板号 `ivtid` 用 `GetDefaultVTID(conn, "88")` 取。
- 请购单（卡片 27，`PU_AppVouch` / `PU_AppVouchs`，视图 `pu_AppHead` / `pu_AppBody`，缺省模板 8171）：`Init` 的 VT 为 0，`sBillType` 空串；删除同订单（`GetVoucherDataById`、`Delete`）；审核 `ConfirmApp(头, DomMsg)` by-ref `{1}`，弃审 `CancelconfirmApp(头, 体)`；整单关闭 `CloseApp(头)`、打开 `OpenApp(头)`；新增 `GetVoucherNO(头, "27", err, no)` 后 `VoucherSave2(…, 2, "")`，空白 DOM 同采购发票。表体数量列 `fquantity`；金额列：`ioricost` 原币单价、`ioritaxcost` 原币含税单价、`iorimoney` 原币金额、`ioritaxprice` 原币税额、`iorisum` 原币价税合计、`funitprice` / `ftaxprice` 本币单价、含税单价、`imoney` 本币金额、`itaxprice` 本币税额、`fmoney` 本币价税合计。卡片必输：`ccode`、`ddate`、`fquantity`、`drequirdate`、`cexch_name`、`iexchrate`。
- 请购单行的需求跟踪列是 `SoType`、`SoDId`、`csocode`、`irowno`，方式取枚举 `EnumSoType`：1 销售订单行号（`SoDId` 是销售订单行 `iSOsID` 的文本）、2 预测订单、3 出口订单行号、4 需求分类代号（`SoDId` 为分类号）、5 销售订单号（`SoDId` 是订单号）、6 出口订单号。库内过程 `SA_CheckSoUsedByPu` 认 1 和 5 两种销售来源。桥写 1 和 5。
- `VoucherSave2` 按行 DOM 上的 `irequiretrackstyle` 放行跟踪方式（存货档案的需求跟踪方式：1 订单号、2 订单行号、3 需求分类代号）：`sotype=1` 要 2，`sotype=5` 要 1，其余回「第[1]行需求跟踪方式输入错误！」；不读数据库里的存货属性。取值同视图 `pu_AppBody`：`Inventory.bTrackSaleBill` 打开时为 `Inventory_Sub.iRequireTrackStyle`（空、0 按 2），否则 0。新增行由桥按此写属性。保存请购单不回写 `SO_SODetails`；`sotype=5` 时 `SoDId`、`csocode` 都是订单号、`irowno` 为空，改数量、清除、重新跟踪、审核后参照生成采购订单（订单行带 `SoType=5`）都成功。参照生成采购订单时组件带 `sotype=1` 保存成功，不需要该属性。已实测。
- 请购单 `VoucherSave2` 不核对币种名称：币种档案里没有的名称也保存成功，桥在新增、修改前核对。外币行按所给汇率落 `iExchRate`、原币与本币金额列。已实测。
- 取价 `VoucherCO_PU.DoGetCost(iGetCostType, 头, 体, sErr)`（`体`、`sErr` 按引用）可无界面调用，取价类型 0、1、2 结果一致，3 不取。取价方式是 `PU.cOtherCostEditMode`：「手工录入」不取；「最新价格」按 `PU.cCostSource` 取最新单据价；「取自供应商存货价格表价格」查 `Ven_Inv_Price`（供应商或通用价、存货、供应类型、生效期、数量下限、币种）。取到时写行上的 `iunitprice`、`itaxprice`、`ipertaxrate`、`btaxcost` 和金额列，会覆盖行上已有单价；价格表没有记录时写 0。订单参照请购单时桥在 `PU.bCopyCGQGDToCGDDReGetCost` 打开且调用方没给单价的行调用它。价格表方式下 `VoucherSave2` 保存订单时要求每行供应商+存货在价格表中有记录（「第[n]行供应商+存货在供应商存货价格表中没有记录!」）。已实测。

### 运费发票（`cPBVBillType=03`）

- 同一组件 `VoucherCO_PU`、vt 4，`Init` 的单据键 `ypurbill`；卡片 2502，表头 `iVTid` 取该卡片的缺省模板。空白单据、`AddNew`、`VoucherSave2`、复核、删除与专用发票相同（实测）。`AddNew` 的缺省：`cPBVBillType=03`、`iDiscountTaxType=1`、税率 7。
- 金额与组件 `BodyCheck` 逐项一致（实测，本币和外币）。应税内含（`iDiscountTaxType=1`）：税额 = round(价税合计 × 税率)，无税金额 = 价税合计 − 税额，由无税金额反算时价税合计 = round(无税金额 ÷ (1 − 税率))。应税外加（0）：无税金额 = round(价税合计 ÷ (1 + 税率))。外币的本币无税金额、价税合计各乘汇率取两位，本币税额取差。
- `iCost` 是本币**含税**单价，`bTaxCost=False`；没有数量的行只有金额，三个单价都为空。
- 行 `bExBill=1`。三种发票的 `bExBill` 都取存货的「应税劳务」属性 `Inventory.bService`（客户端参照存货时由此带出）。
- 只收应税劳务存货是客户端的规则（U8 帮助）；组件保存修改时不核对存货属性，也不核对供应商的「服务」属性（实测），前者由桥核对。
- 没有参照生单：窗体 `2502_ypurbillb` / `2502_ypurbillr` 没有「参照生单」按钮，U8 帮助写明只能手工录入或拷贝发票。「普通业务必有订单」在帮助里只列专用、普通发票，桥对运费发票不核对该选项。
- 应付一侧按往来单据类型 `03` 处理：应付审核、制单、重做、取消制单、核销、转账、并账、红票对冲、汇兑损益、票据背书都与 `01`、`02` 走同一路径（实测）。
- 参照蓝字采购发票红冲：帮助把采购发票的来源发票称为「拷贝」，拷贝入口没有单独权限；`PurBillVouchs.iSBsID` 是直运业务的销售发票行，`fretquantity` 是累计退税数量，没有指向蓝字采购发票的来源列和累计数，桥因此不提供。依据是帮助、元数据和组件文本，没有在客户端操作核对。

### 已审核采购订单的变更（`vouchers/change`）

- 卡片按钮 `AlterPO`，功能 id `PU0306`；组件属性 `m_bAlterPO`。测试账套实测：已审核订单 `VoucherSave2(头, 体, 1, "<POID>")` 不论是否设 `m_bAlterPO` 都保存，单据仍为已审核；表头 DOM 里写的 `cchanger` 落到 `cChanger`（不写就为空）。桥按 U8 客户端设 `m_bAlterPO = true` 并写 `cchanger`。
- U8 不核对下游：数量改到低于已到货（`iArrQTY`）也照样保存。桥在同一事务里 `UPDLOCK` 读各行的 `iArrQTY`、`fPoArrQuantity`、`iReceivedQTY`、`iInvQTY`，保存前、保存后（提交前）各核对一次。
- `OrderChange`（变更历史与原因）不需要：采购选项 `bPuOrderChange` 关闭时 `PO_PomainHistory` 保持 0 行。

### 采购与库存客户端「变更」按钮核查与单据修改实测

- **客户端「变更」按钮核查（`UFMeta` `AA_FormButtonAuths`）**：
  - 蓝字到货单（`PU_FrmS_Voucher_26_0b`）有变更按钮 `AlterPO`（功能 id `PU04200112`），表头有 `cchanger`，采购选项有 `PU.bPuArrChange`；实测已审核到货单设 `m_bAlterPO=true` 调 `VoucherSave2(头, 体, 1, id)` 可改单价和数量并保持 `cVerifier` 不变、写入 `cchanger`、同步回写 `PO_Podetails.iArrQTY`（即使已有下游采购入库/退货也接受改价，须由桥核对下游下限）。
  - 采购入库单（`ST_Voucher_24` / `PU_FrmS_Voucher_24_ptb`）、采购发票（`PU_FrmS_Voucher_25_purbillb`、`2501_ppurbillb`、`25_purbillr`、`2501_ppurbillr`）、采购退货单（`PU_FrmS_Voucher_26_1r`）、到货拒收单（`PU_FrmS_Voucher_26_2r`）均**无「变更」按钮**，仅提供未审核修改按钮。
- **未审核采购单据改价、加量与新增来源行实测**：
  - `PU_ArrivalVouchs`、`PurBillVouchs`、`rdrecords01` 表体均无折扣列（仅表头有 `iDiscountTaxType`）。
  - 到货单、采购退货单、采购发票的 `VoucherSave2(头, 体, 1, id)`（修改，mode=1）均接受改单价/税率、增加数量与新增同一来源单据的行（`editprop='A'`），并按差额回写 `PO_Podetails.iArrQTY` / `fPoArrQuantity`、`PU_ArrivalVouchs.fRetQuantity`、`rdrecords01.iSumBillQuantity` / `PO_Podetails.iInvQTY`。到货单修改（`VoucherSave2` mode=1）超订单上限时 U8 不拒绝，由桥在事务内带 `UPDLOCK, HOLDLOCK` 按 `PU.bOverPO` 与存货 `fInExcess` 核对上限（`PuPoCap`）；到货单生单（`VoucherSave2` mode=2）超上限时 U8 自行拒绝「存货【编码】的本次累计到货数量/件数大于订货数量/件数，不能保存！」，桥不再预先拦截、直接透传 U8 原文。实测 `PU.bOverPO=True` 且存货 `fInExcess` 为 `NULL` 或 `0` 时，U8 对到货单生单（mode=2）和采购入库生单（`Insert("01")`）均按上限等于 `iQuantity`（不允许超额）拒绝，`PuPoCap` 与之一致。退货单超限 U8 拒「本次累计退货数量/件数大于订单的累计到货数量/件数，不能保存！」；采购发票超限 U8 拒「本次开票数量/件数大于入库单的可开票数量/件数，不能保存！」（且 U8 返回错误前可能已改写 `iSumBillQuantity`，须靠事务回滚）。
  - 请购单外币行：只改 `cbmemo` 等非价量字段时 `VoucherSave2(…, 1, id)` 照收且原样保留 `cexch_name`、`iexchrate`、`iOriCost`、`fUnitPrice`、`iMoney`。

### 采购结算

采购结算单为卡片 99（`PurSettleVouch` / `PurSettleVouchs`），把发票行（`iBsID` → `PurBillVouchs.ID`）与入库行（`iRdsID` → `rdrecords01.AutoID`）配对，没有审核。组件同发票：`VoucherCO_PU.clsVoucherCO_PU`。以下调用都在调用方事务里，可回滚。

- **自动结算一张发票**：`Info.Init(login, "普通采购", "CG")` by-ref `{0}`；`co.Init(4, login, conn, info, True, "purbill", "普通采购", 0, "", "CG")`（普通发票用 `ppurbill`）；`co.bOutTrans = True`；`GetVoucherDataById(头, 体, "", PBVID, 定位串)` by-ref `{0,1,4}`；`CheckSettle(sErr)` 返回 True；`bRdBVAutoSettle(头, 体, "", "")` 返回空串为成功，非空为 U8 错误原文。结果：新 `PurSettleVouch`（`PSVID` = 原最大值 + 1，`cSVCode` 为 15 位补零的 `PSVID`），每个发票行一行 `PurSettleVouchs`（`iRdsID` = 发票行 `RdsId`，`iBsID` = 发票行 `ID`，`iSVQuantity` = 发票数量，`iSVPrice` = 行金额），`PurBillVouch(s).dSDate` = 登录日期，`cPBVVerifier` 不变（不做应付审核）。
- **末尾两个 OUT 串必须传空串**：`bRdBVAutoSettle` 的 `sPbvsRdsRltTbl`、`sTmpPBVcode` 按值传 `""`。传非空串时 U8 走合并开票的临时表分支，对整账套执行 `SELECT … into tempdb..PUTmp_BillSum…`，耗时极长。也不要设 `m_TmpTableName`。U8 内部调用存储过程 `PU_AutoSettleBillRefRD`（`@cTmpTable=''` 时只处理这一张发票，过程内无 `COMMIT`）。
- **登录日期**：登录日期所在会计月之前的月份采购必须已结账，否则 U8 拒绝「当前登录日期所在的会计月以前的月份未结账，不能结算」，桥作 409 `u8_rejected`。请求可带 `head.settle_date`（或 `date`）把登录日期设到上月最后一天。
- **删除**：`co.Init(5, login, conn, info, True, "", "普通采购", 0, "", "CG")`，`bOutTrans = True`，`GetVoucherDataById(头, 体, "PSVID=<id>", PSVID, 定位串)` by-ref `{0,1,4}`，`Delete(头, 体)` 返回空为成功。表头视图的主键属性为 `psvid`。
- 不要用 `PU_AutoSettle*`（处理整账套或自行 `COMMIT`）、`PU_AutoSettleSingle*`（自行提交，按数量游标配对）。手工结算见下一节。

### 采购手工结算

- **没有可调用的组件。** `VoucherCO_PU.DoSettle` 的 `vType=7`（`PU_ManSettle`）在本版本中是空操作：返回成功（`sErr` 空）但不写库；只有 `vType=6`（代管）会生成结算单。`Init(5)` + `VoucherSave2(头, 体, 2, "")` 带卡片 99 的 DOM 返回 null，同样不插入任何数据。U8 手工结算界面自行 `INSERT` 结算单，再调存储过程回写；桥执行相同的 SQL，属第一级（常规）写入。已与 U8 做的配对、红蓝入库对冲、红蓝发票对冲、多发票结算单逐一比对结算行、入库行已结算数量与单价、发票结算日期。
- **结算单的形状**：表头 `PurSettleVouch` 的 `cSVCode` 为 15 位补零的 `PSVID`，`cSettleType='01'`，`cBusType`、`cPTCode` 取自发票，`dSVDate` 为结算日期，`cMaker` 为操作员**姓名**；表体 `PurSettleVouchs` 每个配对一行：`iRdsID` 入库行（红蓝发票对冲为 0）、`iBsID` 发票行（红蓝入库对冲为 0）、`cPIVCode` 入库单号（`RdRecord01.cCode`）、`cBillCode` 发票号（`cPBVCode`），`iSVQuantity` 数量，`iSVCost` 无税单价、`iSVPrice` 无税金额（`iSVACost` / `iSVAPrice` 同值），`iTax` 0，`iSum` 金额，`cbvcvencode` / `crdcvencode` 为供应商，配对行 `cUpSoType='01'`。主键按 U8 的取号过程 `PU_GetID` 取。
- **入库行回写 `PU_SettleWriteBKRDS`**：每个入库行调一次（`@RdsID`、本次数量 `@iRDQuan`、金额、单价等）。回写成本开关 `@bWBCost` 打开时，过程在 `@iRDQuan` 与 `@iRDQuanCheck`（按账套数量小数位格式化）相等时，按该入库行全部结算行的金额改写其 `iPrice`、`iUnitCost`、`iAPrice`（原值备份到 `ST_RdRecords_bak`）；不相等时不改价。已结算数量 `iSQuantity` 每次累加。U8 自动结算传的是入库行剩余未结算数量，即只在本次结清入库行时才改价；桥同样传锁内读到的未结算数量。
- 其余回写同 U8：发票行结清时写 `dSDate`，配对的发票行写 `dInDate`，发票全部行结清时写表头 `dSDate`，`Inventory.iInvNCost` 写配对行的结算单价（赠品不写）。删除用组件删除（`Init(5)` + `Delete`），按行回退，对手工结算单同样适用。
- 同一发票行既做发票对冲又与入库配对时，税额无法按 U8 的方式分摊，桥拒绝。
- **外币**：`PurSettleVouch` / `PurSettleVouchs` 没有币种和原币列，结算只用本币金额（`PurBillVouchs.iMoney` / `iCost`、入库行 `fACost` / `iAPrice`），不记汇兑损益。U8 的自动结算（`PU_AutoSettle`、`PU_AutoSettle2`、`PU_AutoSettle3`，过滤过程 `PU_AutoSettleFilter`）只按供应商、存货（及自由项、数量）匹配，不看币种；手工结算界面的 SQL 也不读币种，所以桥不按币种拦。测试账套上乘法和除法（`bcal=0`）折算的外币发票逐列比对 `vouchers/generate` 与手工结算：同汇率、异汇率、普通发票、一次和分次结清、已记账入库行。
- **手工结算与自动结算的固有差别**（两条路径各是 U8 自己的做法）：
  - 整行结清时回写过程 `PU_SettleWriteBKRDS` 把没有材料费的入库行 `iSMaterialFee` 写成空，自动结算写 0。
  - 发票行金额除以数量不等于发票单价时，手工结算写入库行单价为平均单价（U8 手工结算界面做过的单据同此），自动结算写发票单价；外币入库行单价不等于发票单价时，`Pu_WBRkdCostPrice` 不抄发票的价税合计，税额、价税合计按单价重算。
  - `Pu_WBRkdCostPrice` 在入库行汇率不为 1、与发票汇率不同且本币金额相差小于 0.06 时把发票的原币金额、价税合计抄给入库行，不看两边币种是否相同。
- **删除结算单的残留**：`PU_DelPurSettle` 还原金额和数量，`ST_RdRecords_bak` 仍留备份行，发票行的几个损耗列写 0、`dInDate` 清空，`Inventory.iInvNCost` 不还原。

### 销售订单 / 采购订单锁定

锁定人在表头 `cLocker`（`SO_SOMain`、`PO_Pomain`，nvarchar(20)），写操作员姓名，空为未锁定。视图 `SaleOrderQ`、`zpurpoheader` 中为 `clocker`。没有 `bLocked` 之类的列；`DispatchList` / `PurBillVouch` 的 `iNetLock` 是网络并发锁，与此无关。

- 销售订单：`SaSession.OpenSa(conn, login, 12, …)`，表头 DOM 读 `select '' as editprop, saleorderq.* from SaleOrderQ saleorderq where saleorderq.id=?`（同整单关闭），`LockVouch(头, bLock)`，只有 `{0}` 按引用。返回空串或 null 为成功，锁定后 `cLocker` 为当前操作员姓名。在桥的 `CoTrans` 里调用，可回滚。U8 拒绝锁定已审核的订单（「销售订单已经审核!」）；解锁未锁定的订单回「当前单据没有锁定！」。第三个参数 `iSID` 为按行锁定，桥不用。
- 采购订单：本版本无可用的锁定入口，桥不支持，`vouchers/lock` 对采购订单 400。`VoucherCO_PU` 的 `DoLock(conn, 头, 体, sVouchType, sErr)` / `RemoveLock(…)`（`sErr` by-ref `{4}`）对已审核、未审核订单都回 false（「本张已经被修改,不能锁定.」或空错误）且不写 `cLocker`；官方 `U8API/PurchaseOrder/Lock` 指向的 `LockVouch` 在采购组件上不存在（`DISP_E_UNKNOWNNAME`）。U8 客户端锁定的采购订单，桥仍按 `cLocker` 挡住其他操作员的修改、删除、审核。
- 功能 id（UFMeta `AA_FormButtonAuths`）：销售订单卡片 `SA_17voucher` 的 `lock` / `unlock` 为 `SA03010108` / `SA03010109`；采购订单卡片 `pu_frms_voucher_88` 的 `Lock` / `removelock` 为 `PU0311` / `PU0312`（桥未登记）。
- 列宽 nvarchar(20)：姓名超过 20 个字符时，桥按截断后的值比较锁定人；U8 对超长姓名截断还是报错未验证。
- 桥在修改、删除、审核、弃审前按 `cLocker` 挡住其他操作员，只允许锁定人本人解锁。U8 的 `VerifyVouch` 不看锁定人（见「与 U8 客户端行为的对照」）；`Save`、`Delete` 是否自行拒绝被锁定的订单、其他操作员能否在 U8 中解锁，未验证。

### 供应商存货调价单（卡片 pu03）

- `VoucherCO_PU.Init` 用 VT 15、`sBillType` 空串。`VoucherSave2`、`GetVoucherDataById` 不支持 VT 15：返回空串但什么都不保存、不读取。保存用 `VoucherSave(头, 体, 状态, curId)`，状态 2 新增、1 修改，`curId` 按引用返回新主键；空白 DOM 用 `GetVoucherData(头, 体, " 1=2 ")`。单号由 `GetVoucherNO(头, "pu03", err, no)` 取，`ccode` 为空时 U8 报「调价单号不能为空」。
- 表体 `operationtype`：0 新增价格（审核时插入 `Ven_Inv_Price`，`ipriceautoid` 记明细 `autoid`）、1 变价（更新 `Autoid=ipriceid` 的行）、2 删除该行。1、2 所指的价格行不存在时组件照样审核成功、什么都不做，由桥先 409。
- `VerifyVenAndInvPrice(体, 头)` 检查价格是否已存在，并填 `ipriceid`、`ijusttaxprice`、`ijustprice`。返回文本且有行 `multilineserror=1` 时客户端拒绝；只有文本时客户端问「是否覆盖」，选是才继续。
- 审核顺序同客户端：`VerifyVenAndInvPrice` → 确认覆盖后 `UpdatePriceJust(头, 体)`（带 `ipriceid` 的新增行改成变价行，库和 DOM 都改）→ `VerifyVenAndInvPriceForUpdate(体, 头)` → `ConfirmVenInvPrice(头, 体)`。都在请求连接的事务里，可回滚。
- 审核时桥先在事务里锁住本单各行供应商、存货的价格范围和所指价格行（`updlock, holdlock`），别的连接到事务结束前不能改这些价格；再记下由本单明细插入过的价格行，审核后每个新增行须恰好多出一条。
- 弃审 `CancelConfirmVenInvPrice(头)` 只清审核信息，价格表不变：新增、修改过的价格保留，删除的不恢复。弃审后再审核若不调 `UpdatePriceJust`，价格行会再插入一遍。
- 新增行 `bendpricelist=1` 时，同供应商、存货、币种、供应类型的未失效价格的失效日期写成新价格的生效日期；选项 `PU.bJustAutoEndPriceListInQty` 打开时还要求数量下限相同。选项 `PU.bNewPriceJustAutoEndPriceList` 只是这个标志的缺省值，审核时不读。
- `VerifyVenAndInvPriceForUpdate` 没有问题时返回空串，`UpdatePriceJust` 之后也是（已实测），所以非空一律当拒绝。
- 新增行保存时留下的 `ipriceid` 是当时命中的价格行。审核前桥清空它再调 `VerifyVenAndInvPrice` 重填：命中的价格行已被删除时，审核插入新行（已实测）。
- 修改时把 `denddate`、`cbodymemo`、`ctermcode` 置空串，`VoucherSave` 存成 NULL，不会变成 1900-01-01。同一次保存可以同时新增、修改、删除行。已实测。
- 审核日期 `dverifydate` 是登录日期，`cAuditTime` 是服务器时间（已实测）。
- 行上带自由项时，存货除启用该自由项外还要设为报价自由项（`Inventory_Sub.bPurPriceFree1`–`10`），否则 `VoucherSave` 拒绝：「第[n]行自由项[1]不是报价自由项，不能输入！」。
- 供应类型 4（进口）的行必须有 `ctermcode`，否则 U8 拒绝：「第[n]行贸易术语不能为空，请检查！」。已审核的单据 `Delete` 由 U8 拒绝，但 `VoucherSave` 不拒绝，由桥 409。

## 8. 库存

登录 `ST`，`USERPCO.VoucherCO`，`IniLogin` 之后调用。单据类型短码：采购入库 `01`、其他入库 `08`、其他出库 `09`、产成品入库 `10`、材料出库 `11`、调拨 `12`、销售出库 `32`；形态转换 `15`、调拨申请 `62`、盘点 `18`、货位调整 `19`、期初结存 `34`。

| 操作 | 调用 | 要点 |
| --- | --- | --- |
| 读取、审核、弃审、删除 | `Load`、`Verify` / `UnVerify` / `Delete`，都只传到 `bList`，共 9 个参数 | 仓库启用货位时 U8 拒绝没有货位的单据；库存不足有专门提示 |
| 新增 | `Insert`，13 个参数；新主键在下标 6 | 空白 DOM 用各单据的表头表体视图 `where 1=2` |
| 修改（实测扩展） | `Load` → 改 DOM → 12 参 `Update` | 有来源采购入库（订单 / 到货单 / 来料检验单）支持改单价/税率、加量及订单/到货来源新增行；实测订单来源采购入库（生单 `Insert("01")` 与修改 `Update("01")`）与到货单生单（`VoucherSave2` mode=2）均由 U8 按 `PU.bOverPO` 与存货 `fInExcess`（小数比例，`NULL` 或 `0` 均按不允许超额处理；`ST.bOverOrder` 不影响采购入库）自行校验并透传原文：选项关闭超 `iQuantity` 时 U8 拒「数量不能大于所参照订单的数量」，打开时上限 `iQuantity × (1 + fInExcess)`，超限拒「超过入库上限比例控制」（采购入库）或「累计到货数量大于订货数量」（到货单生单 mode=2）；仅到货单修改（`VoucherSave2` mode=1）U8 不拦截，由桥 `PuPoCap` 管控；无来源红字采购入库（`bredvouch=1`）支持改表头、改价、加量、新增行与换存货且保持 `bredvouch=1`；参照退货单的红字和外币采购入库同样走 `Update("01")`（已实测：红字改数量、单价、备注，增删行，退货行 `fValidInQuan` 与订单行 `freceivedqty` 按带符号的差额回写；外币改数量、原币单价、本币单价、税率，U8 保留送入的原币与本币金额）；来料不良品处理单来源的同样走 `Update("01")`（未经实测）；无来源材料出库（`cSource='库存'`）在 `ST.ballowAddnewVouch=True` 时组件实测仍放行已有单据 `Update`，桥按该选项 409 拦截；产成品入库参照生产订单与合并检验支持改数量（实测 `ST.bOverMPIn=True` 时 U8 放行至 `Qty × (1 + fInExcess)`、超限拒「超过入库上限比例控制」，`False` 时拒「入库单数量不能大于所参照订单的数量」；合并检验同步回写 `QMMergeCheckDetail.FSUMQUANTITY`、`QMCHECKVOUCHER.FsumQuantity`、`mom_orderdetail.QualifiedInQty`），参照产品不良品处理单时 U8 实测增减数量均拒「入库数量合计必须等于降级后数量」；来源库存的销售出库换仓库组件实测不查 `ST.bCanModifySaleoutWh`，桥按 `SaleOutWhRule` 跟随该选项并拒绝货位/批次行；组件实测仅对已探单据（`08`/`09`/`12`/`62`/`11`/`01`）的无货位行开放原位换 `cInvCode`（统一校验新存货存在、未停用、非劳务、非序列号与批次/保质期并清空旧批次/日期/辅计量），`13`/`14`/`15`/`19`/`32` 保持拒绝 |
| 修改 | `Load(type, "id=<id>", 头, 体, pos, err, false, "")`（`pos` 可能为 null，换成空 DOM），`Update(type, 头, 体, pos, err, conn, msg, true, true, false, "", true)` | 返回布尔，错误文本在第 5 个参数。U8 自行写修改人、修改日期 |
| 销售出库修改 | `IniLogin(login, "")` by-ref `{1}`；`Load("32", "id=<id>", …)` by-ref `{2,3,4,5}`，表头和行 `editprop=M`；`Update("32", …)` 同上 | 返回 true，留在请求连接的事务里；U8 按数量差调整发货行 `fOutQuantity` |
| 调拨单审核 | `Verify("12", id, err, conn, ufts, msg, true, true, false, new DispatchWrapper(null), "", dict)`，`dict` 为 `Scripting.Dictionary` | `dict.Keys` 是生成的其他出库和其他入库单主键。弃审用 9 参数版本，会删除这两张未审核的生成单 |
| 采购入库 ← 采购订单 | 视图 `zpurrkdhead`、`zpurrkdtail`，`Insert("01", …)`。表体 `iposid` 为订单行主键 | CO 回写订单行累计入库 `iReceivedQTY` |
| 采购入库 ← 来料检验单 | 同上，行上带 `icheckidbaks`、`iarrsid`、`ccheckcode`；货位仓库另带 `cPosition`，货位 DOM 传空（参照采购订单、采购退货单同样） | `Insert` 不检查货位：货位仓的行不带 `cPosition` 也照存，`cPosition` 为 NULL、不写 `InvPosition`，所以桥生单前自行核对。U8 回写检验单累计入库、到货行和订单行累计数，并写 `InvPosition`；删除时先清货位再删，全部回退 |
| 采购入库 ← 合并检验的来料检验单（`BMERGECHECKFLAG=1`） | 同来料检验单，一个合并来源一行：`imergecheckautoid`=`QMMergeCheckDetail.AUTOID`，`iarrsid` 取该来源的 `SOURCEAUTOID`，`iposid` 取该到货行的订单行，`icheckidbaks` 仍是检验单 `ID`，`corufts` 是检验单表头的（同 U8 参照查询 `arrcheckrefer`） | U8 回写来源 `FSUMQUANTITY`、检验单 `FsumQuantity`（= 来源合计）、到货行 `fValidInQuan`、订单行 `freceivedqty`，来源入完时 `BPUINFLAG=1`；`Update`（改数量、删行）和 `Delete` 按同样的列退回。可只入部分数量、分多张入库 |
| 采购入库 ← 来料不良品处理单（QM05） | 同上（`Insert("01", …)`，视图 `zpurrkdhead` / `zpurrkdtail`），表头 `csource=来料不良品处理单`，供应商取处理单，部门、业务类型、币种、税率、到货单号取到货单；表体 `irejectids`（处理单表体 `AUTOID`）、`crejectcode`、`icheckidbaks` / `ccheckcode`（处理单的检验单）、`iarrsid`、`iposid`；存货、数量用处理后存货 `CDIMINVCODE`、处理后数量 `FDIMQUANTITY`，单价取采购订单行 | 处理单没有累计入库数列，已入库数按 `rdrecords01.iRejectIds` 汇总；U8 入库后置 `QMREJECTVOUCHERS.BFLAG=1`。U8 只接受一次入库全部处理后数量。一张入库单可挂同一处理单的多个表体行（U8 也允许一张入库单挂多张处理单，此时表头订单号、到货单号、检验单号只在各行相同时写，行上写 `cbarvcode` / `dbarvdate`）。删除时 `BFLAG` 回退由桥在同一事务里核对 |
| 红字采购入库 ← 采购退货单 | 同上，`Insert("01", …)`；表头 `bredvouch=1`、`csource=采购到货单`、`carvcode` / `darvdate` / `ipurarriveid` 指向退货单，行 `iarrsid` = 退货单行 `Autoid`、`cbarvcode`、有订单行时 `iposid` / `cpoid`，`corufts` 取退货单表头 `ufts`，`iquantity` / `inquantity` 和金额为负 | U8 待入库视图 `pu_v_preparestockbyarrforst` 对退货行按 `iQuantity - fValidInQuan - fInValidInQuan`（负数）算可入库，U8 回写退货行 `fValidInQuan`（负）；订单行 `freceivedqty` 同量减少（退货参照到货单或采购订单都一样），`iReceivedQTY` 不变；删除时两者还原（已实测）。参照多张退货单时表头 `carvcode` / `darvdate` / `ipurarriveid` 为空（已实测）。行上的自由项照抄退货行，保质期列按结存带、没有结存记录时照抄退货行（未经实测）。`ST.VouchSource` 无「采购退货单」，来源写「采购到货单」 |
| 采购入库 ← 蓝字到货单 | 同上，`Insert("01", …)`；表头 `csource=采购到货单`、`carvcode` / `darvdate` / `ipurarriveid` 指向到货单、`bredvouch=0`，`cordercode` 只在各行属同一张订单时写；行 `iarrsid` = 到货行 `Autoid`、`cbarvcode` / `dbarvdate`、有订单行时 `iposid` / `cpoid`，单价、税率取到货行（`iOriCost` / `iOriTaxCost` / `iTaxRate` / `bTaxCost`），批号缺省为到货行批号，保质期与自由项沿用到货行；不写 `corufts` | 与 U8 界面生成的入库一致（`iarriveid` 为空）。U8 回写到货行 `fValidInQuan`（累计入库），订单行写 `freceivedqty`。剩余可入库 = U8 视图 `pu_arrbody.fininquantity`（`iQuantity - fRefuseQuantity - fValidInQuan - fInValidInQuan`）。「普通业务必有订单」打开且订单已有到货单时，参照订单生成入库 U8 报「该操作会造成订单到货和入库同时存在」。未经完整实测 |
| 采购入库 ← 多张采购订单 / 到货单 / 来料检验单（`sources`） | 同上各行，同一 `Insert("01", …)`，表体每行写自己的来源。表头：多张订单时 `cordercode` 是第一行的订单（U8 界面生成的单据如此）；多张检验单时 `cordercode`、`carvcode` / `darvdate` 只在各行相同时写，`cchkcode` 为空，行上写 `cbarvcode` / `dbarvdate`（U8 界面如此）；多张到货单照多张检验单的写法，到货单号、日期、`ipurarriveid` 为空（没有界面生成的单据可对照） | 实测三种来源都保存成功：各订单行 `iReceivedQTY`、到货行 `fValidInQuan`、检验单 `FsumQuantity` 按各自数量回写，审核、弃审正常，删除后全部退回。修改新增另一张来源的行同样回写；表头属性写空串时 U8 存为 `NULL` |
| 采购入库（无来源） | 同上，表头 `csource=库存`、`cbustype=普通采购`、`vt_id=27`，表体不带来源行 id；`Update("01", …)` 同其他入库 | 无回写；价税由桥按采购公式算（见「金额」）。表头 `itaxrate` 可为空；采购选项 `bPTHavePO` 为 True 时 U8 拒绝（「普通采购必有订单，存货[x]不能手工录入」）；货位仓库审核时要求行上 `cPosition`，行上带 `cPosition`、货位 DOM 传空时 U8 在保存时写 `InvPosition`。带生产日期和失效日期时 U8 原样保存，并从档案带出 `iMassDate`、`cMassUnit`；不补「有效期至」`dExpirationdate` / `cExpirationdate` |
| 采购入库（无来源红字） | 同上，表头 `bredvouch=1`，表体 `iQuantity`、`iNum`、`iOriMoney`、`iOriTaxPrice`、`ioriSum`、`iPrice`、`iTaxPrice`、`iSum` 为负、单价为正（与 U8 客户端手工红字退库一致：`cSource=库存`、`bRdFlag=1`、`VT_ID=27`），`Insert` 第 11 个参数 `bIsRedVouch=true` | 无回写。「普通业务必有订单」（`PU.bPTHavePO`）只拦蓝字，U8 对红字退库不执行该选项；桥同样放行红字，蓝字 409 |
| 采购退货单（无来源，红字到货单） | 同参照采购订单生成到货单：`Init(2, …)` 用红字参数（`bPositive=false`、`sBillType="1"`，同参照到货单生成采购退货单），空白 `GetVoucherDataById`、`GetVoucherNO`、`VoucherSave2(…, 2)`；表头 `ibilltype=1`、`bnegative=1`，不写 `cpocode`，表体不写 `icorid` / `iposid` / `cordercode` / `corufts`，数量、件数和金额为负、单价为正 | 无回写。「普通业务必有订单」（`PU.bPTHavePO`）只拦蓝字到货单：该选项为真的账套里仍有无来源红字到货单，桥放行红字 |

订单行与到货的累计数（账套副本只读核对）：直接入库只写 `iReceivedQTY`，不写 `iArrQTY`；经到货入库记 `freceivedqty`，超收时大于 `iArrQTY`。U8 待入库视图对到货行取 `数量 − 合格入库 − 不合格入库 − 质检损耗 − 拒收`（不减 `fRetQuantity`），退货行单独按负数列出，两者相抵。

实测（订货、到货、入库各 100）：采购退货 20 在保存时把 `iArrQTY` 减到 80、`fPoRetQuantity` 记 20；红字入库保存时 `freceivedqty` 减到 80，退货行 `fValidInQuan` 为 -20。到货拒收 20 在保存时把 `iArrQTY` 减到 80、`fPoRefuseQuantity` 与到货行 `fRefuseQuantity` 记 20，`fPoRetQuantity` 不变。

到货、退货、拒收的数量和件数（实测，账套数量小数位 `AA.iStrsQuanDecDgt` 为 2，件数小数位 `AA.iNumDecDgt` 为 4）：

- 单据行 `PU_ArrivalVouchs.iNum` 按 6 位小数存；到货单、退货单的生单和修改：U8 把每行的新数、原数各按账套小数位（件数 `iNumDecDgt`，数量 `iStrsQuanDecDgt`，四舍五入）加、减到来源，再把累计数舍入到同样的位数。件数 2.142857 → `iArrNum` +2.1429；数量 1.004 改 1.005 → +0.01；累计数 5.005 再到货 2 → 7.01。
- 删除整单按 6 位减回，不舍入：1.03（单据 1.025）删除后剩 0.005，累计件数会留下 -0.000033 这样的零头。没有改动的行、只改表头时来源累计数不变，零头也不动；只改行备注时累计数会舍入。
- 拒收单的生单、修改、删除都按 6 位加减，不舍入：拒收 1.111111 → `fRefuseQuantity`、`fPoRefuseQuantity` +1.111111，`iArrQTY` 5.005 → 3.893889。固定换算的存货，U8 随后按「累计拒收数量 ÷ 换算率」重算到货行 `fRefuseNum`（不看单据行的件数），订单行 `fPoRefuseNum`、`iArrNum` 仍按单据行件数加减。
- 单据行的件数 U8 保存时不重算：件数与换算率不符的旧单据只改备注，`iNum` 不变。
- 桥按以上规则算出每个（累计列，来源行）保存后应有的数，须完全相等（`PuMoves`）。
- 数量小数位多于账套设置的单据，累计数舍小之后 U8 会拒绝删除（「到货单所对应的订单行的累计到货数量和累计到货件数不能小于零」）；删除退货单后 `fRetQuantity` 剩正的零头时，U8 拒绝删除该到货单的入库单（「入库单所参照的到货单的入库量不能小于退货量!」）。先把数量改成账套小数位以内再删除即可避免。
- 到货单动 `iArrNum`、`fPoArrNum`；退货单动原到货行 `fRetNum` 和订单行 `fPoRetNum`、`iArrNum`；拒收单动原到货行 `fRefuseNum` 和订单行 `fPoRefuseNum`（加）、`iArrNum`（减）。没有辅计量的行件数都是 0，不变。
- 参照到货单的退货单：累计退货的数量、件数大于该行 `fValidInQuan`、`fValidInNum` 时 U8 拒绝「本次累计退货数量/件数大于合格入库数量/件数，不能保存！」，`fValidQuantity` 是否有值不影响。参照到货单的入库单未审核时 `fValidInQuan` 已回写，可以退货。
- 有换算率的存货件数为 0 时 `VoucherSave2` 拒绝「第[1]行件数不能为 0，请检查！」。浮动换算的行，U8 保存修改时按数量 ÷ 件数重写 `iinvexchrate`。
- 到货单、退货单、拒收单保存时不核对自由项的值；库存单据保存时核对，值不在自定义项档案（`UserDefine`，自由项 1 的 `cID` 是 20）里就拒绝「自由项1非法，请重新输入」，与自由项设置里的 `bArchive`、`bCheckVal`（测试账套都是 0）无关。
- 一张退货单参照两张到货单或两张订单、一张拒收单参照两张到货单，U8 都接受，保存和删除时各来源分别回写；表头 `cpocode` 写第一张来源的订单号。
- 自建存货时模板的零售计量单位 `cShopUnit` 若不在新的计量单位组里，EAI 拒绝「零售计量单位不存在！」，须一并给 `cshopunit`。

### 事务是否还在

- ADO 的 `BeginTrans` 之后，到第一条读写表的语句才真正开事务，在那之前 `@@TRANCOUNT` 读出来是 0。
- 实测 U8 库存组件拒绝时（单据不合法、超限额、没有指定货位等）外层事务都还在，由桥回滚。
- 库存单据单独保存、审核、删除、关闭、打开和清货位时，桥在调用组件之前先从系统视图读一行，让事务真正开始；组件抛出异常或返回失败后事务已不在时，提交还是回滚不知道，返回 504 `outcome_unknown`，幂等键不放行。

### 采购、库存单据的读取

`vouchers/load` 不调 `GetVoucherDataById`、`USERPCO.VoucherCO.Load`：组件读要登录业务组件、逐张持单据锁、走写线程。桥用同一组视图查出后存成 ADO 持久化 DOM（与组件返回的是同一种 XML），响应的键、顺序和取值格式与组件读取一致。

- 采购订单 `zpurpoheader` / `zpurpotail`，到货单、采购退货单、到货拒收单 `pu_ArrHead` / `pu_arrbody`，请购单 `pu_AppHead` / `pu_AppBody`。
- 库存单据用与事务内装载相同的视图和计算列（见下节），货位记录读 `InvPosition`。
- 比对工具 `python -m co.e2e.load_compare`（同一批单据在两份桥上各读一遍，逐字段比较）。

### 销售出库按行部分出库与事务内库存 DOM 装载

先把一张出库单改小再 `MakeOutVouch`，U8 会把原剩余数量整份再出一次（选项 `bOverDispOut=True` 时超发），所以不能靠多次 `MakeOutVouch` 做部分出库，部分出库之后的整单生成也会超发。`USERPCO.VoucherCO.Load` 严格 8 参数（无 `cnnFrom`），实测另开 U8 自己的 SQL 连接（不同 SPID），在请求连接持有未提交行锁时调用会无限阻塞（互锁）。实测确认：在请求连接上以 `SET NO_BROWSETABLE OFF`（去掉 SQLOLEDB 在批量游标下自动附加的 `c*` / `pubufts` / `rowufts` 等浏览模式隐藏列）+ 客户端静态游标 + `adLockBatchOptimistic`（`4`）查询表头 / 表体视图，按类型补齐 `Load` 附加的计算列（`01` 表体 `avaIn*` / `taskguid`、`32` 表体 `avaIn*` / `avaOut*` / `taskguid`、`08/09/10/11` 表体 `taskguid`、`12` 表头 `parentscrp`、`18` 表体 `cwhcode`/`cwhname`/`cmanager`/`cmanagername`），并按 `voucherextendinfo` 的 `bextend='2'` 左连扩展自定义项表（否则 `Update` 会把 `*_extradefine` 清成 NULL；若扩展表存在但缺少完整关联定义则按 fail-closed 409 `state_mismatch` 拒绝），以及 `InvPosition`，再 `Save(dom, adPersistXML)`，生成的 DOM 带 `rs:updatable="true"`。测试账套上全部 11 种有数据的 `USERPCO` 单据（`01/08/09/10/11/32/12/15/62/19/34`）逐列核对表头 / 表体 DOM 与 `USERPCO.Load` 零差异，其中带货位的 6 种（`01/08/09/10/11/32`）另核对货位 DOM 零差异（另 4 种空表 `13/14/64/18` 仅从 SQL 计划缓存核对 `Load` 语句）；回滚事务内对可编辑单据实测空改与改数量（`32` 另测带 `cbdefine*` 的克隆 `A` 行）`Update`，单据表、扩展表、来源回写与 `CurrentStock` 与 `Load` DOM 逐行一致（`10` 仅验证空改，测试账套该期单据皆源自质检拒改数量；`15` 单据在已结账期、`34` 不可改，两者与 `Load` 同样被拒，未验证写入）。因此 `StockDomLoad` 按白名单（`ProvenTypes`：`01/08/09/10/11/12/19/32/62`）放行，对其余尚未验证改单的类型（`13/14/15/18/34/64`）一律返回 `409 state_mismatch`（「该库存单据类型的事务内装载尚未实测，暂不支持」）。实测同一未提交事务里对刚 `MakeOutVouch` 生成的销售出库单调 `Delete("32")` 与有货位时的 `ClearPosition` + `Delete("32", bList=true)` 均不阻塞、`@@TRANCOUNT` 保持 1，事务内回读 `InvPositionSum` 按删除行数量准确回退、`CurrentStock`（现存量与待出入库）无漂移且回滚干净；另实测同一未提交事务内红字出库单带货位记录时经 `StockDomLoad` + 空货位 DOM 调 `Update("32")` 改货位，与先提交再 `USERPCO.Load` + `Update` 的结果在 `InvPosition`、`InvPositionSum`、`CurrentStock`、`rdrecord32`、`rdrecords32`、`DispatchLists` 的数量与货位列上一致（这几张表只核对了数量与货位列）。`adLockReadOnly` 保存的 DOM 没有 `rs:updatable="true"`，`Update` 报「当前记录集不支持更新」。因此桥提供统一的事务内 DOM 装载（`StockDomLoad.Load`），把销售出库按行部分生单放进**单个 `CoTrans` 事务**：

桥的做法（`StockGenSalePart`，全程一个事务）：以 `UPDLOCK` 重读发货行的数量、累计出库、关闭状态，再二选一。整张发货单一次都没出过、没有关闭的行、请求没有 `lines`：`MakeOutVouch`（表头字段随后 `Update("32")`）。其余（带 `lines`，或出过一部分、有行已关闭）：按来源行组装新单，用 `Insert("32")` 保存，每个出库仓库一张（见下节）。提交前核对：按来源行新增的、红字的和随后改过表头的，核对来源行 `fOutQuantity` = 基线 + 应出，按来源行新增的另核对每条出库行的数量、批号、日期、货位与请求一致；蓝字整单生成又没有改表头的，只核对每行生成的数量不多于剩余（U8 没有列出的行不算错）；任一步失败整笔回滚 409，U8 自行结束事务时 504 `outcome_unknown`。`MakeOutVouch` 和取号占用的流水号（`VoucherHistory`）不随事务回滚，会留断号。

### 销售出库单参照发货单的直接新增（`Insert("32")`）

测试账套上实测，每项在登录连接的事务里做，之后回滚；序列号和货位两项另提交后经桥审核、弃审、删除。

- 调用：13 参数，by-ref `{4,5,6,7,8,9}`，空白 DOM 取视图 `kcsaleouth` / `kcsaleoutb` 并左连 `rdrecord32_extradefine` / `rdrecords32_extradefine`（不连就写不进扩展自定义项）。货位 DOM 传空文档。调用后仍在调用方的事务里。
- 表头：`cvouchtype=32`、`brdflag=0`、`vt_id=87`、`csource=发货单`、`cbustype`、`cdlcode`（发货单主键）、`cbuscode`（发货单号）、`cwhcode`、`ccuscode`、`cdepcode`、`cpersoncode`、`cstcode`、`crdcode`（销售类型的 `cRdCode`）、`cdefine1–16`、`cmemo`、`cshipaddress`、`caddcode`、`cinvoicecompany`、`chdefineN`，以及 `bisstqc=0`、`bomfirst=0`。
- 表体：`idlsid`、`cbdlcode`、`cinvcode`、`iquantity`、`inum`、`inquantity` / `innum`（发货行数量、件数）、`cassunit`、`iinvexchrate`、订单行 `iorderdid` / `iordertype=1` / `iordercode` / `iorderseq`、需求来源 `ipesodid` / `ipesotype=1` / `cpesocode` / `ipesoseq`（红字只写 `ipesotype=0`；供需政策 LP 且特殊订单的存货不写）、`isotype` / `isodid`（照抄发货行的 `iDemandType` / `cDemandId`，没有时为 0 和空）、项目四列、批号与日期、`cposition`、`cfreeN`、`cdefine22–37`、`cbmemo`、`cbdefineN`，以及 `bcosting`、`bneedbill`、`bsaleoutcreatebill`、`biacreatebill` 为 1，`iflag`、`bvmiused`、`blpusefree`、`irsrowno`、`ioritrackid`、`iexpiratdatecalcu`、`gcsourceid` 为 0。`cMassUnit` 为 0 时不写。
- 单价：先调 `GetUnitCostSrv("32", 表头, 表体, err)`，by-ref `{1,2,3}`，由它写 `iunitcost`、`iprice`。它遵循库存选项 `ST.bAutoPriceSaleOut`，关闭时留空，与 `MakeOutVouch` 相同。`ReGetUnitCost`、`ReGetUnitCostBYAll` 状态参数传 1 时不写单价。
- 与 `MakeOutVouch` 逐列比较（出库单头体、扩展表、发货单头体、订单行、`CurrentStock`、`InvPosition`、`InvPositionSum`）：除主键、单号、条码、时间戳外相同。`rdrecord32.cCheckSignFlag` 每次生成都不同，不比较。覆盖辅计量、项目、批次加保质期、货位、扩展自定义项和红字；需求跟踪在测试账套上改档案后比较，相同；自由项未覆盖。代管供应商与仓库不一致、出库跟踪的存货两种方式都拒绝。
- `corufts` 是发货单 `ufts` 的乐观锁（`convert(money, ufts)`，样式 2），可以不写；`MakeOutVouch` 会写，桥每张单据保存前重读并写上。之后的 `Update("32")` 会把它清空。写了旧值报「…发货单主表记录已经改变或者不存在！」。同一事务里前一张出库单已经改了发货单的 `ufts`，第二张再写同一个值也报这一条。
- 单号：组件用传入的 `ccode`，不写 `VoucherHistory`，由调用方按编号规则取号；为空时返回 false。`MakeOutVouch` 取号时日期前缀是登录日期，桥取号也用登录日期，不用请求的 `ddate`。单号已存在时 U8 自己另取一个号，保存后要回读。
- 只处理传入的行。同一发货单其他行没有现存量不影响；`ST.bSaleOutCheck` 为 False（保存时改现存量）时，`MakeOutVouch` 因另一行缺货整张失败，`Insert` 只传有货的行则成功。审核、弃审、删除后 `fOutQuantity`、订单行、现存量都回到原值。
- 仓库可以与发货行不同，组件**不检查** `ST.bCanModifySaleoutWh`。待出库 `CurrentStock.fOutQuantity` 从发货行仓库转到出库单仓库，删除后转回。普通、批次加保质期、货位（两个方向）都成立。同一发货行可在一个事务里分两个仓库各出一张。序列号须是目标仓库的在库序列号，发货行仓库的序列号被拒。
- 件数：`Insert` 按每张出库单把行件数取四位小数加到发货行 `fOutNum`；换算率除不尽、分几张出库时累计件数与行件数合计有尾差（各 0.333333 三张后是 0.9999）。数量 `fOutQuantity` 没有尾差，U8 按数量判断出完没有。
- 红字（退货单）：数量为负即可，`bredvouch` 由 U8 自己写成 1，与第 11 个参数传 True 还是 False 无关。回写退货行 `fOutQuantity` 和原发货行 `fretoutqty`，待入库记在出库单仓库。
- 超发货：上限是发货数量 ×（1 + `Inventory.fOutExcess`），比例只在 `ST.bOverDispOut` 为 True 时算，`NULL` 按 0。超出时返回 false「…超发货数量出库请检查选项，或者是否序列号管理的存货」，此时 `fOutQuantity` 已改，必须回滚。红字超退同样拒绝。比例可以很大（存货档案不限制），所以桥缺省按发货数量拒绝，请求给 `allow_over_dispatch: true` 才按这个上限；红字始终按退货数量。
- 并发：`Insert` 对发货行、订单行持有排他锁到事务结束。第二个事务等第一个提交后按新的累计数核对，超出时拒绝。
- 组件**不拒绝**，要由调用方核对：未审核的发货单、已关闭的发货单或行、`iSale=1`、`ST.bSAcreat` 为 True（以上 `MakeOutVouch` 也不拒绝）；`bQANeedCheck=1` 的行（`MakeOutVouch` 拒绝「发货单没有符合生成条件的纪录」，U8 按 `iQAQuantity` 算可出数量；红字相反，退货行标了需要检验、或标了成套件父项时 `MakeOutVouch` 照样生成，`bSettleAll=1` 的行拒绝）；存货与发货行不一致。
- 组件拒绝：发货行 `bSettleAll=1`、出库日期早于发货单审核日期、单据日期所在月份已结账、货位结存不足、批次存货缺批号或失效日期、仓库不存在。`ST.bSaleOutCheck` 为 True 时保存不查现存量，不足到审核才拒绝，两种方式相同。
- 部分出库之后再 `MakeOutVouch`，U8 仍按整行数量生成；没有超发比例时直接被拒，所以剩余部分也要用 `Insert`。

### 销售出库单改日期、加数量与同一事务

参照发货单生成的蓝字销售出库单在测试账套上实测（U8+ V18，库存选项「允许超发货单出库」`bOverDispOut` 为 True、`bCanModifySaleoutWh` 为 false，销售选项「有无超订单发货控制」`bOverOrder` 为 False；单行出库单、发货单已审核）。每项都在登录连接的事务里做，之后回滚，回滚后各列与调用前逐列相同。

| 操作 | 观察 |
| --- | --- |
| `Update("32")` 改表头 `ddate`（同月、另一个未结账月份、晚于登录日期） | 返回 true，`@@TRANCOUNT` 保持 1。`dDate` 改成新值，写修改人、`dnmodifytime`；`dModifyDate` 取登录日期与新日期中较晚的。表体、发货行累计出库、现存量不变 |
| `Update("32")` 改到库存已结账月份 | 返回 false，错误文本「单据日期所在月份已经结账，请重新输入日期」 |
| `Update("32")` 加数量（选项为 True） | 返回 true。表体数量、件数、金额按 DOM 写；发货行 `fOutQuantity`、`fOutNum` 按差额加，可以大于发货数量；`CurrentStock.fOutQuantity`（待出库）同样加。未审核的出库单保存时不查现存量：加到超过现存量也返回 true |
| 同上，选项改为 False | 返回 false，「[存货编码]超发货数量出库请检查选项，或者是否序列号管理的存货」；返回之前表体和 `fOutQuantity` 已改（只能靠回滚） |
| 已审核的出库单直接 `Update` | 「该单据已经审核，不能修改」（看的是 DOM 里的审核人） |
| 同一事务：`UnVerify("32")` → `Update` → `Verify("32")` | 都在事务里（`@@TRANCOUNT` 1）。弃审后现存量加回、待出库加上。弃审前 `Load` 的 DOM 直接 `Update` 报「该单据[单号]已经被其他人修改，请刷新后重新修改」（`ufts` 变了）；把 DOM 表头 `ufts` 换成事务里读到的新值后报「已经审核，不能修改」；再去掉 DOM 的 `cHandler`、`dVeriDate` 属性后成功。重新审核的审核人是本次操作员，`dVeriDate` 是登录日期 |
| 同上，审核时现存量不足 | `Verify` 返回 false，但已经写了审核人和现存量（现存量成了负数）；回滚后全部恢复 |
| 同一事务：发货单变更加数量（VT 9 `Save` 状态 2）→ 出库单 `Update` 加数量 | 都成功，没有互相锁住。发货单变更回写订单行 `iFHQuantity`、待出库；出库单 `Update` 不改出库单以外的 `ufts`，发货单 `ufts` 随 `fOutQuantity` 变 |
| 同一事务：出库单 `Update` 减数量 → 发货单变更减数量 | 事务外读入的发货单 DOM 保存时报「发货单[单号]已经被其他操作人员修改或者已经被删除!」（出库单回写 `fOutQuantity` 时发货单 `ufts` 变了）；在事务里用 `GetVoucherData` 读入（销售组件 `Init` 给的是登录连接，读得到事务里的改动）后成功 |
| 发货单变更减到低于已出库数量 | 「发货单[单号]存货[编码]数量小于已经出库数量」，所以减数量时出库单在前 |
| 发货单变更加到超过订单数量（`bOverOrder` True / False） | `bOverOrder` 为 True 时拒绝：「保存发货单出现错误.订单号…的累计发货数量（件数）或累计退货数量（件数）已大于可发货数量（件数）！」；为 False 时接受（修改状态 1 与变更状态 2 均实测放行） |
| 同一事务：`Delete("32")` → `MakeOutVouch` | 都成功；新出库单的日期是登录日期，事务里的 `Load("32")` 读得到它（探针里 `USERPCO.VoucherCO` 和事务用同一个登录连接） |
| 按新日期登录、把出库单挪到另一个未结账月份（出库单原日期在上一个月；也试了挪回更早的月份） | U8 不拒绝：`Update` 照收，表头 `dDate` 为新日期，`dModifyDate` 为登录日期；带 `reverify` 时重新审核的 `dVeriDate` 等于登录日期（即新日期）。U8 不要求登录日期与出库单原日期同月 |
| 原日期在库存已结账月份的出库单（已审核、表体已记账；测试账套里这些月份没有未记账的出库单）改到未结账月份 | `UnVerify` 返回 false：「单据审核月份已经月结,不可以执行当前操作。」；直接 `Update` 返回 false：「单据已经结账，不能修改 / 表体已记账，不能修改表头数据项。」。桥另在调用 U8 之前按原日期所在月份查库存结账（409 `period_closed`），不依赖 U8 的这两条 |
| 库存选项 `bOverDispOut` 改为 False 后，发货单先加到 1300、出库单再加到 1300（同一事务） | 成功：U8 的超发货单检查读到的是事务里已改的发货数量 |
| 已审核、已有出库单的发货单变更表头 `ddate`，改到晚于出库日期、晚于发货单审核日期（销售选项「是否允许变更订单日期大于审核日期」`bAllowChangedate97` 为 0） | 成功。`dDate` 改成新值，写变更人；审核人、审核日期 `dverifydate` 不变；发货行累计出库、订单行累计发货不变 |
| 同上，改到早于订单日期、早于出库日期 | 成功（U8 不查发货日期与订单日期、出库日期的先后） |
| 同上，改到另一个未结账月份（登录日期在下一个月） | 成功 |
| 同上，改进销售管理、库存都已结账的月份；再从该月改回未结账月份 | 都成功：U8 的发货单变更不查销售管理结账（原日期、新日期都不查）。桥在调用 U8 之前按原日期、新日期所在会计期间查 `GL_mend.bflag_SA`（`SalePeriodGate`，发货单、退货单、销售发票的修改与变更以及销售出库单复合修改共用），已结账、该期间没有结账行、或日期不在任何会计期间里 409 `period_closed`；接上之后实测已审核发货单变更、未审核发货单修改改到该月都 409，改到未结账月份照常 |
| 同上，改到下一年度（该年度会计期间未建） | 「存货核算已经取数,不能录入此日期的数据!」；桥按查不到会计期间先拒绝（409 `period_closed`） |
| 出库单 `Update` 改到早于发货单审核日期（发货日期更早或更晚都试了） | 「存货[编码]单据日期[日期]早于发货单审核日期[日期]」：U8 比的是发货单的**审核日期**，不是发货日期；出库日期早于发货日期、但不早于审核日期时照收。发货单变更不改审核日期，所以发货日期与出库日期同改不受先后影响 |
| 同一事务：发货单变更改日期 → 出库单 `Update` 改日期 → 发货单变更减到低于已出库（U8 拒绝） | 回滚后发货日期、出库日期、数量、两张单的 `ufts` 都恢复 |
| 同一事务：`UnVerify("32")` → 发货单变更改日期 → 出库单 `Update` 改日期（不再 `Verify`） | 成功，提交后出库单未审核（审核人、审核日期为空）；同样的请求在最后一步被拒时回滚，出库单仍是原审核人 |
| 未审核、未记账、无货位的发货单来源销售出库单 `Update("32")` 改表头 `cWhCode` | COM 本身不检查 `ST.bCanModifySaleoutWh`，直接返回 true（`@@TRANCOUNT` 1），表头 `cWhCode` 改为新仓，`CurrentStock.fOutQuantity`（待出库）从旧仓扣减并加到新仓，`DispatchLists.fOutQuantity` 不变。桥在调用前严格遵循库存选项 `ST.bCanModifySaleoutWh`（关闭时 409），开启时另拒绝含货位、序列号、批次或出库跟踪号的行，并校验目标仓存在、未冻结、未停用、未启用货位，提交前回读 `cWhCode` 并核对旧仓/新仓 `CurrentStock.fOutQuantity` 变动；存货 `cInvCode` 继续拒绝 |

跨月检查（写入策略 `sameMonth`，`DocMonthGate`）：其他修改把存的日期和请求里的新日期都与登录日期比；来源为发货单的销售出库单修改带新日期（及连带的弃审、审核）时只比新日期，连带的发货单变更带 `dispatch.ddate` 时也只比发货单新日期（原日期、新日期所在月份的库存结账另由修改本身查），因为同一事务里存的日期被换掉、审核日期取登录日期。所以把出库单挪到别的月份时按新日期登录（与 U8 的审核日期一致）；按旧日期登录、改到别的月份在 `block` 规则下 409 `cross_month`。

桥的做法（`StockEditSrcJoint`）：出库单在事务外 `Load`；事务里依次弃审（`reverify` 或 `unverify` 且已审核，之后换 DOM 的 `ufts`、去掉审核人和审核日期）、发货单加数量的行和发货日期（变更）、出库单 `Update`、发货单减数量的行（变更，在事务里读入）、审核（只有 `reverify`）；提交前另核对发货日期；提交前核对发货行累计出库按出库单各行变化、发货单各行数量、订单行累计发货、审核人。任何一步失败回滚整个事务。调用后 `@@TRANCOUNT` 变成 0（U8 自行结束了事务）时 504。ADO 的 `BeginTrans` 之后、第一次写之前 `@@TRANCOUNT` 读出来是 0，所以这项检查只看调用之后。

重新生成（弃审 → 删除出库单 → 生成 → 审核）可以放进一个事务：经桥的组合写入实测，删除旧单和生成新单（`MakeOutVouch` 或按来源行 `Insert`）都在同一事务里，任一步失败旧单不变，新单可以沿用旧单号。只改日期、加减数量时在原单上改即可。

### 红字销售出库（参照退货单）

`MakeOutVouch` 传已审核退货单的 `DLID`，与 U8 客户端「参照发货单」选红字发货单一样：

- 一张销售出库单，`cSource` 为发货单、`cDLCode` 为退货单 `DLID`，表头 `bredvouch=0`（U8 不把表头标红字），`cBusType` 同退货单；行数量 `iQuantity`、`iNQuantity` 为负，`iNum` 按换算率为负，`iPrice`（金额）为负，`iUnitCost`（单位成本）为正；退货行 `fOutQuantity`、`fOutNum` 变为负的累计出库数量。审核前现存量不变。账套选项 `bOverDispOut` 为 True 时观察了一次首次整单出库，没有看到影响；其他取值、非首次出库未观察。
- 改小数量（`Load("32")` 后改行 `iQuantity`、`editprop=M`，`Update("32")`）后出库行和退货行 `fOutQuantity` 都变成新数量；只改 `iQuantity` 时 `iNum`、`iNQuantity`、`iPrice` 保持原值。
- 删除（9 参数 `Delete`）后出库单消失，退货行 `fOutQuantity`、`fOutNum` 回到 0。
- 货位管理仓库：`MakeOutVouch` 只抄退货行的 `cPosition`，退货行有货位时写 `cPosition` 和 `InvPosition`（`cvouchtype=32`，数量为负）；退货行没有货位时留空，不取原出库的货位，存货有没有批号、原出库在一个还是几个货位都一样。批号取退货行。出库单有货位时，`Update` 把 `cPosition` 改成另一个末级货位后，`InvPosition` 记录移到新货位（已在同一未提交事务内实测 SQL DOM + 空货位 DOM 调 `Update`，与先提交再 `Load` + `Update` 的 `InvPosition`、`InvPositionSum`、`CurrentStock`、`rdrecords32` 数量与货位结果一致）。批次存货而退货行没有批号的情形未实测。

### 销售出库指定批号、货位

`MakeOutVouch` 没有表头表体覆盖参数（第二个参数是输出的单号集合），U8 按发货行带出仓库、批号、货位；指定这些值的请求都按来源行 `Insert`（`StockGenSaleRow`）：

- 同一发货行可以按仓库、批号、货位、批次日期列成多行，合计不超过可出数量；`iDLsID` 在表体不唯一，一个发货行对应多行出库是 schema 允许的。应发数量 `iNQuantity` 不拆行时是整行的，拆行时各写各的数量。
- 批号与发货行相同且没有指明日期的，批次属性、生产日期、失效日期照抄发货行；指定了别的批号的，按 `AA_BatchProperty`（`cInvCode`、`cBatch`、`cFree1..10`）填 `cBatchProperty1..10`，日期列按出库仓库的结存带；换了仓库、批号不变的，日期按新仓库的结存换（见「保质期存货的批次日期列」）。
- 货位：请求的 `cposition`；没给时同一仓库照抄来源行的（红字也只看退货行，与 `MakeOutVouch` 相同）；换了仓库的留空。货位 DOM 传空，U8 按 `cPosition` 写 `InvPosition`。一行多货位保存后用 `SavePositionByTempTable` 写（见「一行多货位」）。
- 仓库与发货行不同时，桥查选项 `ST.bCanModifySaleoutWh`、仓库存在且未冻结未停用、操作员的仓库数据权限（`SaleOutWhRule`）。
- 发货行录过序列号、请求没给 `serials` 时，桥把 `SA_SNDetail_Disp` 中 `bused=0` 的写到出库行；`Insert` 自己不带。拆行、只出一部分或换仓库时要求请求给出。序列号组件核对序列号的自定义项 `cSNDefineN` 与 `ST_SNState` 相同，不同时报「不符合当前单据约束条件或者不是来源于上游单据的」（备注 `csnmemo` 不核对）；U8 整单生成时不查。
- 预检的可用量公式见「SQL」一章；货位存量取 `InvPositionSum.iQuantity`（按仓库、货位、存货、批号、自由项）。U8 保存时的库存检查仍可能拒绝（409 带原文，整笔回滚）。

### 保质期存货的批次日期列

- `CurrentStock` 的唯一键是仓库、存货、`ItemId`（自由项）、批号、代管商、销售订单类型和行，不含日期：一个批号在一个仓库只有一条记录、一组日期。销售订单类型和行（`iSoType`、`iSodid`）只对供需政策 LP 且「特殊订单」、行上没有勾 `bLPUseFree` 的存货有值，其余为 0 和空（取自 U8 库存对账的分组条件）。`InvPositionSum` 有代管商、没有销售订单列。
- 出库方向单据行写齐结存记录的 `dMdate`→`dMadeDate`、`dVDate`、`iMassDate`、`cMassUnit`、`cExpirationdate`、`dExpirationdate`、`iExpiratDateCalcu` 后 `Insert` / `Update` 成功，扣在原记录上（已实测材料出库、其他出库、红字采购入库、调拨、货位调整、销售出库换批号、发货单生单）。列名差异：调拨单批号是 `cTVBatch`、失效日期是 `dDisDate`（货位调整单同），发货单生产日期是 `dMDate`。
- 单据行上的日期与结存记录不同时 U8 照收，结存记录改成单据上的日期（实测其他出库）；同一批号再入库给另一组日期同样照收并改记录。接口对出库方向这种请求 409。
- 参照订单生成发货单时，只给批号、不给日期，U8 报「是保质期管理,请输入失效日期」。
- 订单来源采购入库 `Update("01")` 新增行带档案保质期时，U8 按失效日期和保质期天数重算生产日期（给 01-01 与 12-31、30 天，落库生产日期 12-01）。
- 结存记录没有保质期天数时（`other_in` 不给 `imassdate` 时 U8 不按档案补，所以接口在其他入库、产成品入库新增时按档案补），出库单换批号保存后原批号记录的生产日期可能被清空（实测一次：发货单行没有保质期天数、销售出库换批号）。
- 销售出库换批号（`Update("32")`）后删除出库单：`CurrentStock.fOutQuantity` 从换成的批号退回发货行的批号（保质期存货、普通批次存货均实测）。

### 货位

- 带 `cPosition` 保存的单据，U8 在保存时写 `InvPosition`（每行一条），审核、弃审正常。`InvPosition.cvouchtype` 与单据类型短码相同（如 `01`、`09`、`32`、`19`、`34`）。
- 对有 `InvPosition` 行的单据调 `USERPCO.VoucherCO.Delete` 且 `bList`（第 9 个参数）为 false 时，U8 在服务进程里弹模态界面卡死（`bCheck`、`bBeforCheckStock`、`DelSnAndPosFlag` 取任何值都一样），桥靠看门狗 3 分钟后退出。有货位记录的单据永远不要用 `bList=false` 删除。
- 正确做法：在本连接的事务里先 `ClearPosition("<RdID>", err, "<短码，如 08>", conn)`，by-ref `{1,2,3}`，返回 true、`err` 为空，该单据的 `InvPosition` 行被删、表体 `cPosition` 被清空；再 `Delete(type, id, err, conn, ufts, msg, true, true, true)`（`bList=true`），返回 true，单据被删，`InvPositionSum` 回退；不卡、不自行提交。`ufts` 用表头视图的 `ufts` 串，只去右侧空格。不先 `ClearPosition` 直接 `bList=true` 删除，U8 回「存货[..]已经指定了货位,请先修改存货的货位数量.」。`Web_StkDelete` 返回 true 但不删除任何数据，不要用。
- 桥删除各类入出库单时按 `RdID` + 短码查 `InvPosition`，有行才 `ClearPosition` 并用 `bList=true`，否则 `bList=false`；`ClearPosition` 失败回滚 409 `u8_rejected`，提交前确认货位记录和表头都已删除。
- 桥拒绝的改法（U8 是否支持未验证）：删除带货位的行、改带货位行除货位、项目、备注和自定义项以外的字段、给有货位记录的单据换仓库（409）。`Update` 改已有行的货位见「库存已有行货位改写」。
- 调拨单（短码 `12`）实测：
  - 行上带调出货位 `coutposcode` 时，保存就写 `InvPosition`（`cvouchtype='12'`、`bRdFlag=0`、`cSource=货位调出`）并扣 `InvPositionSum`；调入货位 `cinposcode` 保存时不写台账。货位存量不够时 U8 拒绝（「仓库[..]存货[..]的货位[..]不允许零出库!」）。
  - `Update` 改调出货位（含清空、重填）、数量，增行、删行，U8 自己改写台账和 `InvPositionSum`，不需要先取消货位。
  - 审核时台账转到生成的其他出库单、其他入库单。弃审（9 参数、`bList=false`）删除带货位记录的生成单时 U8 自己清台账，不卡住，存量复原。
  - 删除不能先 `ClearPosition`：它按 `RdRecord12` 找表，报「对象名 'RdRecord12' 无效」。直接 `Delete("12", …, bList=true)` 返回 true，台账和存量一并退回。
- 形态转换单、组装单、拆卸单（`15`、`13`、`14`）行上的 `cPosition` 在审核时写成生成单的台账。生成单有货位记录时 `UnVerify` 返回 false（「存货[..]已经指定了货位,请先修改存货的货位数量.」，`bList` 为 true 也一样）；在同一事务里先对生成的 `09`、`08` 各调一次 `ClearPosition`，再 `UnVerify`（`bList=false`）返回 true，生成单删除、存量复原，事务仍由调用方控制。
- 单独取消货位（单据保留，`vouchers/position_clear`）实测：
  - 整单：`USERPCO.VoucherCO` `IniLogin(login, "")`（by-ref `{1}`）后 `ClearPosition("<RdID>", err, "<短码>", conn)`，by-ref `{1,2,3}`。
  - 一行：`USERPDMO.InvPostionPst`，先把 `Login` 设为 `IniLogin` 之后那个 `VoucherCO` 的 `Login`（不设时调用报「未设置对象变量或 With block 变量」），再 `ClearPosition("<RdID>", "<短码>", conn, "<表体 AutoID>")`，by-ref `{1,2,3}`。实测它会把本单其他多货位行（`cPosition` 为空的行）的货位记录一起清掉，桥不用；桥按行取消用 `SavePositionByTempTable`，只装该行要去掉的记录（见「一行多货位」）。
  - 两种调用都认调用方事务（回滚后记录和结存复原），都更新 `InvPositionSum`（出库单加回、入库单减掉）并清空表体 `cPosition`；已审核、未审核的单据都能清。
  - 两种调用都查货位结存不能为负，但返回 false 时已经写了一部分（货位记录已删、结存为负），调用方必须回滚。整单的 `err` 带原文（「仓库[..]存货[..]的货位[..]不允许零出库!」），按行没有任何文本。
  - U8 组件不检查会计期间和记账：库存已结账期间里已记账的销售出库单也能清掉货位。桥自己拒绝库存已结账月份。

### 序列号

在测试账套上实测（库存选项「启用序列号管理」`ST.bEnableSNManage=True`，存货 `Inventory.bSerial=1`）：

- 存储：每类单据一张明细表（采购入库 `ST_SNDetail_PUIN`、其他入库 `ST_SNDetail_OtherIN`、其他出库 `ST_SNDetail_OtherOut`、产成品入库 `ST_SNDetail_PROIN`、材料出库 `ST_SNDetail_MaOut`、销售出库 `ST_SNDetail_SaleOut`、调拨 `ST_SNDetail_Tran`），`iVouchID` 是表头主键、`iVouchsID` 是表体主键，一件一行；`(cInvCode, cInvSN)` 没有唯一索引，唯一性由 U8 组件保证。每个序列号的当前状态在 `ST_SNState`。
- `ST_SNState.iSNState`：入库单保存后 1，入库单审核后 2（在库）；出库单保存后 3，出库单审核后 4。弃审退回上一状态；删除入库单时状态行删掉，删除出库单时回到 2。调拨单保存后调出的序列号为 3；审核时 U8 生成的其他出入库单带上同样的序列号明细，弃审时随生成单一并删掉（状态回到 3）。这些变化都由 `USERPCO.VoucherCO` 的 `Verify` / `UnVerify` 和下述删除调用自己完成，桥不写这两张表。
- `ST_SNState` 没有 `ufts` 列；状态值 0 到 15 的名称见 `UFSTSNSet.xml` 的 `statedefines`。同一文件的 `Vouch` 节给出每张 `ST_SNDetail_*` 明细表对应的表头表（`sMTable`）和单据短码，[序列号查询](ref/stock/serials.md#history)按它对应。发货单、发票、生产订单上的序列号在 `SA_SNDetail_Disp`、`SA_SNDetail_Bill`、`mom_SNDetail`，对应关系同 U8 的序列号流水账过程 `SP_ST_SNLSZ`；`KC_SNDetail_Disp` 是拣货单（`KC_SaleOutOrder`）的序列号，按视图 `KC_SNDetail_DispV` 以 `isdid` 对应拣货单行。
- `USERPCO.VoucherCO.Insert` 不收序列号（参数里只有表头、表体、货位三个 DOM）。不录序列号也能保存；审核时 U8 拒绝「存货[..]的序列号录入个数不等于数量！」。
- 录入：`UFSTSNCO.clsUFSTSNCO`。`Init(login, cn, err)`（by-ref `{0,1,2}`）后，`Load(cn, 短码, domSN, domSNHead, err, domH, domB, bAddew=true)`（by-ref `{0..7}`；短码与 VoucherCO 相同，如 `08`、`12`）按表体每行数量给出 `editprop=A` 的空行（只给序列号管理的存货，仓库、货位、批次已带好）；表头、表体 DOM 取 U8 的视图 `V_ST_SNRdrecord<短码>` / `V_ST_SNRdrecords<短码>`（材料出库表体 `V_ST_SNRdreCords_MA`，调拨 `V_ST_SNTransVouch` / `V_ST_SNTransVouchs`）。U8 新加的 `z:row` 不带命名空间，XPath 选不到，取 `xml` 重新 `loadXML` 后再填 `cinvsn`。然后 `Save(cn, 短码, 操作, domH, domB, domSN, err, bSelfTran=false)`（by-ref `{0..7}`），在调用方事务里写明细和状态，回滚即撤销；操作串（`add`、`A` 等）不影响结果，按 `editprop` 处理。入库的序列号已在库或已录入、出库的序列号不在库时 `Save` 返回 false，`err` 为「存货[..]序列号[..]不符合当前单据约束条件…该序列号目前状态处于…，当前操作需要处于以下状态：…」。
- 对照：`USERPCO.SNCO`（`IniLogin` 后）的 `Update("08", domSN, err, "add", cn)` 传同样的序列号 DOM 返回 false、`err` 为空、什么也没写（`List` 传 DOM 可以读），所以录入用 `UFSTSNCO`。
- 删除：单据有序列号明细时，`VoucherCO.Delete` 以 `bList=false` 调用在服务进程里弹模态界面卡死（同货位）；`bList=true` 返回 false（`msg` 是缺货提示 DOM）。正确做法：同一事务里先 `UFSTSNCO.clsUFSTSNCO.Save_Batch(cn, 短码, "del", "<单据主键>", ufts, err, bSelfTran=false)`（by-ref `{0..6}`，返回 true，明细删掉、状态退回），再照常 `Delete(bList=false)`。同一行既有序列号又有货位时次序是 `Save_Batch("del")` → `ClearPosition` → `Delete(bList=true)`，三步在同一事务里；先 `ClearPosition` 会被拒绝「存货..已经指定序列号! 不能清除货位!」。其他入库、其他出库、材料出库、采购入库、产成品入库、销售出库都已实测；清掉序列号之后 `ClearPosition` 被拒（货位结存不足）时回滚，序列号、货位和单据都不变。`Save_Batch` 的操作串只有 `del` 有效（`delete`、`Delete`、`D` 都返回 false）；以 `editprop=D` 的行调 `Save` 返回 false、不删除。
- 红字：`GetsVouchtypeFromBaseType(cn, domH, domB, 短码)`（by-ref `{0..3}`）按表体数量的正负给出序列号单据类型，数量为负的 `01`、`11` 返回 `01R`、`11R`。`Load`、`Save`、`Save_Batch` 仍传基础短码，组件自己换算；`Load(bAddew=true)` 按数量绝对值给空行。实测状态：红字采购入库 2 → 3，审核 4；红字材料出库 4 → 1，审核 2；弃审、删除逐步退回。
- 参照生成的采购入库、调拨单在 `Insert` 之后同样这样写，来源累计数不受影响。
- 仓库「序列号管理」（`Warehouse.bControlSerial`）没打开时，`Save` 只写明细，不建 `ST_SNState`，也不检查是否在库。
- 新单和增行的序列号、多货位（`positions`）写到哪一行：U8 把请求的行号 `irowno` 原样存进表体，但没有依据说明表体主键按请求次序分配，所以桥按 `irowno`、存货和来源行主键（`iPOsID`、`iArrsId`、`iCheckIdBaks`、`imergecheckautoid`、`iRejectIds`、`iMPoIds`、`iMaIDs`、`iTRIds`、`iDLsID` 中该单据类型有的）对应保存后的行，对不上或不唯一时 409 并回滚。
- `Load(bAddew=true)` 对传入表体的每一行按数量逐件给空行，桥只传要写序列号的明细行。同一张单据另有未带序列号的行时，只传部分表体的 `Load`、`Save` 照常执行，没传的行没有明细。单据已有明细的行 `Load` 返回原有的行而不是空行，此时不改就 `Save` 报「“)”附近有语法错误」，要先清掉。
- 明细行的 `iInvSNCount` 是已录个数，由 `UFSTSNCO` 在 `Save`、`Save_Batch` 时改；`VoucherCO` 按它判断：删有序列号的行报「已经指定了序列号,请先修改存货的序列号数量」，数量改到比它小报「已经指定序列号，不允许当前行数量小于…」，审核报「序列号录入个数不等于数量」。`Update` 把表体 DOM 上的旧值写回表里，所以清掉序列号之后要把 DOM 各行的 `iInvSNCount` 改为 0；加锁后读到单据已没有序列号时，DOM 上不为 0 的也改为 0。
- `Save_Batch` 的第 8 个参数 `sVouchSID` 给一个表体主键时只删这一行（给多个返回 false）；桥整单清掉再写回，没有用它。`Save_Batch("del")` 不改表头 `ufts`，靠 `ufts` 看不出别的会话换过序列号，所以桥修改单据时在读原有序列号之前先加更新锁，次序固定为表头、表体、序列号明细，留到事务结束。
- 修改有序列号明细的单据：桥在同一事务里先 `Save_Batch("del")` 清掉整单，再 `Update`，然后 `Load(bAddew=true)` + `Save` 写回各行最终的序列号。`Save_Batch` 不带 `csnmemo`、`cSNDefine1–10` 等录入的列，写回时由桥填进空行。实测七类单据（采购入库、其他入库、其他出库、产成品入库、材料出库、调拨单、销售出库，含弃审后重新审核）都能这样改；只录了一部分序列号的单据改表头照常保存，审核时 U8 拒绝；一行有多条货位记录时各序列号的货位不变。
- 发货单上的序列号在 `SA_SNDetail_Disp`，`MakeOutVouch` 把它们写到销售出库单并置 `bused=1`；从出库单清掉后 `bused` 退回 0，写回哪个就只占用哪个。发货单有序列号时，出库单的 `Save` 只收该发货行上的，其他的报「不是来源于上游单据的，请修改为其他序列号」。
- 红字出库录入不存在的序列号：选项 `bCanInputSNForRedMaterialOut` 关闭时 `Save` 拒绝，打开时保存，状态 1（材料出库实测）。

### 形态转换单、调拨申请单、盘点单

与调拨单同一个 `USERPCO.VoucherCO`、同一组参数：

- 短码与卡片：形态转换 `15`（卡片 0305，`AssemVouch` / `AssemVouchs`，同表还有组装 13、拆卸 14，按 `cVouchType` 区分），调拨申请 `62`（0324，`ST_AppTransVouch` / `ST_AppTransVouchs`），盘点 `18`（0307，`CheckVouch` / `CheckVouchs`）。缺省模板 `VT_ID` 91、37、29。视图 `AssemM` / `AssemD`、`transrequestm` / `transrequestd`、`checkm` / `checkd`，表头视图的 `ufts` 同 `transm` 已是字符串。
- 审核人：形态转换、调拨申请为 `cVerifyPerson` / `dVerifyDate`；盘点为 `cAccounter` / `dveridate`（不是 `cVerifyPerson`）。
- 形态转换的表体 `bAVType` 是文本「转换前」/「转换后」，按 `iGroupNO` 成组；仓库在行上，表头无仓库。审核生成转换出库（09，收发类别「转换出库」）和转换入库（08，「转换入库」），两张的 `cSource=形态转换`、`cBusType` 为转换出库 / 转换入库，`cBusCode` 为形态转换单号；表体 `RdsID` 审核后仍为空，按表头 `cBusCode` 关联。`bTransFlag` 审核后仍为 0，不能作审核标志。形态转换审核用 12 参 `Verify` 并从字典读出生成单，弃审删除未审核的生成单。
- 调拨申请审核只写审核人，不生成调拨单，也不写核准数量。下游调拨单行 `TransVouchs.iTRIds` 指向申请单行 `autoID`，生成调拨时累加 `iTvSumQuantity` / `iTVSumNum`；关闭人在 `cCloser`，行关闭人 `cBCloser`。
- 盘点：U8 不允许同一仓库有第二张未审核的盘点单，也不允许同一张单上存货、批号（自由项、货位、销售订单）都相同的行。`iCVQuantity` 账面、`iCVCQuantity` 实盘。`iAdInQuantity` / `iAdOutQuantity`（件数 `iAdInNum` / `iAdOutNum`）是账面日期 `dACDate` 到盘点日期之间的调整入库、调整出库数量，不是盘盈、盘亏：视图 `checkd` 的 `icvjustquantity`（账面调节数量）= 账面 + 调整入库 − 调整出库，U8 按「实盘 − 账面调节数量」生成单据。桥的账面取当前现存量，调整数量写 0。盘点账面数量桥按 `CurrentStock` 的仓库、存货、批号、自由项合计，行上有货位时取 `InvPositionSum` 同一货位的结存；货位仓库里行不带货位，U8 保存、删除也接受。同一存货、批号、自由项的行，不同货位可以各一行；一行不带货位、另一行带货位时，`Insert` 和 `Update` 都返回「存货[..]在其他未审核的盘点单上有相同存货存在，不能增加此存货」（没有别的盘点单时也报这句），所以两种范围的账面数量不会重叠，桥不另作扣减。
- 盘点审核：`Verify("18", …)` 12 参（同调拨单，`MakeWheres` 传空、最后一个参数传 `Scripting.Dictionary`），前提是表头 `cCVType`（盘点类型）有值。U8 生单时按它分支：「普通仓库盘点」按「实盘 − 账面调节数量」生成盘盈其他入库（大于 0 的行）、盘亏其他出库（小于 0 的行），差异为 0 的行不生成；把盈亏数量写进 `iAdInQuantity` / `iAdOutQuantity` 会使差异恒为 0，审核成功却不生成单据；其他值（包括空）走倒冲盘点分支，要读盘点期间 `cCVPeriod` 和倒冲数据，`cCVType`、`cCVPeriod` 都为空时在取期间那一步报「类型不匹配生单时出错」，与 `MakeWheres` 和行上数量无关。`Insert` 不会自己填 `cCVType`，桥新增时写「普通仓库盘点」，审核前为空则 409。生成单 `cSource=盘点`，`cBusType` 为「盘盈入库」「盘亏出库」，`cBusCode` 为盘点单号；9 参 `UnVerify` 弃审时 U8 删除生成单。
- 单号：U8 编号规则按短码 15 / 62 / 18 取卡片 0305 / 0324 / 0307（形态转换审核生成的转换入库、转换出库取 0301 / 0302）；表体不写单号列（`cAVCode` / `cTVCode` / `cCVCode`）时 U8 自行补。

调拨单参照调拨申请单：不用 `MakeTransVouchFromTR`（三个 `out` 参数，依赖界面先把选中行写进临时表），改用调拨单新增的 `Insert("12")`，表体写 `itrids`（`TransVouchs.iTRIds` = `ST_AppTransVouchs.autoID`，同采购入库参照订单的 `iposid`）。U8 保存时按 `itrids` 给申请单行累加 `iTvSumQuantity` / `iTVSumNum`，删除调拨单时退回；桥在同一事务里核对。可参照数量 = 核准数量 `iTvChkQuantity` − 累计调拨（U8 参照列表只列核准数量非 0 的行）。超核准由选项 `ST.bOverTransRequestTransfer` 控制。表头 `ctranrequestcode` 由桥写申请单号。U8 是否在行全部调完后自动写 `cBCloser` 未验证。

### 不合格品记录单、不合格品处理单

同一个 `USERPCO.VoucherCO`，短码 `45`（记录单，卡片 0314，模板 8002）、`46`（处理单，卡片 0315，模板 8004），同表 `ScrapVouch` / `ScrapVouchs`，按 `cVouchType` 区分；视图 `KCScrapHead` / `KCScrapBody`、`KCScrapdealHead` / `KCScrapdealBody`；审核人 `cVerifyPerson` / `dVerifyDate`。以下均为实测（无来源单据）：

- 记录单 `Insert`：`cSource` 为空报「使用 Null 无效」，写「库存」可以；`cOutWhCode` 为空报「转出仓库不能为空」；`cInWhCode` 不论传什么，U8 都置成与 `cOutWhCode` 相同。处理单不需要 `cSource`。两种都不收负数量：「…数量不能为负数,请重新输入」；批次存货缺批号：「…有批次管理，请输入批号」。
- 新增、修改、删除都不动 `CurrentStock`。记录单审核（12 参 `Verify`，字典返回生成单主键）：`fDisableQuantity`、`fOutQuantity` 各加本单数量，生成一张未审核的 `RdRecord09`，`cSource`、`cBusType` 都是「不合格品」，`cBusCode` 为记录单号，`cRdCode` 取记录单 `cORdCode`；批号、生产日期、失效日期、件数带到生成单，货位不带。生成单审核后 `iQuantity`、`fOutQuantity` 减少，`fDisableQuantity` 不变。
- 记录单 9 参 `UnVerify` 删除未审核的生成单，两列退回。生成单已审核时桥先拒绝（调用前查一次，在事务里锁住生成单后再查一次），U8 自己的处理未测。
- 处理单审核用 9 参（12 参返回的字典为空）：只减 `fDisableQuantity`，不生成出入库单，弃审加回。数量超过 `fDisableQuantity` 时报「存货…不能超不合格品现存量出库」；记录单的数量已被处理掉再弃审，报同一句。
- 组件在没有外层事务时，被拒的 `Verify` / `UnVerify` 会留下写了一半的现存量；桥始终在请求连接的事务里调用，被拒后现存量不变。
- 记录单与处理单之间没有关联列和累计数量，只通过不合格品数量衔接，所以不做参照生单。
- 处理方式 `cDealMode`、处理地点 `cDealPlace` 是自由文本，处理日期 `dDealDate`，都可空。
- 选项 `ST.bScrapCheck`（不合格记录审核时改现存）打开与关闭，审核、弃审的结果相同；U8 的组件里没有读这个名字的，只有清现存量的过程 `SP_ClearCurrentStock_ST` 读。`ST.bAutoPriceScrRec`、`ST.bAutoPriceScrPro`（自动带单价）只有界面侧的 `USERPVO.dll` 读。
- 单号：组件的 `Insert` 不用传入的单号，自己再取下一个，所以每张单据占用两个流水号，单号隔一个（卡片编号规则 `bRepeatReDo=0`，盘点单 0307 相同）；传空单号记录单报「单据号不能为零、空、空串！」。响应的单号是 U8 实际保存的。
- 未测：由质量单据产生（`cSource` 不是「库存」）的记录单，自由项存货，完全手工编号。

### 限额领料单

- 类型短码 `39`（卡片 0310，`MatchVouch` / `MatchVouchs`），走 `USERPCO.VoucherCO`。短码 `50` 是配比出库单，不是它。
- `Update` 的状态空串是「计划」，`OUTQUANTITY` 是「领料」；12 个参数的 `Verify` 是「分单」，生成未审核的材料出库单；`VouchCheck` 是「审核」，清空本次数量和出库单号，准备下一轮。没有弃审。
- `Verify` 的第 10 个参数是分单字段名的集合，由 USERPVO 的 `DispatchList`（CLSID `{1d64b446-5569-413f-ae5a-44f53354ea96}`）的 `VouchFormats` 给出，传空报「需要对象生单时出错」。字段里没有 `cwhcode` 时，不同仓库的行会进同一张出库单，U8 不报错。
- 必须在外层事务里调用：没有外层事务时，失败的调用会留下部分写入。单据在开事务前 `Load`。实测组合写入的一个事务里先改计划、再生成、再撤回，`Load("39")` 不等锁，读到的是事务里改后的内容。
- `Insert` 不接受空单号，但保存时自己取号，传入的单号不用。先用 `GetVoucherNO` 预览下一个号（不占号）传入，单号连续。
- 表头项目只给 `citem_class` 和 `ccodeobject` 时 U8 不保存，也不报错；连同大类名称 `citemcname`、项目名称 `cname` 一起给才保存，生成时带到 `rdrecords11` 的行上。
- 领料时行上的批号与原来不同（包括从空到有），U8 删除该行、按原行号重建：`AutoID` 改变，`iSumActiQuantity` 保留。以前各轮 `rdrecords11.iTrIds` 仍是旧主键，追溯要按表头 `cBusCode`。
- 一轮里有的行正数、有的行负数时，U8 生成一张同时有正负数行的材料出库单，可以审核，累计数量各自增减。
- `Update("11")` 可以改这种材料出库单的数量、删它的行，但不回写 `iSumActiQuantity`；U8 帮助也写明不能在材料出库单里修改。只改备注、货位、序列号没有影响。
- `UnVerify("39")` 删除本单全部未审核的材料出库单，不退回 `iSumActiQuantity`；同一事务里再把本次数量改成 0、`VouchCheck`，才回到领料前。有一张已审核就拒绝。
- `Delete("39")` 连同全部未审核的材料出库单删除，占用的可用量、货位存量、子件已领数量都退回。材料出库单上有序列号、货位时要先清掉（先 `Save_Batch` 的 `del`，再 `ClearPosition`）。
- 材料出库单的日期是登录日期，不是 `PlanDate`；期间已结账时 `Verify` 报「单据日期所在月份已经结账，请重新输入日期」。限额领料单自己的 `PlanDate` 不受结账限制。
- 限额按累计数量判断：`ST.bOverMatchOut` 关闭报「不允许超限额领料」，打开时按存货的 `fOutExcess`，没有设置报「不允许超限额上限领料」。现存量在材料出库单审核时才查。
- 组件不拒绝、由桥拒绝的：同一轮重复分单、关闭后分单、材料出库单未审核就结束本轮、退料超过已领数量（累计会变成负数）。

### 货位调整单

与形态转换单同一组参数：`Insert("19")` 13 参、`Verify` / `UnVerify` / `Delete` 9 参，都在请求连接的事务里。属第一级写入（受写入策略约束），新增、审核、弃审、删除已实测往返：

- 卡片 0313（`KCAdjust`），表 `AdjustPVouch` / `AdjustPVouchs`，视图 `AdjustPM` / `AdjustPD`（表头视图内连仓库，表体视图内连存货和两个货位档案，表头视图的 `ufts` 已是字符串），缺省模板 `VT_ID` 113。表头主键 `Id`、表体主键 `autoID` 都不是自增列；表体外键 `ID`。审核人 `chandler`、审核日期 `dVeriDate`，另有 `dnverifytime`。`AuditBizObjects` 中有该表（`srcTable=AdjustPVouch`），但未发布审批流（`iswfcontrolled=0`）。表体无 rowversion。
- 行：调出货位 `cBPosCode`、调入货位 `cAPosCode`（两者不同）、数量 `iQuantity`；不用 `RdsID`。带批号、自由项、件数的写法未验证。
- 货位台账：审核时 U8 往 `InvPosition` 写 `cvouchtype='19'`、`cSource='货位调整'` 的行，每个表体行一出（`bRdFlag=0`，调出货位）一入（`bRdFlag=1`，调入货位），`RdID` = 表头 `Id`、`RdsID` = 表体 `autoID`，`dDate` 取单据日期、`cHandler` 为审核人；并更新 `InvPositionSum`。保存时不写台账。不动现存量 `CurrentStock`，不生成其他出入库单。这几张表上无触发器。
- 修改：同形态转换单，`Load("19", "id=<id>", …)` 之后表头 `editprop=M`，行改 `M`、删 `D`、新增克隆已装入的行并标 `A`（新行只留表头外键、行号，补表头单号），再调 12 参 `Update("19", …)`；数量改了按换算率补件数。功能权限同录入 `ST010806`（卡片 0313 的「修改」按钮 `tlbModify` 挂在 `ST010806` 上）。
- 桥在提交前核对：新增、修改后单据与请求一致（修改按改完的整张单据）、无台账、结存未变；审核、弃审后审核人、台账行数（审核 2×行数、弃审 0）和各（货位、存货、批号、自由项）结存变动等于调整单（`UnVerify("19")` 未自行删台账、退结存时回滚 409）；删除后表头、表体已删。代管仓、调出货位有 VMI 结存的请求在调用前拒绝。保质期管理存货的日期列按调出货位结存带（`dMadeDate`、`dDisDate`），见「保质期存货的批次日期列」。

### 单号

`GetNewVouchCode` 和 `PublicSub.SetBillSerial` 都不套用用户设置的编号规则。正确做法：`USCOMMON.PublicSub.GetBillRuleXml(login, 卡片号)` 取规则，按表头值填各前缀的种子（日期按年月日 / 年月 / 年），再 `UFBillComponent.clsBillComponent.InitBill(UfDbName, 卡片号)` + `GetNumber(规则, true)`。取号会改写传入的 DOM，需另建一份表头取号。取号推进 `VoucherHistory`，事务回滚后号不退回，只留断号。

### 改单号

修改未审核的销售出库单（`ccode`）、发货单（`cdlcode`）、未复核的蓝字销售发票（`csbvcode`）时可以改单号，用于删掉旧单据、重新生成后沿用旧单号（同 U8 客户端里重做单据时手工输入旧单号）。

- 编号规则：`VoucherNumber`，销售出库单卡片 `0303`，发货单卡片 `01`，销售专用发票卡片 `07`，销售普通发票卡片 `13`。`bAllowHandWork=1` 完全手工编号，否则 `bRepeatReDo=1`「手工改动，重号时自动重取」，两者都为 0 是完全自动编号。前两种允许改单号，桥对完全自动编号的账套 409 `code_auto_only`（未实测完全自动时 U8 是否覆盖送来的单号）。
- 唯一性：`rdrecord32.cCode` 上没有唯一索引（`ix_rdecord32_ccode` 不唯一）；`DispatchList` 有唯一索引 `IX_Code`（`cDLCode`, `cVouchType`）。桥都自己查：调用前预查一次，事务里调用 U8 之前带 `UPDLOCK, HOLDLOCK` 再查，提交前再查；同表别的单据（发货单查时含退货单）已用该单号 409 `code_taken`。
- 销售发票：`SaleBillVouch` 按（`cSBVCode`, `cVouchType`）唯一，占用只在同一发票类型里查。带着发票号的地方：
  - 应收往来明细 `Ar_Detail` 按（`cVouchType`, `cVouchID`）和对方单据（`cCoVouchType`, `cCoVouchID`）认发票，应收审核时才写入。桥只改应收未审核的发票；往来明细里已有本发票的行 409，新单号已在往来明细里 409 `code_taken`；两个单号在事务里带 `UPDLOCK, HOLDLOCK` 查，保存后再查。总账里引用这两个单号、往来明细却没有回写的应收凭证（上次制单结果不明时留下的）409 `state_mismatch`。
  - 发票在事务里带锁重读：单号、类型与调用前不同，或已被复核、应收审核时 409；现结按重读的值判断，保存后再判断一次。
  - 发货单行、出库单行与发票用主键关联（`SaleBillVouchs.iDLsID`、`isaleoutid`；`cbdlcode`、`cbsaleout` 记的是发货单号、出库单号），不记发票号。先开票复核生成的发货单（`DispatchList.SBVID`）另记发票号 `cSBVCode`；它只在发票已复核时存在，弃复即删，所以未复核的先开票发票改单号不涉及发货单（实测）。
  - 现结单 `SalePayVouch` 按 `SBVID` 关联，是否另存发票号未核实，桥拒绝现结发票改单号（有意控制）。红字发票同样拒绝（有意控制，未实测）。
  - 数电 / 金税发票号列（`taxInvoiceNoFields` 配置的表头列）是另一个号码，不随单号改。
- 残余竞态：U8 客户端里同时手工保存一张同号的销售出库单，不经过桥的锁；桥只能在提交前再查一次，之后的并发写入桥看不到（出库单没有唯一索引兜底）。发货单由 `IX_Code` 兜底，销售发票由（`cSBVCode`, `cVouchType`）的唯一索引兜底。
- 流水号：单号末尾 `GlideLen` 位数字是流水号；`VoucherHistory`（`CardNumber`、`cSeed`、`cNumber`）按种子记已取到的最大流水号，销售出库单只有种子为空的一行（全局流水），发货单按单据日期。改成的单号的流水号必须不大于对应种子的 `cNumber`，否则 409 `code_unissued`（以后自动取号可能重号）。自动编号取不到的单号（手工的别的格式）不查：末尾不是 `GlideLen` 位数字，或规则为定长（`bUnfixLen=0`）而总长与各前缀长加 `GlideLen` 不同。规则没有前缀时整个单号就是流水号，照样查。
- 完全手工编号（`bAllowHandWork=1`）同样查流水号。这种规则下生单不给单号时 `GetVoucherNO` 仍给建议号：取 `VoucherHistory` 的下一个流水号，保存后推进。实测（普通发票卡片 `13`）：单号改成 13 位的合同号式单号、改成大于流水号的 8 位数字都照存，`VoucherHistory` 不变；改成的单号正好是下一个建议号时，之后的生单一直被 U8 拒绝，409 `u8_rejected`「该单据非自动编号，当前单据号重复或非法，请手工修改单据编号或修改单据编号允许自动重取！」，流水号不推进，把那张发票改成别的单号后才恢复。所以还没取到的流水号一律 409 `code_unissued`；总长与规则不同的单号（如 13 位合同号式）照常接受。
- 系统条码嵌着单号：销售出库单表头 `csysbarcode` = `||st32|` + 单号，表体 `cbsysbarcode` = `||st32|` + 单号 + `|` + 行号；发货单 `||SA01|` + 单号，退货单 `||SA03|` + 单号（正式账套数据，不一致 0 条）。普通发票 `||SA72|` + 单号，表体再加 `|` + 行号（测试账套实测）。桥把条码的单号段（按「|」分隔的第四段，等于旧单号时）换成新单号写进 DOM，前缀和行号不动，读条码不设行数上限，只改条码的行标 `M`；条码为空或没有这一段的不改。
- 写法：销售出库单 `USERPCO.VoucherCO` 的 `Load("32")` 之后改表头单号列，再调 12 个参数的 `Update`；发货单、销售发票 `GetVoucherData` 之后改表头 `cDLCode` / `cSBVCode`，`Save` 状态 1。都在桥的事务里。提交前回读：单号、各行（含新增行）条码里没有旧单号那一段、编号历史与调用前相同、只改条码的行数量金额成本批号货位与调用前相同，不符回滚 409 `u8_rejected`。
- 请求的单号与现在相同、别的都不改时不调用 U8，直接回读。
- 实测（测试账套，普通发票 27）：`Save` 状态 1 照存改过的单号，表头、表体条码与写进 DOM 的一致，不推进 `VoucherHistory`；改号后复核、应收审核、制单、取消制单、弃审、弃复、删除都正常，往来明细和凭证按新单号登记。销售出库单（`Update`，规则为「手工改动，重号时自动重取」）同样照存单号和条码，不推进 `VoucherHistory`，改号后审核正常。
- **未实测**：发货单在本节的测试账套上是完全自动编号，只测了 409 `code_auto_only`；专用发票（26）改单号，红字、现结发票，以及 U8 客户端在「修改」时能否改单号。
- 生成时指定单号：销售出库参照发货单生成可以直接给 `ccode`。按来源行 `Insert` 的，在同一事务里先过同一套核对（编号规则、占用、流水号），再用这个号保存并回读；流水号还没有用过时先取一个号，正好是指定的号就用它，否则 409 `code_unissued`；整单 `MakeOutVouch` 的，在生成之后、同一事务里改单号，与其他表头字段合成一次 `Update("32")`；DOM 由请求连接装载（`StockDomLoad`），不是 `Load("32")`。`code_to_head` 在 `Update` 核对之后写进 `rdrecord32_extradefine`。**未在测试账套实测**。
- 断号：重新生成时 U8 已取了一个流水号，改回旧单号后这个流水号空着。U8 客户端里新增时直接输入旧单号不取流水号，没有断号。

### 存货核算记账与出入库调整单（20 / 21）

- 出入库调整单（`JustInVouch` / `JustInVouchs`，`cVouchType` 20 入库调整、21 出库调整）是存货核算的单据：记账把调整单行装进 `IA_Subsidiary`（`cVouType` 20 / 21，`ID` = `JustID` = 表体 `AutoID`，`iPZID` = 表头 `id`，金额取表体 `iJVPrice`，数量为空），并给表体 `cBAccounter` 盖记账人、`dKeepDate` 盖记账日期。记账装数据的存储过程 `IA_AccountLoad` 的第三个参数（调整单条件）为空时不装调整单，条件非空时从视图 `justinvouchsIA870`（只含未记账的 20 / 21，该视图的 `dtAudit` 恒为空，日期取调整单日期 `dJVDate`）装入，其余条件同出入库单。
- 记账同批里，`ia_sp_SetVoucherAccounter` 只给「已带本次记账锁（`IA_ASSUSER` + 记账人）」的行盖章，所以装入调整单后，记账脚本要先给它们加锁；`ia_sp_ClearVoucherAccounter` 在结尾把没盖章的锁清掉。
- 汇总表 `IA_Summary` 的入库金额 `iIMoney` 含 20 的金额（`iMoney` 也含），所以恢复记账要回退汇总表。
- 恢复记账：`IA_sp_RestoreAccGen` 的两段处理（明细账与汇总表、发出明细账）都排除 20 / 21 / 30 / 22 / 65 / 66，对这两类什么也不做；U8 界面另清调整单表体的 `cBAccounter` / `dKeepDate`、删分项表 `IA_JustInVouchs_Item`（`cBusType` 不是「分项调整」的）、刷新表头 `ufts`。出入库调整单有四个来源，明细账 `IA_Subsidiary.cBusType` 区分：空 = 手工录入；`记账` = 记账时系统生成（`IA_sp_CreateJustVouch`，`cAuto='TRUE'`，生成时就带记账人）；`期末处理` = 期末处理生成（`IA_sp_PerdealJustVouch`，`cAuto='TRUE'`）；`在产成本调整` = 成本管理滚动生成（`IA_SP_CreateAdjustVouchForRoll`，`cAuto='True'`，表头 `cJVMemo` 为「在产金额调整」，自己写明细账和汇总表）。`cAuto` 在账套排序规则下不分大小写，不能用它区分。桥的恢复记账只处理前两种：手工的保留、只清记账人（下次记账再装入）；记账时生成的整张删除（否则下次记账会再装入又再生成一张，重复计入）；成本管理生成的留在记账状态（只有成本管理能再生成，`IA_sp_RestoreAccGen` 对 `cAuto` 为 `True` / `FALSE` 的调整单也是保留的），期末处理生成的由取消期末处理删除。
- 月末结账和期末处理前，U8 检查本月是否还有未记账的出入库调整单（`JustInVouchs.cBAccounter` 为空，日期不晚于本月；期末处理另限存货、仓库在本次处理范围内），有就拒绝；桥同样拒绝，只数手工录入的（`cAuto` 不是 TRUE），日期限本月，与记账装入的范围一致。
- 期末处理生成的出库调整单（21，明细账 `cBusType` 为「期末处理」）由 `ia/period_end` 生成，取消期末处理时连同调整单行、没有行的表头一起删除，手工的、记账时生成的 21 不动（它们的明细账行和汇总表金额是 `ia/post` 记的）；恢复记账要求该月已取消期末处理。
- 结算成本处理（采购结算后把结算金额记入存货成本，`PurSettleVouchs.bAccount` 由 0 变 1）：存货核算组件 `USIAAcc.clsAccount` 的 `Init` 接受（连接，账套连接或空），`PurBillAccount(id)` 对结算行 id 和结算单表头 id 都返回 false、什么也不写——它做的是采购发票记账（字符串里的取数条件是 `purbillvouchs`），不是结算成本处理。处理过程（从暂估结算清单挑行、红蓝字回写、更新结算行、回冲）在存货核算的模态窗体里，组件只导出记账的基础操作（写调整、记明细账、记汇总表），没有取消处理的方法。所以接口不做结算成本处理；暂估成本录入见下文「暂估成本录入（`ia/estimate_cost`）」，不经组件。
- 月末结账检查 `Close12_JSNoDeal`：已记账（`cbAccounter` 非空）的采购入库单行，其采购结算按入库行（`PurSettleVouchs.iRdsID`，`cUpSoType` 为 `01`）汇总，结算日期不晚于本月末、数量或金额不为 0，汇总后最小的 `bAccount` 为 0 且结算数量等于入库数量，就拒绝结账；桥同样拒绝（脚本 `ia/close.sql`，编号 50048；没有存货核算数据的月份由 `PeriodCloseChecks` 查同一条件），入库单日期不加条件。在测试账套上，本月以前的月份该检查为 0 行，未处理的结算集中在当前月及以后各月（每个月末都有这些行）。VMI 来源（`cUpSoType` 为 `70`）桥未实测，不检查。
- 非五项核算设置的无界面前向组件（实测）：
  - **`U8IAAutoAcc.clsCostCalculate`**（自动记账）：`Initialize(U8Login*, period:I2*, oCn:ADODB._Connection**, ldate:BSTR*, hdate:BSTR*, beginMonth:UI1*, PrintUser?, PrintDate?)` 后调 `Calculate(bPerdeal=false, bOnlyCheck=false, bAutoServ=true, strMutexErr*?, sWhere="", bCheckMutex=true)`（桥只用于 `ia/post`，`bCheckMutex=true` 已在测试账套实测正常）。其底层 `IA_AccountLoad_AutoAcc` / `IA_AccountLoadDispatch_AutoAcc` / `IA_AccountLoadSale_AutoAcc` 内连接 `IA_AutoAccountVouch(autoid IDENTITY, IDUN, cVouTypeUN, dcreatetime)`，表为空时直接无操作返回 `true`；桥选单与复现脚本同源（`V_IA_rdrecords*` + `IA_ST_UnAccountVouch*`、`justinvouchsIA870`、`SaleBillVouchsIA870` + `IA_SA_UnAccountVouch`，正式记账刷新 `01`/`08`/`09`/`10`/`11` 调 `IA_SP_WriteUnAccountVouchForST`，`32` 调 `IA_SP_WriteUnAccountVouchForST32`），写入本请求待记账单据表头后，`bPerdeal=false` 只记账（先进先出法在记账阶段即原生写入 `IA_ValuationAss`），完成后清空对应队列行。已在测试账套实测通过暂估 `01`、`08`、`09`、`10`、`11`、`20`、`21`、`32`（`发出商品` 与 `销售出库单` 两种模式）、`26`/`27`（`发出商品` 模式），以及 `移动平均法`、`先进先出法`、`月初回冲`、`bAbsOutCost`；「按存货核算」、本月含已结算（非暂估）`01` 行及尚未实测的核算/暂估/销售成本/计价方式继续 409 拒绝（`（该方式尚未实测）`）；直接供应材料出库同复现脚本 409（`50060`）；任一仓库 `cWhValueStyle` 为空时在调用前 409 拒绝（防止 `IA_DataCheck_AutoAcc` 写 `U8.IA.Convolution.008` 于 `ErrLevel=0` 却仍提交）。组件内部自行 `IF @@TRANCOUNT > 0 COMMIT TRAN`，无法经外部 ADO 事务回滚；预演直接停在调用前，仅做只读预检（选项、空计价方式、已结算 `01`、直接供应、期间状态、无成本存货、共享表为空，零写入，`validate`）；正式调用前补写幂等 `claimed`、成功后记 `nonatomic`（按仓库核算、全月平均法等常规设置仍随桥事务原子记 `executed`）。校验错误写进共享表 `ca_tmpresult2`（测试账套核实该表无主键、无自增列、无会话列，故调用前若 `IA_AutoAccountVouch` 或 `ca_tmpresult2` 非空则 409 拒绝、绝不删除已有记录；调用后按整表清空 `DELETE FROM ca_tmpresult2`，与调用期间并发在 U8 客户端执行存货核算的用户存在残余竞态）；`ErrLevel <= 1` 映射为固定安全中文 409（注意即使 `ca_tmpresult2` 写了 `ErrLevel=0` 如 `U8.IA.Convolution.004/006`，正式调用仍可能已提交单据，故 409 附带 `detail.counts` 回读），`ErrLevel > 1` 进 `warnings`，原文与互斥原文只进审计日志。对无成本存货在 `cZero='上次出库成本'` 下会静默按 `0.0000` 记账，桥在调用前预检以保持 `on_uncosted=refuse|skip` 语义。
  - **`U8IARollup.clsCostCalculate`**（期末处理）：`Initialize(U8Login*, period:I2*, sConStr:BSTR, ldate:BSTR*, hdate:BSTR*, beginMonth:UI1*, PrintOrg?, PrintUser?, PrintDate?, dbsTemp?)`（省略可选 `dbsTemp`）后调 `Calculate(bPerdeal=true, bOnlyCheck=false, bAutoServ=true, strMutexErr*)`。底层走 `IA_Subdataleadin` / `IA_Roll`，不依赖 `IA_AutoAccountVouch`。非常规设置 `ia/period_end` 绝不代为记账（有未记账单据先 409 `50043`），开启 `bcheckedpribooking` 且库存已启用时先只读检查截至本月末的未审核未记账单据（口径同 `IA_DataCheck` 的 `U8.IA.Convolution.030`，在调用组件与写幂等 `claimed` 之前 409 `50044` 拦截，不留 `claimed`）；预演只做只读预检（含 `ca_tmpresult2` 为空）即停在组件前（`validate`，零写入），正式调用前补写幂等 `claimed`、成功后记 `nonatomic` 并整表清理 `ca_tmpresult2`。
  - **`U8IARPASrv.clsProductFacade`**（存货核算月末结账）：先调 `RPAExecute(login, "IA01", "<root/>")` 预热登录（嵌套登录按该步骤的 `year` 与月末日期），再调 `DoActionT10(dom, "M1", year, period)`（`dom` 载入根元素 `root` 下含空节点 `param` 的 XML），自行提交并调用 `IA_Close`、置 `GL_mend.bflag_IA=1`、同步更新 `UFSystem..UA_Account_Sub.iModiPeri`。无论预演或正式，在事务提交前均执行无已结算 `01` 行与 `IA_Summary` 期末处理只读检查，未做时在写任何模块前整批拒绝；预演为事务回滚，不调用组件，返回 `validate`。正式执行时调用前先读 `GL_mend.bflag_IA`（读失败按读取出错处理、已为 `1` 按期间已结账 `period_closed` 拒绝、缺行按期间不存在拒绝，均不调用组件），调用组件并捕获异常（返回 XML `<ctext>` 与异常原文只进审计日志），随后在新连接上单条查询同时回读同行 `bflag_IA` 与 `IA_Summary` 计数（为 `1` 按成功并返回该次计数；仍为 `0` 无论是否抛错均按拒绝，保留 `IA_Summary` 未期末处理检查；回读失败或无行 → 504 `outcome_unknown`）。`through=true` 仅在以下两种情形 409 拒绝：`glCloseViaService=false` 且含总账步骤，或同一 `through` 中有数据存货核算期间之后还含无数据存货核算期间。
  - 恢复记账、取消期末处理、取消结账（反向路径）在 U8 中无对应的无界面组件，非五项设置继续 409 拒绝。
- 固定资产计提折旧、月末结账、恢复结账：`clsFaAccountTool.RunAccountTool`（功能号 `FA0510`、`FA0511`）无界面调用返回 false，数据不变，不能经组件做。
- 成本管理：`U8CostRollup.clsCostCalculate` 的 `SetInitParams`（参数是 `Scripting.Dictionary`，不是 .NET `Hashtable`）、`Initialize` 可以调用，`SilentRun` 写了计算开始时间后返回 false（「未设置对象变量」）；它要的 `helper` 对象（`UsCbhs.Helper`、`U8CostRollupFacade.FacadeHelper`）不能在门户外创建。定时任务入口 `U8CostRollupFacade.clsCalc.Alert` 同样报这个错。`UsCbhs.clsProductFacade.RPAExecute` 是成本费用归集的自动化入口（「未启用任何成本费用归集功能」），不是月末结账；`caconfig.xml` 里也没有结账动作。
- 不经门户打开模块界面：U8 门户先 `UFPortalProxy.BusinessProxy.LoginEx(令牌, "", UserData, 子系统信息)`，再 `SubSysLogin("DP", "", "", UserData, 子系统信息)`，打开某个模块前 `clsLogin.SubLogin(子系统)` 加 `SubSysLogin(子系统, …)`，由 `Business.GetLoginObject(模块入口)` 创建模块入口并调用它的 `ILoginable.Login()`。照此顺序在门户外做，门户对象能给出子系统的登录对象，但固定资产模块入口（`GdzcSQL.clsProductFacade`）的 `Login()` 仍返回 false，不访问数据库也没有错误说明，功能界面无法在门户外打开。
- 固定资产卡片修改：`clsFaCards.Transact` 的 `proc=edit` 返回 710「固定资产模块暂不提供edit功能」，EAI 不支持修改卡片。
- 固定资产卡片修改（`archives/update` `fa_card`，受控 SQL，不经组件）：
  - EAI 不提供修改（上条），变动单（13 种）也没有名称、规格型号、存放地点、保管人的变动方式，这四项正是卡片界面直接修改的项目；U8 字段定义 `fa_Items`（`bEdit=1`）：名称 `sAssetName` nvarchar(255) 必填，规格型号 `sStyle` 255、存放地点 `sSite` 50、保管人 `sKeeper` 20（引用人员，`iDictType=23`）可空。
  - 卡片表 `fa_Cards` 每个变动、减少新增一个版本行；U8 自己的批量修改按卡片编号写规格型号、存放地点（`Update fa_Cards Set sStyle=… where sCardNum=…`，不带版本号），所以桥写全部版本行。样本账套里有多个版本的卡片这四列在各版本之间从不相同，桥写之前核对各版本一致，不一致 409。
  - `fa_Cards` 没有 rowversion、没有触发器；`sCardNum` 有索引，桥用键范围 `UPDLOCK, HOLDLOCK`。U8 编辑卡片时的占用是 `fa_Control`（`iType, sID, iStatus, sLockedBy`）和 `fa_Cards.sLockedBy`，桥发现有占用就 409。名称、地点、保管人另见于变动单（`sSiteAfter`、`sKeeperAfter`）、盘点表、年终备份和设备台账 `EQ_EQData`（自有一份，`cCardNum` 关联可空）：都是历史快照或独立数据，桥不改。`fa_Cards_log` 只记新增（1）、删除（2），不记修改。
  - U8 按人员编码或姓名查保管人（`HR_HI_Person`）；样本账套的卡片保管人都是空，存编码还是姓名未能核实，桥原样写调用方的文字并要求能在人员档案里按编码或姓名找到。存放地点样本账套里是自由文本（`fa_Dictionary` 无数据）。
  - 卡片界面保存的实际 SQL 在客户端（记录集更新），无法从程序文件读出；固定资产已结账期间能否改这四项未能核实，桥按「固定资产当前期间已结账不能改」从严。

### 暂估成本录入（`ia/estimate_cost`）

- U8 的「暂估成本录入」是 `CHHS/CHHSSQL.DLL` 里的 VB6 窗体 `frmBatchInputPUCost`（授权 `IA0020`，菜单 `IA0304`），没有无界面组件；`PU_AdjustInvRCost` / `ST_AdjustInvRCost` 是恢复记账用的计划价过程，窗体不用。窗体自己执行 UPDATE 和存储过程，桥直接复现这组语句，不另写业务算法。程序文件里是 UTF-16 字符串，参数按 VB 拼接，字符串之间的顺序是首次使用的顺序，不是参数绑定；所以语句的列和顺序从字符串读出，哪些列一起写按账套数据的恒等关系推定，哪些分支（VMI、委外）按「无法确定则不支持」处理。
- 窗体列表条件（普通采购入库）：`isnull(bgift,0)=0 and cVouchType='01' and isnull(cbAccounter,'')='' and bCosting=1` 并且 `(iProductType<>1 and iQuantity<>iSQuantity and iSQuantity=0) or (iProductType=1 and dMSDate is null)`；另一支 UNION 是受托代销虚拟入库 `PU_T_VMIUsedVouchs`（`cVouchType='70'`，同样未记账、未结算、`bCosting=1`）。界面再叠加仓库 `bincost=1`（仓库数据权限令牌）、存货 / 供应商分类、业务类型、「金额为 0」「单价为空」等筛选，这些只缩小列表。
- 普通采购入库单行的写语句（顺序同字符串）：`Update rdrecord01 Set cMemo = rdrecord.cMemo …Where rdrecords.Autoid = <行>`（表头备注自赋值，行表 `rdrecords01` 没有 `ufts`，这条推进表头 `ufts`）；`Update rdrecords01 set iUnitCost=…,faCost=…,iPrice=… Where autoid=…`（字符串里 `,iAPrice=` 也在同一段）；`Exec Pu_WBRkdCostPrice <行>,<数量小数位>,<单价小数位>,0,<出参>`（与 `PU_AutoSettleSingle` 同一组参数，小数位取 `AccInformation` 的 `iStrsQuanDecDgt`、`iStrsPriDecDgt`）。委外加工（`cBusType='委外加工'` 且 `iProductType=1`）另有 `iMaterialfee`、`iProcessFee`、`iProcessCost` 的写和「加工费不合法」提示；VMI 写 `PU_T_VMIUsedVouchs` 的 `iCost`、`iMoney`、`iACost`、`iAPrice`（先 `Exec Pu_WBVMICostPrice`）。这两支桥不做。
- 账套数据（只记计数）：可录入行（同列表条件）有数百行，全部是普通采购、入库方向、数量为正、本位币、仓库核算，没有采购结算行也没有 `ST_RdRecords_bak` 备份行；这些行 `faCost` 恒等于 `iUnitCost`、`iAPrice` 恒等于 `iPrice`（全部行），`iPrice` 在绝大多数行等于 `round(iUnitCost × iQuantity, 2)`，其余少数行相差 0.01（税额按含税金额反算的行）；`iAPrice <> iPrice` 只出现在已结算的行。所以桥把 `faCost`、`iAPrice` 与单价、金额一起写。`rdrecord01`、`rdrecords01` 没有触发器。
- `Pu_WBRkdCostPrice(@sRdsID, @QuanPoint, @PricePoint, @NumPoint, @iError OUT)`：按该行的 `iPrice`、`iUnitCost`、税率 `iTaxRate`、表头汇率 `iExchRate` / `bCal`（`ForeignCurrency` 按币种名关联，没有币种行时变量取不到值）、扣税类别 `iDiscountTaxType` 重算 `iTaxPrice`、`iSum`、`iOriMoney`、`iOriSum`、`iOriTaxPrice`、`iOriCost`、`iOriTaxCost`，并更新跟踪入库的 `mainbatch.iunitcost`；写失败 `@iError=-1`，正常结束 `@iError=1`，提前返回（备份行分支）不改它：桥只认 1。汇率为 0 或扣税类别不为 0 且税率为 100 时过程会除零，桥在调用前拒绝。该行有采购发票结算行时取发票的金额，`ST_RdRecords_bak` 有同单价的行时只重算税额（保留 `iSum`）：这两种情况桥都不放行。
- 乐观检查：行表没有时间戳，桥在事务里先对表头（`ID` 升序）再对行（`AutoID` 升序）`UPDLOCK, ROWLOCK`，表头第一次被改时按读到的 `ufts` 带条件；改写后命中行数必须是 1。

### 存货核算制单（`ia/voucher`）

- U8 的「生成凭证」是 VB6 界面 `U8.IA.chhssql.frmMakePz`（`CHHS/CHHSSQL.DLL`），没有无界面组件、没有 EAI 模板；它自己 `INSERT GL_accvouch`。桥拼装分录后经本机 U8 应用服务 `voucher/SaveVoucher` 保存（带上 `coutsysname='IA'`、`coutsign='存货核算'`、外部业务号及逐行来源与编辑标志），再在事务里补齐来源列并回写存货明细账。权限检查：制单窗体 `IASCPZ`（生成凭证），删除凭证所在的凭证列表 `IACXPZ`。
- 凭证来源列：`coutsysname='IA'`、`coutsign='存货核算'`（凭证类别在 `csign`）、`coutno_id` = 年度 4 位 + `IA` + 13 位序号（`Ap_CancelNo` 的 `cType='PZ'`、`cFlag='IA'` 行加一）、`coutbillsign` / `coutid` / `doutdate` 是合并进该行的明细中最大的单据类型、单号、单据日期（合并制单的一张凭证上各行的 `coutid` 可以不同）、`idoc` 是单据张数、`bvouchaddordele=1`、`ccodecontrol` 为科目的 `cOther`（`AP` 或含 `IA` 时）否则 `IA,FA,#`、含 `IA` 的科目 `bvalueedit=0`、`doutbilldate` 为制单日期；`coutsysver` 程序里写 `8.0`，U8 客户端生成的凭证上为空。
- 分录：每行明细两边——存货科目（入库借、出库贷）、对方科目（反方向），金额是记账金额（入库 `iAInPrice`、出库 `iAOutPrice`），红字负数留在原方向。按（方向、凭证、科目、币种、科目要求的辅助项、业务员（科目核算个人、客户或供应商时，`cname` 取自它）、自定义项、科目类型是否存货方）`Group By`，借贷合计都为 0 的行去掉，借方在前，再按科目、部门、个人、供应商、客户、项目排，其余按插入临时表的先后（`inid`）。存货方和发出商品方（3201 的对方）的分录 `bcodeedit=0`（科目不可改），其余 1（U8 客户端生成的凭证：存货科目行全是 0，其余行除发出商品外是 1）；`bvalueedit` 为 0 当科目 `cOther` 含 IA。辅助项：部门（科目核算部门或个人）、个人、客户、供应商、项目（项目大类为存货时取存货编码），自定义项按科目的 `bcDefineN` 从单据带；数量写在有计量单位（`cmeasure`）的科目上。
- 存货科目取 `IA_HeadSet`（会计年度）：按存货 → 按存货分类前缀 → 按仓库 → 全空；销售出库（发出商品，`3201`）的对方是同一行的 `cOutHead`（发出商品科目）。对方科目取 `IA_OppHead`：候选行是填了的键都与明细一致的行（收发类别、存货、存货分类前缀、部门、项目大类、项目；对象 `cObjCode` 不参与匹配），按（收发类别、存货、分类、部门、对象、项目、项目大类）升序插入临时表、每行取最大的 `AutoID`，即最后一行。采购入库暂估记账（`bFlag=1`）和红字回冲（24）取暂估科目 `cEstHead`（回冲单 24 / 30 只在 `cSRcVoutype` 为 01 或空时挂原采购入库单，VMI 来源的另有取数），其余取 `cOppHead`。明细行上的部门、收发类别为空时取单据表头的（材料出库、出入库调整单的明细行常没有部门）。
- 摘要：明细行备注 `IA_Subsidiary.cMemo` 非空时用它，否则单据类型名（采购入库单、其他出库单、材料出库单、产成品入库单、出库调整单、红字回冲单、蓝字回冲单、销售出库单等），调拨等成对业务是业务单据名（存货明细账 `cPZdigest` 为「调拨单」「形态转换单」；总账行上「形态转换」「形态转换单」都有，属界面改动）；凭证行取合并进来的最大值。
- 销售成本核算方式（`bSaleType`）为销售出库单时，销售出库在存货核算里是 `32`（为发出商品时是 `3201`）：普通出库单，贷存货科目、借「对方科目」`IA_OppHead.cOppHead`（不是发出商品科目），不写发出商品明细，销售出库单表头 `RdRecord32.cPZID` 写凭证号（与 U8 客户端生成的凭证全部一致）；对方分录 `bcodeedit=1`；客户辅助项取表头开票单位 `isnull(RdRecord32.cInvoiceCompany, RdRecord32.cCusCode)`（`CHHSSQL` 的 32 分支）。U8 客户端生成的凭证上对方科目常被手工改到主营业务成本明细，属手工改分录。
- 调拨、形态转换、组装、拆卸（`cBusType` 前两个字）：其他入库单 08 与其他出库单 09 按 `Left(cBusType, 2)` + 业务单号 `cBusCode` 成对，普通的对方分录不生成，只有存货科目（08 借、09 贷，按方向、科目合并，同科目也不轧差），分录全部 `bcodeedit=0`，`cOppHead` 为空；两边 `sum(iAInPrice − iAOutPrice + iDebitDifCost − iCreditDifCost)` 不为 0 时 U8 另拼一行差额（组装、拆卸取 `IA_OtherAcountSet` 的 `AssemblyCostHead` / `DisAssemblageCostHead`），已有凭证上都为 0。两边的单据表头都写 `cPZID`，同一业务单号的两边凭证号相同。凭证行的 `coutid` 是业务单号 `cBusCode`（不是单据号 `cVouCode`，与已有凭证全部一致），`coutbillsign` 仍是 08 / 09。
- 回写：`IA_Subsidiary` 的 `cPZID`（外部业务号）、`iPZDate`、`cPZtype`（凭证类别）、`cPZdigest`、`cInvHead`、`cOppHead`（`cDifHead` 用于差异）；`iPZID` 在出入库单行上是来源单据表头 ID（调整单是 `JustInVouch.id`），不是凭证号。发出商品明细 `IA_EnSubsidiary`（`InID` = 销售出库单表体行 = `IA_Subsidiary.ID`）写同样的凭证号列，`cOutHead` 为发出商品科目、`cOppHead` 为存货科目。采购入库、其他入库 / 出库、产成品入库、材料出库、销售出库（32）单表头写 `cPZID`；回冲单 24 / 30、发出商品（3201）的销售出库单表头不写。「凭证号参照」`IA_PZNo` 是视图（`IA_Subsidiary` 连 `GL_accvouch`），不用写；出入库调整单表头的 `bPZ` 与制单无关。
- 删除凭证：要求未审核、未出纳签字、未记账；清 `IA_Subsidiary`（`cPZID`、`iPZDate`、`cPZType`、`cPZDigest`、`cInvHead`、`cDifHead`、`cOppHead`）、`IA_EnSubsidiary`（同上加 `cOutHead`）、`RdRecord01 / 08 / 09 / 10 / 11 / 32.cPZID`，另清采购发票、应付明细、结算单 `bMakePz`、产成品分配等其他来源的凭证号，再删总账凭证。恢复记账不删已生成的凭证（总账里会留下没有存货明细账引用的存货核算凭证）。
- 与 U8 客户端生成的凭证对照：存货科目按上述取法与存货明细账逐行一致；对方科目在材料出库、产成品入库、采购入库、回冲单、出库调整单上全部一致，其他出库少数不一致的行是界面手工改过的分录或事后改过的科目设置；单一类型凭证按科目、方向汇总后与总账一致，产成品入库约一半的凭证在 U8 界面里被手工把对方科目拆到了生产成本的明细科目。调拨、形态转换的凭证只有存货科目行，借贷按科目相等或按存货、仓库换科目后合计相等。

## 9. 生产

| 操作 | 调用 | 要点 |
| --- | --- | --- |
| 材料出库 ← 生产订单 | 视图 `RecordOutQ` / `recordoutsq`，`Insert("11")`。表体子件分配 `AllocateId`、订单行序号 | U8 回写子件已领量 `IssQty` |
| 产成品入库 ← 产品检验单 | 视图 `recordinq` / `recordinsq`，`Insert("10")`，非合并检验每张检验单 1 行，表体 `imergecheckautoid=-1` | U8 回写订单行合格入库量和检验单累计入库量 |
| 产成品入库 ← 合并检验的产品检验单（`BMERGECHECKFLAG=1`） | 同上，一个合并来源一行：表体 `imergecheckautoid`=`QMMergeCheckDetail.AUTOID`、`impoids` / `cmocode` / `imoseq` 取该来源的订单行（`SOURCEAUTOID`=`MoDId`）、`inquantity`=该来源 `FREGQUANTITY`，`icheckidbaks` 仍是检验单 `ID`；表头不写 `cmpocode`。`imergecheckautoid` 不在卡片 0411 的 `voucheritems` 里，但在 `RecordInSQ` 视图里 | 合并来源在 `QMMergeCheckDetail`（按来源存 `FREGQUANTITY` / `FCONQUANTIY` / `FSUMQUANTITY` / `BPROINFLAG` / `SOURCEAUTOID`）；表头 `SOURCEAUTOID` 只是其中一个来源（可能为 0）。入库时 U8 回写来源 `FSUMQUANTITY`、表头 `FsumQuantity`（= 来源合计）、订单行 `QualifiedInQty`，满额时来源 `BPROINFLAG=1`；删除时 `Delete` 自己回退。桥提交前在同一事务里核对三处都加了本次数量，删除时核对减回，不符回滚 409 |
| 产成品入库 ← 产品不良品处理单（QM06） | 同上，表头 `csource=产品不良品处理单`；表体 `irejectids`（处理单表体 `AUTOID`）、`crejectcode`、`icheckidbaks` / `ccheckcode`（处理单的检验单）、`impoids`（订单行 `MoDId`，取法同 U8 视图 `QM_RefProReject`）；存货、数量用处理后存货 `CDIMINVCODE`、处理后数量 `FDIMQUANTITY` | 处理单没有累计入库数列，已入库数按 `rdrecords10.iRejectIds` 汇总；U8 入库后置 `QMREJECTVOUCHERS.BFLAG=1`，订单行 `QualifiedInQty` 含不良品入库量。U8 只接受一次入库全部处理后数量（部分入库报「入库数量合计必须等于降级后数量」）。合格入库量达订单数量时 U8 自动关闭订单行（`Status=4`、`CloseUser`、`CloseDate`），之后删除入库单要先打开订单行 |
| 产成品入库 ← 生产订单 | 同上，表头 `csource=生产订单`，表体 `impoids`=订单行 `MoDId`、`inquantity`=订单数量，不写 `icheckidbaks` / `ccheckcode` | `QualifiedInQty` 等于 `rdrecords10` 按 `iMPoIds` 的合计；`ST.bOverMPIn`=True 时允许超订单数量入库（上限看存货 `fInExcess`）。订单行 `QcFlag=1` 且 `ST.bQuality`=True 时须经产品检验单入库，桥 409。桥在同一事务里核对 `QualifiedInQty` 加 / 减本次数量。表头只写 `cmpocode`、不写 `iproorderid` / `cpspcode` 可以保存 |
| 材料出库（无来源） | `Insert("11")`，表头 `csource=库存`、`cbustype=领料`、`vt_id=65`，表体不写 `impoids` | 不回写子件。库存选项 `ST.ballowAddnewVouch`（U8 中「领料必有订单」）为 True 时 U8 拒绝无来源领料（USERPBO 资源 00690），桥先 409；为 False 时可无来源新增 |
| 产成品入库（无来源） | `Insert("10")`，表头 `csource=库存`、`cbustype=成品入库`，表体不写 `impoids` / `icheckidbaks`；部门可空 | 不回写订单和检验单。存货没有「自制」属性时 U8 拒绝：「存货[…]不是自制属性存货，不能录入」。`Update("10")` 可改数量、单价，增删行，换存货；红字行数量为负，`bredvouch` 保持 0 |
| 补料（材料出库 ← 生产订单） | 同材料出库，表头 `biscomplement=1`，`cbustype` 仍写「领料」 | U8 回写子件 `IssQty` 和 `ReplenishQty`，只看 `biscomplement`：只写 `cbustype=补料` 时 `ReplenishQty` 不变，两者都写与只写 `biscomplement` 结果相同。红字补料两个数都减；U8 拒绝：「退回补料数量不可大于补料量」，补料部分按普通退料退报「退料量不能大于已领料量」。补料可超过子件需用量。可与替代料同用，`ReplenishQty` 记在 U8 新建的替代料子件行上。选项 `ST.bComplementMustApply` 打开时 `Insert("11")` 照样保存，组件不检查，桥按选项 409 |
| 修改时新增来源行 | `Update("10")` / `Update("11")` 的表体加 `editprop=A` 的行，来源列同生单 | 可指向本单还没有引用的订单、检验单、合并检验来源，蓝字、红字相同；U8 按行回写各来源累计数，删除后回退。表头不跟着变，桥按修改后的各行重算 `cmpocode`、`cpspcode`、`imquantity`、`iproorderid`（取法同「多张来源」），表头订单号为空也能保存 |
| 两者删除 | 库存通用 9 参数 `Delete` | U8 回退上述累计数 |
| 多张来源 | 一张材料出库可参照多张生产订单，一张产成品入库可参照多张产品检验单、不良品处理单或生产订单；每行写自己的 `impoids`、`cmocode`、`imoseq` | U8 按行回写各来源累计数；修改、审核、弃审、删除同单张来源，U8 客户端做的多来源单据也一样。表头：材料出库 `iproorderid` 取第一行的订单，`cmpocode` 在各行订单不同时为空，`cpspcode` 只在产品相同时写，`imquantity` 只在产品和订单数量都相同时写；产成品入库参照检验单多张订单时 `cmpocode` 为空，参照不良品处理单时取第一行的订单号 |
| 红字材料出库、红字产成品入库 | 同蓝字的 `Insert`，行 `iquantity`、`inquantity`、`inum` 为负，`bredvouch` 保持 0（U8 客户端的退料单也是 0） | 来源累计数相应减少。U8 拒绝：「退料量不能大于已领料量」「红字入库数量不可大于已入库数量」「生产订单已弃审或关闭」。`ST.ballowAddnewVouch` 为 True 时，无来源红字材料出库仍可保存，蓝字报「领料必有来源单据,请检查。」 |
| 超量 | `ST.bOverMPIn` 为 True 时超过检验单合格数量的入库可以保存 | 上限按存货 `fInExcess` 和订单数量算，超过报「超过入库上限比例控制,不能保存」。入库量达到订单数量时订单行自动关闭。`ST.bOverMPOut` 为 True 时超领也有上限，报「领料量超过生产订单计划领料量」 |
| 替代出库 | 行 `cinvcode` 是替代料，`bsupersede=1`、`isupersedempoids`=原子件 `AllocateId`、`isupersedeqty`=被替代的子件数量、`imoallocatesubid`=`mom_moallocatesub.MoallocateSubId`（须带花括号，否则 U8 存成空值且不报错），不写 `impoids`；替代料物料（`bas_part`）的自由项写进 `cfree1`–`cfree10` | U8 经 `Usp_Mo_InsAllocateBySub` 给替代料建子件行（存货和 `Free1`–`Free10` 取自替代料的物料档案，需用量 = 减少数 × `Factor`）、减少原子件 `Qty`，再把出库行 `impoids` 改成新子件行。出库数量大于被替代数量 × `Factor` 时报「领料数量不能超过替代数量!」。减少数：领料含损耗（`ST.bMaterialOutScrapRate`，或订单流程的 `v_mom_docparameter.bRequisiteLoss`）时就是被替代数量；不含时乘 `1 + CompScrap/100` 再按 `iStrsQuanDecDgt` 取整，损耗率为 0 也取整，所以很小的数量可能减 0。实测（精度 2 位，比例 1、2、3，有无损耗率）：被替代 0.333334 减 0.333334 / 0.33，被替代 1、损耗率 5% 减 1 / 1.05。减完不低于已领数量，全部替代或允许超领时原子件 `Qty` 为 0，子件行仍在。出库数量的小数位多于账套精度时 `IssQty` 按取整后的数写。桥不重算减少数，只核对原子件需用量减少（或已到下限、或小到会取整成 0）和新子件行本身。删除出库单只把新子件行 `IssQty` 退回，子件行和原子件 `Qty` 不还原。若把 `impoids` 写成原子件而存货写替代料，U8 也保存，但不按比例折算、不建子件行，桥不用这种写法 |
| 生产订单审核、弃审 | 登录子系统 `MO`。`MoU8Ctx` + `MoOrderU8`：`MOMExecutor.BFMOrder_LoadData("LoadById", moId, ctx)` 装载表头和行，`MoStatusPlan` 构造批处理表与 `allMoDId`（`Ufts3`），在 `TransactionCreator` 事务内调用 `MOMExecutor.BFMomProcess_MOStatusProcess("RLS"/"UNR", ds, allMoDId, ctx)`，按选项调用 `BASExecutor.BFBasProcess_IsExistVariation` / `MOMExecutor.BFMomProcess_SaveVariation`，审核且 `AutoSFCFlag` 打开时调用 `SFExecutor.BFSfcProcess_MoToMoRouting` | 在桥进程内执行，在 U8 事务内提交。订单行状态看 `mom_orderdetail.Status`（3 审核，1/2 未审，4 关闭）；每个目标 `MoDId` 须恰好有一条明确成功的返回行（`Errflag=false`），缺行、重复、空标志或 `Errflag=true` 均在提交前拒绝回滚 409；`AutoSFCFlag` 开启时 `BFSfcProcess_MoToMoRouting` 返回未生成行（`selcol > 0`）时，U8 `MOrderAPI` 与客户端 `OrderBatchProcessor` 仍提交审核并仅记录提示，桥保持一致（记入审计备注，不回滚审核）；调用前先拦截审批流控制、重复计划（`MoClass=3`）与状态不符 |
| 生产订单关闭、打开 | 没有 U8API（`IB_AppTag` 只有新增、审核、弃审、读取、修改、删除），与 U8 界面执行的 SQL 一致（实测核对）：在请求连接的 `CoTrans` 里 `CREATE TABLE #tmp_procmodid (MoDId int, Ufts varchar(30), ProcDate datetime, ErrFlag int, Errno int)`，每行插入 `MoDId`、`convert(char, convert(money, Ufts), 2)`（不去前导空格）、登录日期、`1`、`1`，再 `EXEC Usp_MO_Close @ModifyDate, @ModifyUser, '<ALL>', '', '<ALL>', '<ALL>', '<ALL>', @v_closeflag` 或 `Usp_MO_UnClose`（少最后一个参数），然后读每行 `ErrFlag` / `Errno` | 存储过程见到 `@@TRANCOUNT>0` 不自己开事务，回滚有效。`ErrFlag=0` 成功，行 `Status` 3→4、写 `CloseUser` / `CloseDate`；打开 4→3、清空。`Errno`：101 登录日期所在月已做成本计算（`CaF_IsCalculate`，直接返回），102 有在制品（只在 `@v_closeflag=0` 时），0 不在权限串内（打开时恢复子件预留后预留量超过现存量也记 0），1 未处理（`Ufts` 不符）。`@v_closeflag` 缺省 1（允许关在制订单），桥传 0。`@ModifyUser` 是 `varchar(20)`，被拼进动态 SQL 的字符串常量，含单引号的操作员桥直接拒绝。`CloseUser` 记操作员编码（与 `RelsUser` 一样），不是姓名。权限串传 `<ALL>`，权限由桥判断。建临时表那句不带参数（直接批处理），否则建在 `sp_executesql` 作用域里 |

产成品入库、材料出库参照多张生产订单（实测）：表头 `cMPoCode`（材料出库另有 `iMQuantity`）为空，材料出库的 `iproorderid` 是第一行的订单。修改时删到只剩一张订单的行，桥按剩下的行补上这些列，U8 按给的值落库；再加另一张订单的行，`cMPoCode`、`iMQuantity` 清空，`iproorderid` 仍是第一行的订单。补料的材料出库同时加 `mom_moallocate.IssQty` 和 `ReplenishQty`。

### U8 本身的行为说明：`U8MPool` 是全机共用的一个进程

以下为对 U8 自身 `U8ApiComBroker` / `U8MPool` 机制的实测记录。本项目不使用 `U8ApiComBroker` 与 `U8MPool`（生产订单与物料清单均经 `MoU8Ctx` 在桥进程内直接调用 U8 客户端 .NET 组件 `MoOrderU8`、`MoGenU8`、`BomU8`），因此不经过 `U8MPool`，也不需要全机锁。

- U8 的 `U8ApiComBroker.InvokeApi` 会经 IPC / Remoting 把请求（含序列化的 `EnvContext`）交给本机唯一的 `U8MPool.exe`。
- `U8MPool` 选库依赖进程级静态状态，不按调用方区分：`UAPMetaDbAccessor` 的连接串（最后一次反序列化的上下文生效）、`ConnectionPool.GetConnection(token)`（不加锁地遍历所有线程的连接）、`Cryptography.LoginInfo`、`U8LoginInfoPool`、`MOMServiceRepository` 的 MOM 库连接等。`U8EnvContext` 没有站点、调用方之类可设的隔离键（系统键 `SetApiContext` 拒收）。

### 生产订单新增与删除

生产订单的新增、审核、弃审与删除在桥进程内调用与 U8 客户端卡片和批处理同一套 .NET 组件（`MoOrderU8` / `MoOrderBe` / `MoU8Ctx`）：

- **新增**：登录子系统 `MO`。`BASReferenceObject.ClearAll()` 清线程档案缓存后建空白 `UFSoft.U8.U8M.DOSchema.MO.MOrderDs` 并新增 `OrderRow`，套 `MOrder` 业务对象；按 `MO21` 构造 `AutoDocNoGenerateParam(EnumAutoDocNoType.HandAuto, "MO21")` 并写入登录上下文的 `CreateUser` / `CreateDate`（指定 `mo_code` 时 `IsCurrentDocNoByHand=true`，未指定时由 `U8MCommonExecutor.BFVoucher_GetVoucherID("MO21", map, false, ctx)` 预取并置 `false`，保存内由 `UpdateAutoDocNo` 原子生成真实单号）；经 `MoOrderBe.FillCreate` / `MoOrderBeLine.Add` 赋值表头自定义项、订单行和子件（顺序与 `MOrderAPI` 一致）。写入包在 `MoU8Ctx.InTransaction`（`TransactionCreator.CreateReuiresNewTransactionScope`）内：`CheckStructureIntegrity` → `Pack` → 无子件调用 `MOMExecutor.BFMomProcess_HMOSaveWithDocNoPara`（U8 按标准 BOM 展开），有子件调用 `MOMExecutor.BFMomProcess_ExPortMOSave`（直接返回新 `MoId`）。提交前异常即回滚并返回 409；提交阶段异常则回读确认。
- **新增结果**：`mom_order`、`mom_orderdetail`（`Status=2`）、`mom_morder`（开工、完工日期），`CreateUser` 是操作员编码。不送子件时 U8 按标准 BOM 展开子件（`mom_moallocate`，数量 = `BaseQtyN / BaseQtyD × 数量`）。没有有效物料清单的自制件照样保存，子件 0 行。
- **新增的可选项**（测试账套实测）：不给 `mo_type` 时 `MoTypeId` 为 NULL。表头 `Define1`–`16`，行 `MoLotCode`、`ReasonCode`、`SupplyWhCode`、`Define22`–`37`，来源订单 `OrderType` / `OrderCode` / `OrderSeq`（给行号才写 `OrderDId`，不回写销售订单行的 `iMoQuantity`）照送的值保存。固定换算率的单位另给换算率、或件数 × 换算率与数量不等时，U8 不报错，直接改掉数量。存货没启用的自由项也会存进行，但物料（`PartId`）是不带自由项的那个。
- **非标准订单**：可以是非自制件（U8 要求 `bProductBill`），子件可以与母件相同；没有子件也能保存、审核、报检、入库、弃审、删除。有物料清单时，选项 `MO/bAbnormalGetBomData` 为 0 不展开；送了 `bom_version`（`BomType=1`）或 `bom_ident`（`BomType=2`）并调 `SetBomId` 则展开。
- **送子件**（`components`）：整张订单走 `BFMomProcess_ExPortMOSave`，其中没有展开物料清单的步骤，也不写 `cSysBarCode`、`cbSysBarCode`、`cSubSysBarCode`。`Qty` 优先于用量；没送时数量 = 用量 × 行数量 × (1 + 损耗率)，固定用量不乘行数量；送了辅计量单位时一律重算。`StartDemDate` 同时写 `EndDemDate`。仓库缺省取行的供应仓库。联产品、副产品置 `IsByproduct=true` 和 `ProductType`，供应类型须为领用；工序倒冲要设定工序。
- **有报检单时弃审**：`BFMomProcess_MOStatusProcess("UNR", …)` 返回行 `Errflag=true`，桥在事务提交前直接拒绝回滚（409 `u8_rejected`）；删掉报检单后可以弃审。
- **删除**：`BFMOrder_LoadData` + `BFMOrder_LoadMoAllocates` + `BFMOrder_LoadMoAllocateSubs` 装载整单，检查无重复计划行（`MoClass=3`），事务内调用 `MOrder.Delete()` + `BFMomProcess_HMOSaveWithDocNoPara(ds, null, ctx)`，并按 `MParameters.Instance.Options` 的日志选项（`MoLogNAStatus || MoLogFMStatus || MoLogOPStatus`）调用 `BFMomProcess_SaveVariation(..., EnumVariationStatus.Delete, EnumVariationMode.Manual, 0, 0, "", ctx)`。未审核的订单删掉 `mom_order`、`mom_orderdetail`、`mom_morder`、`mom_moallocate`；已审核或提交前 U8 拒绝的回滚并报 409。
- **替代料**：不送 `components` 时 U8 展开子件的存储过程 `Usp_MO_InsAllocate` 同时把物料清单子件的替代料（`bom_opcomponentsub`，按子件的 `OpComponentId`）复制到 `mom_moallocatesub`（客户 BOM 来自 `bom_cbomcompsub`）；依据存储过程定义，未实测。送了 `components` 时不带替代料。
- **待测试账套实测**：经 `MoOrderU8` 直接调用的新增（标准、非标准、自动编号 / 给定单号、BOM 展开、计划字段、带子件）、审核（含 `AutoSFCFlag` 开启时的工序计划生成）、弃审（含已有报检单拒绝）、删除及变更日志写入。

桥的做法（`MoCreate`、`MoDelete`）：

- 新增前查库：存货存在、未停用，标准订单须是自制件（否则 400）；给了的订单类别存在；自由项已启用；行的辅计量与数量相符；部门存在且是末级；仓库存在且未停用；给了单号时不重复；数量小数位不超过 `iStrsQuanDecDgt`（否则 400）。提交前 U8 拒绝时回滚并 409 `u8_rejected` 带原文。可选字段的请求键、表列名和类型只在 `MoCreateFields` 登记。只给 `qty` 的子件，用量写 `qty` / 行数量，固定用量写 `qty` / 1。
- 结果确认：拿到 `MoId` 时在新连接上核对该单和 `CreateUser`。提交阶段异常或拿不到 `MoId` 时，只认「`MoId` 大于调用前 `max(MoId)`、`CreateUser` 是本操作员、创建时间不早于调用前的数据库时间、每一行的序号、存货、数量、部门、标准 / 非标准、类别、仓库、备注、起止日期（和单号）、给了的其余字段、子件（行号、存货和给了的数量、字段）都相同」的唯一一张；请求带了核对不了的字段（物料清单版本、标识）时不认；否则 504 `outcome_unknown`。
- 删除前查库：各行 `Status` 只能是 1 / 2；`IsWFControlled=1` 且 `iVerifyState=1` 拒绝；被材料出库（`rdrecords11.iMPoIds` = 子件 `AllocateId`）、产成品入库（`rdrecords10.iMPoIds` = 订单行 `MoDId`）引用拒绝；集合生产订单（`CollectiveFlag<>0`，U8 会连带删子订单）拒绝，请在 U8 客户端删。
- 功能权限：新增 `MO02001N`（带子件另要 `MO02001IM` 或 `MO03001IM`），删除 `MO02001D`（卡片）或 `MO03001D`（列表）（UFMeta `AA_FormButtonAuths`；`MO03009*` / `MO02009*` 是补料申请单）；数据权限按行的存货、部门、仓库，同关闭。

### 生产订单修改

桥不用 `U8API/MOrder/MOrderUpdate`：它删除该行全部子件再重插（`AllocateId` 换新，替代料、`OpComponentId`、条码丢失，材料出库行的 `iMPoIds` 成为孤儿）。改用 U8 生产订单卡片同一套组件（`MoOrderU8`、`MoOrderBe`），行字段、替代料、子件增删改共用：

- 装载：`UFSoft.U8.U8M.BFDispatcher.MOMExecutor` 的 `BFMOrder_LoadData`（未审核）/ `BFMOrder_LoadAuditData`（已审核，只装载 `Status` 3），`LoadById`；每行 `BFMOrder_LoadMoAllocates`、`BFMOrder_LoadMoAllocateSubs`（`ByMoDId`）用 `DataObjectReBuilder.MergeWithExclude` 并进数据集。
- 赋值：`UFSoft.U8.MO.BE.MOrder` 的行属性。U8 当场检查数量不少于合格入库量、日期先后；改日期时子件需求日期按工作日历和偏置期重算。替代料、子件直接改数据集的行；替代料主键 `MoallocateSubId` 是文本列，新行写新 GUID 的文本；子件的 `MoallocateSubId` 引用生成它的替代料，所以留下的替代料在原行上改。U8 更新、删除替代料行按 `Ufts` 核对，改之前另比对装载到的整组与请求开始时读的是否相同。
- 保存：`Pack` 之后 `BFMomProcess_HMOSaveWithDocNoPara(数据集, null, ctx)` / `BFMomProcess_AuditdMoSave(1, 数据集, ctx)`。按行状态写库，没动的行不变。改数量时 `UpdComponentQty` 把变动用量子件按新旧数量的比例重算，随后才查已领量（选项 `MO/bCheckModifyMoQty`）。最后发业务通知并重新生成条码。
- **事务**：两个保存在桥进程里没有外层事务，中途拒绝会留下已写的部分。桥把 `Pack` 和保存包在 `TransactionCreator.CreateReuiresNewTransactionScope()`（原拼写）里，正常返回才 `Complete`。它只在 `ThreadContext.ServerToken` 有值时给真事务，否则是空事务。实测（测试账套）是本地事务，不升级 MSDTC；检查已领量时拒绝，表头、行、子件、替代料连同时间戳都不变。
- **表头自定义项、增删行、子件自由项**（已实测，用例 `mo-update-head-defines`、`mo-update-lines`、`mo-components-extras`）：表头自定义项是 `MOrder.UserDefinedItem.SetDefineProperty`，空值清空；`HMOSaveWithDocNoPara` 和 `AuditdMoSave` 都保存 `mom_order` 行，已审核订单也能改。行集合按下标取第 `Count` 个就是新增一行，赋值顺序同 U8 API 的生产订单接口；U8 保存时按物料清单展开子件，写行条码。删行是行对象的 `Delete`，行、日程、子件和替代料一起删除，其他行的 `MoDId`、行号和子件 `AllocateId` 不变。部分审核、部分关闭的订单有未审核行时按未审核保存，已审核、已关闭行的状态不变。
- 按销售订单（`OrderType=1`）下达的行新增、改数量、删除时，未审核阶段 U8 不回写 `SO_SODetails.iMoQuantity`（实测始终为 0，整单新增、删除也一样）。
- 标准订单的行，存货没有建过物料清单时业务对象报「该物料…没有BOM资料」，新增整单和新增行相同；非标准行不受限。
- 子件自由项变了用 `Moallocate.SetPartId`。物料（`bas_part`）只按结构性自由项（`Inventory.bConfigFree1`–`10`）区分：普通自由项改了 `ComponentId` 不变；结构性自由项的组合须已有物料，否则报「物料（物料编码+结构自由项）不存在。」，U8 不在这里建物料。物料变了时 `OpComponentId` 置 0，替代料保留。已领料的子件 U8 也允许改，材料出库行不变。这一步会把数据集的表头行标为已修改。
- **新增的计划字段**（已实测，用例 `mo-create-plan-fields`）：`DMrpQty`、`DLeadTime`、`DWIPType`（只有 1、2、3、5）、子件 `DLotNo` 照写。行供应类型不是 5 时覆盖展开的子件：1、3 照行；2（工序倒冲）而子件没有工序时 U8 把子件写成 1。
- `DFactoryCode` 只在账套选项 `AA/MultiFactoryEnabled` 打开时读取。实测打开后，行和给定的子件都写入 `FactoryCode`；测试账套没有做过多工厂初始化，按物料清单展开的订单 U8 报 SQL 错误，未核对。
- **业务通知**：保存后 U8 加载 `<u8Home>\BusinessNotify\UFIDA.U8.BizNotify.dll`，加载不到就抛 `FileNotFoundException`，条码也不更新，所以 `U8Resolve.SubDirs` 末尾有这个目录。组件初始化时在进程里另装一个程序集解析器；账套配置了生产订单通知时会像 U8 客户端一样发出。
- 条码 `cSubSysBarCode` 由 U8 每次保存重新生成，没有条码的订单会补上，回读不比这一列。
- 有意控制：集合订单、受审批流控制的订单、已关闭的行不改；一次请求里要改的行须同为未审核或同为已审核。U8 的变更日志（`SaveVariation`）不写。
- 卡片删除子件前查 `BFMomProcess_GetSTFlag`（材料出库）、`GetSTApplyFlag`（领料申请）和质检标记，桥相同。新增子件先给临时负数 `AllocateId`，保存时 U8 取号。

### 参照销售订单生成（ATO）

ATO 模型存货（`Inventory.bATOModel=1`）不能用 `MOrderAdd` 建标准生产订单：U8 在订单行校验里遇到「标准订单、ATO 模型、非订单生成（`OrdFlag` 不为 1）」就拒绝（「标准生产订单物料X属性不可为ATO模型」），而 U8 API 的 `MOrder` 只有新增、修改、删除、读取、审核、弃审，没有任何一个会写 `OrdFlag`、`CustBomId`、需求跟踪键。U8 客户端走的是「生产订单生成（参照销售订单）」（`MO05001`），它的组件可以在桥里直接调用：

- 组件：`<u8Home>\U8M`（以及 `AppServer\Bin\U8M`）的 `UFSoft.U8.U8M.BFDispatcher`。`MOMExecutor.BFMomProcess_GetMOGenBaseData(Hashtable, IContextContainer)` 取生单列表（`MOGenBaseDataDs`，表 `MOGenBaseData`），`MOMExecutor.BFBatchProcess_SaveMOGenQtyData(Hashtable, IContextContainer)` 保存，返回逐行结果 Hashtable。这些代理方法按**自己的方法名**拼 BF 动作（`BFBatchProcess_*` 对应 `UFSoft.U8.MO.BF.BFBatchProcess_R`），必须调用真实的公共静态方法，不能自己拼动作名。`IContextContainer` 用 `UFSoft.U8.Framework.ContextSrv.DefaultContextContainer`。
- 线程上下文同 U8 API 框架（`UFSoft.U8.U8M.API` 的 `UAPAPIBase`）：`TargetProviderFactory.SetCustomBFProvider(new U8MEntranceHelper())`、`ThreadDBConnInfo.SetSingleDBConnectionType(true)`、`ThreadContext.SetLoginInfo(U8Login.userToken)`。这几样都是按线程的静态量；写线程会被不同请求、不同操作员、不同账套复用，用完要逐项恢复原值（`ThreadContext.ServerToken`、`ThreadContext.U8LoginInfo`、`ThreadDBConnInfo.DBConnectionType` 有公共 setter；原来的自定义 BF 提供者在 `TargetProviderFactory` 的私有按线程字段里）。单连接模式下 U8M 的数据访问都用 `ConnectionCourier` 按线程缓存的连接，而它取连接时不核对 token：U8 API 框架每次调用后关掉它（`CloseCurrentConnection`），这里也必须在换 token 之前和恢复之前关掉，并 `RemoveCustomTransaction`，否则同一线程上随后的调用（例如另一个账套的生产订单新增）会用到这个账套的连接。
- 列表条件（`Usp_MO_GetMOGenBaseData` 在视图 `V_SA_GenOrdData_ForMO` 上）：销售订单已审核（有变更时变更已审核）、行未关闭（`cSCloser` 空）、存货 `bATOModel=1` 且 `bProductBill=1`（存货档案「允许生产订单」）、所选生产订单类别的生产业务流程（`v_mom_docparameter`，`moclass=1`、`bMMOpeningProcess=1`）`bOrderFlag` 不为 0、预发货日 `dPreDate` 和预完工日 `dPreMoDate` 在日期范围内（为空的行不列出）、可生单数量 `UnGenQty = iQuantity − 手工预留 − iMoQuantity − fomquantity` 大于 0，另按操作员的部门、类别、工厂数据权限过滤。缺省生产部门 `MDeptCode` 是存货的 `cInvDepCode`（无部门数据权限时清空），缺省备注是销售订单行 `cMemo`，`MoClass` 恒为 1。销售订单号、类别编码被拼进动态 SQL（类别编码是 `nvarchar(2)`），含单引号的查不出来。
- 保存参数三层：单号组 → 行组 → 行。同一行组里的行共用第一行的来源行、`Ufts` 回写销售订单，所以每个销售订单行单独一个行组；同一单号组的第一行 `Type=4`（批次首行）、其余 `Type=5`，共用一个 `MoCode`。行的键同 U8 界面：`Id`、`Acc_Id`、`MoCode`（给了按手工编号 `ByHand`，同号返回 `90022` 时 U8 抛「单号重复」；空串按 `MO21` 自动编号，`90022` 时换号重试）、`OrderDId`、`OrderId`、`CBomId`、`InvCode`、`InvFree1…10`、`Qty`、`DueDate`、`CreateUser` / `CreateDate`（取登录信息的 `UserId` / `OperDate`）、`Remark`、`OrderType`、`STProxyWhFlag`（U8 读完生产制造参数后恒为 0）、`MoTypeCode`、`RequisitionFlag`、`MoClass`、`From=SA`、`GroupType`、`Num` / `InvExchRate`（件数、换算率）、`KeepQty` / `KeepNum`（0）、`Ufts`（列表里销售订单行的 `dufts`）、`v_procmodule=2`（自定义项取参数）、`v_MDeptCode`、`v_Define1…16`、`v_Define22…37`、`GenQtyType=1`。
- U8 保存时每行各开 `RequiresNew` 事务：部门、类别数据权限（无权 `Cnt` 901027 / 901028）、取号、`Usp_MO_GenMoFromSo`（写 `mom_order`、`mom_orderdetail`：`OrdFlag=1`、`Status=2`、`CustBomId`=销售订单行 `iCusBomID`、需求跟踪键；`mom_morder` 开工日期按提前期倒推；子件有客户 BOM 按客户 BOM 展开，否则订单 BOM、标准 BOM）、`Usp_MO_SOTOWriteBack`（`SO_SODetails.iMoQuantity` 加本行数量）、ATO 净需求冲减；全部行之后更新条码和销售订单 `ufts`。**按行提交**，而且某一行失败（数据权限、展开失败、回写失败）后 U8 **继续处理后面的行**：前面成功的行已经存在；首行失败时，下一行按 `Type=5` 用首行定下的单号（自动编号时是占位号）自己建表头，得到只含其余行的订单（未实测）。只有首行手工单号重号时 U8 抛异常、整批停下（什么都没提交）。不能包 `CoTrans`。
- 逐行结果 `{Id, Cnt, MoId, MoDId, MoCode}`，`Cnt=0` 成功。错误码：900021 订单数量减预留数量不大于 0，90010 / 900022 BOM 展开失败，900023 客户 BOM 展开失败，900024 / 900025 生成表头 / 明细失败，900027 / 900028 / 900029 子件 / 替代料 / 客户 BOM 替代料失败，900030 销售订单已变更（`Ufts` 不符），900031 回写销售订单失败，900040 存货没有生产单位，901027 / 901028 部门 / 类别无数据权限。
- 超计划下达：U8 界面改生单数量时，只在数量超过可生单数量**且**生产制造选项「允许超计划下达」（`mom_parameter.RlsOverPlanFlag`，为空按允许）关闭时拒绝；允许时没有上限（不看订单数量，也没有比例参数），保存组件和 `Usp_MO_GenMoFromSo` 只拒绝数量不大于 0（900021），`Usp_MO_WriteBackSo` 直接把数量加到 `iMoQuantity`。界面勾「显示已完成」时，已全部下达的行也列出。

桥的做法（`MoGen*`，`vouchers/generate`，`type=production_order`，`source_type=sale_order`）：

- 单号同 MO05001：MO21 单据编号设置完全自动（`VoucherNumber.bAllowHandWork=0` 且 `bRepeatReDo=0`）时不收 `mo_code`（400），完全手工（`bAllowHandWork=1`）时必须给（400），手工改动、重号自动重取（`bRepeatReDo=1`）时可给可不给。
- 登录子系统 `MO`。功能权限 `MO05001M`（生产订单生成列表 `MO_List_MO05001` 的「保存」，UFMeta `AA_FormButtonAuths`）；数据权限按存货和最终生产部门（同生产订单新增），类别的数据权限由 U8 判断（901028 → 403）。
- 调用前在请求连接上按上面的列表条件逐条查，给出确切原因（销售订单不存在 404，未审核、行已关闭、不是 ATO 模型、不允许生产订单、业务流程不允许来源为销售订单（`bOrderFlag=0`；为空时 U8 照样列出）、缺预发货 / 预完工日期 409，来源行不属于这张订单、类别或部门不存在、数量小数位超过 `iStrsQuanDecDgt` 400，单号已存在 409）；然后只取这张销售订单的 U8 列表（含已全部下达的行），可生单数量和缺省生产部门以列表为准：其余列表条件都已先查，不在列表里只剩 U8 按销售订单部门、生产订单类别、工厂的数据权限过滤：受数据权限控制的操作员 403，账套主管 409；`RlsOverPlanFlag` 关闭时超过可生单数量 409，打开时不限；没有生产部门 400。
- 全部行进同一张生产订单，行序按请求；数量改了时件数按换算率重算（件数小数位 `iNumDecDgt`）。预演（校验模式）停在保存之前。调用前把来源、类别、单号、调用前最大 `MoId` / `MoDId` 和数据库时间、每行来源行、数量、部门、调用前 `iMoQuantity` 写进审计事件 `mo_generate_snapshot`。
- 结果确认在新连接上：取 `MoDId` 大于调用前最大值、`OrderType=1`、`OrdFlag=1`、`OrderDId` 是请求的来源行，并且（`mom_order.CreateUser` 是本操作员、`CreateTime` 不早于调用前的数据库时间，或 `MoDId` 是 U8 结果里报告成功的行）的订单行。行数相同、同一张订单、单号（给了时）相同、每行数量、生产部门、类别相同，且销售订单行 `iMoQuantity` 正好加了本行数量，才算成功（保存调用抛了异常但全部对上时 200 加 `warnings`）。一行都没有时：U8 也没报告任何一行成功，按逐行错误码 409（数据权限 403）；保存调用异常一律 504，只有单号已被不含本次来源行的别的订单占用时 409「生产订单号已存在」。其余（部分成功、U8 报告成功却回读不到、对不上）一律 504 `outcome_unknown`，消息列出已生成的行（生产订单号、`MoDId`），不重试。组件加载失败返回 503 `com_unavailable`。
- 未验证（测试账套没有 ATO 存货）：`CreateUser` 是否与操作员编码一致；`bAllowHandWork` / `bRepeatReDo` 与 U8 编号方式（完全手工 / 手工改动 / 完全自动）的对应；浮动换算率按件数基准时的件数。

### 物料清单

U8 物料清单组件的行为如下，桥的实现在 `BomU8`、`BomBe`、`BomCreate`、`BomEdit`、`BomState`、`BomRead`。

- **登录与组件**：登录子系统 `BO`（卡片 `U870_TRANS_BO11`）。全部写操作经 `MoU8Ctx` 调用 U8 客户端业务对象 `UFSoft.U8.BO.BE.BomEntity` 与 `UFSoft.U8.U8M.BFDispatcher.BOMExecutor`，不经 `U8ApiComBroker`，不包 `CoTrans`。每次调用前先执行 `BASReferenceObject.ClearAll()` 清除写线程上的档案缓存。
- **新增**（标准 `BFStandardBom_Save`、替代 `BFSubstituteBom_Save`）：在 `MoU8Ctx.InTransaction` 中经 `BomNewProcess.NewEmpty` 建空 `StandardBomDs`，`CommonInfoWritter.SetBillAuditValue` 按缺省状态补审核信息；表头设 `BomType`、标准 BOM 设 `Version` / `VersionDesc` / `VersionEffDate`（替代 BOM 设 `IdentCode` / `IdentDesc`）后再调 `Bom.SetPartId(invCode, free)`（版本和生效日期须先于 `SetPartId`，否则 U8 按缺省日期和自动递增版本校验）；随后设 `ParentScrap` 与全部子件行（行号、工序、生效/失效日期、用量分子分母、变动标志、损耗率、产出品、产出类型、选项的偏置期/供应类型/计成本/成本在制/仓库/选配/互斥/计划比例、备注、替代料、定位符），经 `InstanceBom.CheckStructureIntegrity()` 与 `Pack()` 收尾；`BASExecutor.BFBasProcess_IsFlowStart("BO11", ctx)` 为真时写 `StandardBom[0].IsWFControlled = 1`；最后按类型调 `BFStandardBom_Save` 或 `BFSubstituteBom_Save`。新 `bom_bom` 行 `Status` 按 `mom_parameter.BomDefaultStatus`（通常 1 未审核），`bom_parent.ParentId` 是母件的 `bas_part.PartId`，子件在 `bom_opcomponent` / `bom_opcomponentopt`。新 `BomId` 按（`ParentId`、`BomType`、`Version` 或 `IdentCode`）在新连接上回读确认（它是 `UA_Identity_Ex` 计数加 10 亿，不是 IDENTITY）。远期生效日期、6 位小数的用量分子和损耗率都原样写入。
- **审核、弃审**：先调 `BFStandardBom_LoadDataByParentId(bomId, 0, ctx)` 读取 `StandardBom[0]["StrUfts"]`（保留原空格），再调 `BOMExecutor.BFBomStateProcess_ChangeState(args, ctx)`，参数 `Hashtable` 含 `BomType`（装箱的 `EnumBOMCatalogType`：1 标准、2 替代）、`BomId`、`ProcessType`（装箱的 `EnumStateProcessType`：2 审核、1 弃审）、`Ufts`、`Reason`（空串）。`BFBomStateProcess_R.__ChangeState` 内部依次校验数据权限、核对 `Ufts`、自行开启 `RequiresNew` 事务执行 `BOStateProcess.ChangeState`，外层不再套 `InTransaction`。审核后 `Status=3`，弃审回 1；审核标准 BOM 时 U8 顺延同一母件其他版本的失效日期，弃审按删除版本的规则恢复前一版本的失效日期；替代 BOM 不影响标准 BOM 的失效日期；弃审不查生产订单是否在用。
- **删除**：在 `MoU8Ctx.InTransaction` 中先调 `BFStandardBom_LoadDataByParentId(bomId, 0, ctx)` 装载，再建 `BomEntity` 调 `InstanceBom.Delete()`（拒绝 `Status=3` 并级联删除 `ComponentOption`），最后按类型调 `BFStandardBom_Save` 或 `BFSubstituteBom_Save`（同 U8 客户端卡片删除）。`Status=1` 的删除删掉 `bom_bom`、`bom_parent`、`bom_opcomponent`；删除最后一个标准 BOM 且存在替代 BOM 或共享 BOM 时 U8 拒绝（`1011050` / `1011051`）。删除不查生产订单：`mom_orderdetail.BomId` 会悬空。
- **修改**：在 `MoU8Ctx.InTransaction` 中按 `BFStandardBom_LoadDataByParentId` 装载、改 `BomEntity`、按类型调 `BFStandardBom_Save` / `BFSubstituteBom_Save`。按行号对上差异更新：目标里没有的行删除，现有行起止日期先挪至 2099-12-01 / 2099-12-31（否则赋值时按旧日期校验），改表头，再逐行写。子件、替代料总是按存货编码加自由项重取物料；`WhCode`、`Remark` 仅在非空时写（清不掉）；表体自定义项、领料部门不写，保留原值；改主用量时业务对象按计量单位组重算（固定换算和缺省基准的浮动换算已实测：换算率不变，辅用量重算；按辅量基准的浮动换算未实测）；替代料按 `PartId` 对上已有的（表体自定义项保留），没送的删掉；定位符按 `Loc` 对上，没送的删掉；分段损耗不处理，保存后原样保留（已实测，两类清单相同）：带分段的行，U8 保存时自动补一条收尾段（终止量 999999999999999999999.999999，损耗率同上一段）；行损耗率 `CompScrap` 可以单独改，不与缺省段联动；删行或删清单时 U8 留下这条收尾段，不随子件行删除（U8 装载时不取它）。固定用量的行不能供应类型为虚拟件，U8 报「"虚拟件"不可为固定用量。」，整次修改不落库（两类清单都已实测）。
- **替代 BOM**（已实测，`BomType=2`，按 `IdentCode` 区分，`Version`、`VersionEffDate` 为空）：新增、修改、删除走 `BFSubstituteBom_Save`，审核 / 弃审走 `BFBomStateProcess_ChangeState`（`BomType=SubstituteBom`）。生产订单按 `bom_ident` 建单后 `mom_orderdetail.BomType=2`、`BomId` 是这张清单，子件按它展开。子件、替代料带自由项时修改后物料不变。母件没有未停用的标准 BOM 时 U8 不让建（`1011005` / `1020018`）；子件等于母件可以保存（U8 只作提示）；同一子件可以有多行。没给日期的子件行从 2000-01-01 起生效。U8 自己的结构展开（`Usp_BO_ExpandByParent`、`Usp_BO_ExpandByComp`、`Usp_BO_BO02001GetRoot`）只用 `BomType=1`。
- **读取**：桥直接查表（`bom_bom`、`bom_parent`、`bom_opcomponent`、`bom_opcomponentopt`）。
- **默认仓库**：新子件行不送 `WhCode` 时 U8 填存货的默认仓库（`Inventory.cDefWareHouse`），已有行不改。
- **替代料、定位符**：经 `BomEntity` 的 `Component.Substitutes` 和 `Component.ComponentLocs` 写入（定位符行号由 U8 按 10、20 排）。U8 业务实体的检查：优先级 1 到 10000、系数大于 0、起止日期有序、替代存货允许做 BOM 子件且是标准件、同一子件下替代存货不重复（`U8.BOM.1011809`）、不能是子件本身（`1011014`）、不能是母件本身（`1020017`）、母件是 PTO 模型或选项类时不能有替代料（`1011098`，`BaseBom.__CheckComponentSubstitute` 在保存时对全部替代料查）、虚拟件和产出品不能带替代料（`1011016` / `1011017`）、替换标志要求替代存货不是 MPS 件且没有替换日期（`1011094` / `1011095`）。替代料没给生效日期时取子件的生效日期，没给失效日期取系统最大日期。
- **生产订单不跟随**：`BFStandardBom_Save` / `BFSubstituteBom_Save` 不调用 `BFBom.ProcMomSub`（U8 客户端改替代料后对未审核、未关闭生产订单重建替代料的处理），已有生产订单子件上的替代料（`mom_moallocatesub`）不随清单变化；新建生产订单展开时按当时的清单复制（`Usp_MO_InsAllocate`）。

桥的做法：

- 做标准 BOM（`BomType=1`）和替代 BOM（`BomType=2`），其他类型 400。读取、列表走 SQL（登录 `SA`），写路由登录 `BO`。
- 新增前查库：母件存在、允许 BOM 母件（`bBomMain`，与 U8 `BaseBom.__CheckParent` 相同，不要求自制）、未停用、有所给自由项的 `bas_part` 行（没给即不带自由项）；子件存在、允许 BOM 子件（`bBomSub`）、未停用、有 `bas_part` 行、不是母件本身（替代 BOM 不查）；仓库存在且未停用；版本号不重复（省略时取最大版本加 `VersionIncrement`）；生效日期不与其他版本重复。新行先按默认仓库规则补仓库。
- 新增后在新连接上按（母件、版本或替代标识、类型）找：U8 返回成功时认创建时间不早于调用前数据库时间的那一行；提交阶段异常时另要 `CreateUser` 是本操作员、行号、子件、用量分子逐行相同。有这个版本却认不了或一行都没有时 504；提交前组件加载失败返回 503 `com_unavailable`。
- 修改：先读出整张清单，把修改叠到现有全部行和标志上，由 `BomU8` 写全部行，标准和替代 BOM 相同：在一个 U8 事务里 `BFStandardBom_LoadDataByParentId` 装载、改业务对象 `BomEntity`、`BFStandardBom_Save` / `BFSubstituteBom_Save` 保存。删掉目标里没有的行，现有行的起止日期先挪到 2099-12-01 / 2099-12-31（否则 U8 赋值时会拿旧日期检查版本生效日期和起止次序），改表头，再逐行写。读清单之前先记下表头、母件、子件、选项、定位符、替代料各行的 `Ufts`，事务内装载后不一致就 409（`BomStamp`）；装载之后的改动由 U8 保存语句的 `Ufts` 条件拒绝。标准 BOM 的这条保存路径未实测。每行把现有的替代料、定位符原样带上（保留）；调用方在行上给了 `substitutes` / `locators` 才换成给的（空数组清空），没给日期的替代料取子件行的起止日期。只收 `Status=1`、`IsWFControlled` 不是 1 的清单；母件、子件、替代料的自由项每次一并给，物料才不变；分段损耗不写，原样留着。改后在新连接上逐项比对表头版本说明、生效日期、母件损耗率和每行行号、工序、子件、用量、损耗率、供应类型、仓库、备注、起止日期、全部标志（`DCompScrapFlag` 除外）、替代料（存货、优先级、系数、替换标志、起止日期）和定位符。
- 审核、弃审：已知业务拒绝（`BomU8.IsRefusal`）在回读前直接返回 409 `u8_rejected`，避免并发操作已将状态改为目标值时被回读误判为成功；仅非业务拒绝的异常才以回读判定。
- 新增行和修改时带了 `substitutes` 的行上的替代料按子件同一套规则查存货（400），不能是该行子件本身或母件本身（400），母件是选项类 409；原样保留的替代料不再查（U8 保存时仍会查全部）。新增认出版本后再核对替代料、定位符，不符 409。
- 删除只收 `Status=1`，并查 `mom_orderdetail`、`OM_MODetails`、`AssemVouch`（组装、拆卸、形态转换）、`MatchVouch` / `MatchVouchs.Bomid`（配比出库）、`TransVouch`（调拨）的 `BomId`，有就 409 并说明是哪类单据（历史表不查）。审核只收 1，弃审只收 3。
- 功能权限取卡片 `BO_Voucher_BO01001` 的按钮（UFMeta `AA_FormButtonAuths`）：查询 `BO01001Q`、增加 `BO01001N`、修改 `BO01001M`、删除 `BO01001D`、审核 `BO01001A`、弃审 `BO01001UA`；数据权限按母件存货。
- 未验证：`CreateUser` 是否是操作员编码；启用审批流时标准 BOM 新增后的审核走向；标准 BOM 新增（`BomU8`）、审核 / 弃审（`BFBomStateProcess_ChangeState`）、删除（`BomBe.Delete` + `BFStandardBom_Save` / `BFSubstituteBom_Save`）经 `MoU8Ctx` 直接调用的实测。

### 成本管理的期间数据（`reports/ca_inputs`）

- 成本核算（CA）每个期间的数据表：费用、约当、分配项目是会计人员录入或从其他模块取数得到的，成本计算读取它们；`CA_TimSt`、`CA_ComPS` 由成本计算（`CaP_CalPrepare`）分别从工时日报 `CA_DayTiS`、完工产量日报 `CA_DaCPS` 汇总生成（连同没有数据的全零骨架行），该期间还没计算时为空或不是最新。表：`CA_TimSt` 工时统计、`CA_DayTiS` 工时日报、`CA_DirMA` 人工费用、`CA_ManCt` 制造费用、`CA_DepCs` 折旧费用、`CA_OnPQu` 在产品固定约当（按会计年度）、`CA_OnPCE` 在产品变动约当、`CA_DistrInput` 自定义分配项目、`CA_ComPS` 完工产品产量统计。表的 U8 标题与常见叫法不一致：`CA_DirMA` 是人工费用，`CA_ManCt` 是制造费用，`CA_DepCs` 是折旧费用。
- 期间列 `iPeriod` 是 `YYYYMM`；`YYYY00` 是期初行。工时日报按 `dDate`（日期）存，没有期间列；成本计算汇总时用会计期间的起止日期（`UA_Period`），会计期间不一定是自然月。
- `cPPID` 是成本核算对象，等于视图 `Caq_CoReal.iRealCOID`（成本中心 + 产品 + 生产订单 / 工序）；`CA_OnPQu` 的 `cPPID` 例外，是基础对象 `Caq_CoBase.iBaseCOID`（产品 × 成本中心，没有生产订单），-1 是缺省系数行；`cDeptID` 在人工、制造、折旧费用表上是成本中心编码（`CA_CostCenter.cCode`），不是部门档案。`CA_ManCt.cAmoID` 是成本项目，名称在 `CA_CostCD`（按年度、成本中心）；同一编码在 `CA_CostCD` 里可能同时有人工要素和制造费用要素两行，制造费用表按制造费用要素（`cAmotype` = 3）取。
- 状态：`CA_CBSys.iCalculate` 是最近一次成本计算到的期间；成本核算结账标志是 `GL_mend.bflag_CA`。计算过的期间不一定已结账，两者要分开看。
- 功能权限：各录入窗体的菜单 id（成本核算配置里的 `ca0302`…`ca0315`，人工费用 `CA0303`、折旧费用 `CA0304` 是窗体 `Uscbhs`）与 `UA_Auth` 的功能 id 同名；这些 id 未在 `UA_Auth` 里逐个核对。

## 10. 总账

- 表一律用 `GL_accvouch` 并显式带 `iyear`，不要用视图 `gl_v_accvouch`。会计年度取登录日期的年份。
- 所有凭证保存（新增、修改、复制、红字冲销、自定义转账、应收应付制单与重做、存货核算制单）均经本机 U8 应用服务（U8FAGHttpPool，同 U8 新界面填制凭证）：`POST voucher/SaveVoucher`，头同汇兑损益结转（`userToken`、`isDebug=True`），正文是凭证 JSON（表头 + `details` 分录 + `cashflows` 现金流量），日期写 `yyyy-MM-ddT00:00:00`。新增 `_status="Insert"`；修改表头和每条分录 `_status="Update"`，另带 `id`（`<iYPeriod>-<isignseq>-<ino_id>`）。成功回应 `{"id":"<iYPeriod>-<isignseq>-<ino_id>"}`，业务错误的回应正文是 `WebApiException:<消息>`。服务在自己的事务里写并提交（不在桥的连接上），自己补 `GL_CashTable.csign`、生成凭证线索号 `cpzchcode`，新增时没有送 `coutno_id` 就自己取（`GL` 加 13 位），保存后 `Gl_mvcontrol` 无残留。桥做完全部检查才调用（本请求剩余时间不足 20 秒时不发送，409），发送前取数据库时间和 `GL_accvouch` 当时最大的 `i_id`（自增，本次写的行都更大），U8 保存时写 `tvouchtime`；登录失效、404 不回读，直接 502（未保存）；其余在一条新连接上回读：修改按键读；新增（含复制、红字冲销、自定义转账、模块制单）按外部业务号读：桥在发送前用 U8 自己的取号过程（`Ap_Proc_CancelNo` 的 `PZ` / `GL`，自带事务）或模块外部业务号取号，写进报文的 `coutno_id`，U8 只在 `coutsysname` 和 `coutno_id` 都为空时才自己取号（`VoucherRule`），回读按年度、期间、类别、`coutno_id` 和 `i_id` 大于发送前的最大值一次读出全部分录（不依赖凭证号，凭证整理不影响），不按制单人和分录内容猜（内容相同的凭证可以有几张）。没有保存成功只留断号。每行 `i_id` 大于发送前的最大值，行数、分录号、科目、借贷金额、摘要、制单人都与请求相同、`tvouchtime` 不早于发送前减 60 秒（两台机器的时钟差；修改时第 1 行的 `i_id` / `RowGuid` 已换新）才认作本次写的；是本次写的、每行都有 `cpzchcode` 且 U8 没有报错才算成功（U8 报了错却找到本次的凭证 504；新增时带本次外部业务号的凭证已在库里，即使内容对不上也是 504「凭证已保存」）。没找到本次写的凭证时：U8 明确拒绝（`WebApiException`）409，修改时原凭证原样还在而服务回其他 HTTP 错误 502，其余（超时、回应成功却没有凭证号、凭证已有改动或已不在原号上、外部业务号重号）504。
- 编号：手工编号（选项 `bProofSndSprt`）时桥给凭证号（本期该类别已用和正在填制的最大号 + 1），自动编号时不送，U8 保存时取号。修改是整张替换：U8 删了再插，凭证号不变，`i_id`、`RowGuid` 换新；保存失败时原凭证不动（桥按第 1 行的 `i_id` / `RowGuid` 是否换新判断）。
- 字段对应：摘要、科目、结算方式 → `csettle`、票号和日期 → `cn_id` / `dt_date`、币种汇率原币 → `cexch_name` / `nfrat` / `md_f` / `mc_f`、数量 → `nd_s` / `nc_s` 和单价 `iprice`、辅助项、附单据数 → `idoc`；修改时备注 → `ctext1` / `ctext2`、外部业务类型 → `coutsign`、原始单据类型和号 → `coutbillsign` / `coutid`、业务员 → `cname`、外部业务号 `coutno_id` 从原凭证照抄；普通总账凭证另送 `ioutperiod` = 期间、`bvouchAddordele` 和 `bvouchmoneyhold` 为 1。空备注 `ctext1` / `ctext2` 存 NULL（同 U8 客户端填制的凭证；桥读这两列都按空串处理），`GL_CashTable` 的 `md_f` / `mc_f` / `nd_s` / `nc_s` 存 0。
- U8 应用服务拒绝晚于服务器当天的凭证日期（「日期不能滞后系统日期」），桥不预查，按 409 `u8_rejected` 返回 U8 原话。
- 实测 `U8PzInsert.clsPZInsert.Transact` 会检查独立的 OpenAPI 许可，许可缺失或过期时返回「调用OpenAPI组件检查返回错误：…」，桥不将其用于凭证保存。
- 作废、取消作废、审核、取消审核、出纳签字、取消签字、删除经本机 U8 应用服务（U8FAGHttpPool，同 U8 新界面）：`POST voucher/CancelVoucher`、`RestoreVoucher`、`VoucherAudit`（`{id, batch:false}`，回应总是 `{code, id, message}`，`code` 200 才是审核了，400 / 500 时 `message` 是原因）、`CancelVoucherAudit`、`CashierSign`、`CancelCashierSign`（以上正文 `{id}`）、`DeleteVoucher`（正文是 id 数组，桥一次一张），头同汇兑损益结转（`userToken`、`isDebug=True`）。id 是 `<iYPeriod>-<isignseq>-<ino_id>`（如 `202611-1-5`），桥从凭证行上读，不按请求拼。签字、审核、作废写的是登录数据的操作员姓名（`UserName`），审核日期是登录日期（`operDate`）。服务在自己的 `TransactionScope` 里写并提交（不在桥的连接上），作废、审核、出纳签字时自己在 `Gl_mvcontrol` 里加锁再放掉，所以桥做完检查先回滚、放掉行锁再调用。业务错误的回应正文是 `WebApiException:<消息>`。
- 与桥原来的 SQL（配置 `glStateViaService=false` 时、以及不论开关的预演 `dry_run` 仍用）的差异：作废时 U8 把 `cbill` 改成作废的操作员，清空 `ccheck`、`ccashier` 和预算相关列（`iBG_*`、`cBudgetBuffer`），把 `GL_tranReport.iflag` 置 1，不清 `CErrReason`；取消作废同样改 `cbill`、清 `cBudgetBuffer`、`GL_tranReport.iflag` 置空。审核、出纳签字一律把 `iflag` 置空（桥只清「有错」2），但 U8 对有错的凭证拒绝签字、审核。取消出纳签字清全部行的 `ccashier`，不看 `ccheck`（桥仍要求先取消审核）。删除除 `GL_CashTable`、`GL_CodeRemark`、`GL_accvouch` 外还删 `GovAccRelate` / `GovAccDiff`、预算占用、`GL_ltdata1`（主管签字）、`AccAttachs`（附件）、`BatchPZ`、`GL_tranReport` 的行，并清掉 `gl_bautotran`（类型 80 / 81）的 `RefVouch*`；`DeleteVoucher` 自己不查作废（`iflag=1`，U8 界面只列已作废、在最后一张已记账凭证之后的凭证），但仍查未记账（`DeleteGL_accvouch` 带 `ibook=0`），不重排凭证号。U8 多查：主管签字（`GL_ltdata1`）的凭证不能作废、取消审核、取消出纳签字，实时销账标志、外部系统凭证（任一行 `coutsysname`）、已记账（作废、取消作废）；审核时再做 `SHVouch_Valid`（空凭证、借贷平衡、日期、凭证类别限制科目）。U8 少查（桥照旧先查）：期间已结账（`GL_mend`）、别人正在编辑（`Gl_mvcontrol`）、红字冲销、各行状态一致、出纳签字要有现金或银行科目行（API 不查，只是 U8 列表按科目过滤）、审核和签字前未记账、`bProofSign` 时先签字后审核、删除前须已作废。桥的门槛：未记账（`ibook=0`）、期间未结账（`GL_mend.bflag=0`）、`GL_mvcontrol` 里没有这张凭证的锁、只动总账自己的凭证时看 `coutsysname`。桥在检查后放掉行锁才调用服务，期间只与桥内的结账、记账 / 取消记账、本期凭证整理互斥（锁键），U8 客户端用户仍可能改动这张凭证；删除在调用前再读一次表头（仍须已作废、未记账），窗口缩小但没有消除。
- 功能权限在 `UFSYSTEM..UA_HoldAuth`（本人或 `UA_Role` 里的角色，或 `admin`）。授权（含个人的账套主管 `admin`）挂在年度库的启用年度（`UFSYSTEM..UA_AccountDatabase.iBeginYear`，`iEndYear` 为空的库管之后所有年度）下，新建年度库时 U8 把授权复制到新的启用年度；U8 还会为之后的每个日历年度写一行账套主管角色行（该年没有年度库也写）；桥按请求年度或年度库启用年度认授权，账套主管同样在这两个年度里认；不看凭证的会计年度，也不看调用方给的登录日期。`GL0201` 填制、`GL0202` 整理、`GL0203` 出纳签字、`GL0204` 审核。
- 数据权限的「用户」对象（`user`，按制单人控制）：打开开关、`AA_HoldAuth` 里没有一条授权时，U8 照样让别的操作员查看、审核他人制单的凭证。所以这个对象不限制查看他人单据，桥的读取不按它过滤（`PermObj.NotForRead`）。
- 记录级授权 `AA_HoldAuth.cACCode` 是「授权类编码」：多数对象就是档案编码（如仓库 `cWhCode`）；`AA_AuthClassSet(cBusObId, cClassEn)` 里登记的对象（实测 `Customer`、`Inventory`、`Vendor`，都是 `Class`）存的是分类编码。`AA_AuthClassDic_Base`（`cBusObId`、`cClassEn`、`cBusObCCode` 等）给出每个（对象、维度）对应档案表上存分类编码的列：客户分类 `cCCCode`、地区 `cDCCode`、专管业务员 `cCusPPerson`、行业 `cCusTradeCCode`，存货分类 `cInvCCode`，供应商分类 `cVCCode`。
- U8 按节点存分级授权：授整个子树时上级和每个下级分类各写一行，只授部分时只写所选末级；档案只挂在末级分类上，所以按档案的分类列与授权码精确相等判断即可，按前缀会多授。
- 总账选项 `bProofModify`、`bAllowSameCheck`、`bAllowUnCheckOther`、`bProofSign`、`bMakShtSort`、`bUseYSKM` / `bUseYFKM` 照 U8 的规则执行。

### 月末结账

- U8 界面的「月末结账」向导经本机 U8 应用服务：`POST balance/MonthCheck` `{iperiod, iyear, isCloseAcc:false}` 回一个布尔对象 `GLUpper_Lower`、`GLSum_Vouch`、`GLSum_Ass`、`GLAss_Vouch`、`GLSum_MultiAss`、`GLAss_MultiAss`、`GLMultiAss_Vouch`、`GLMonthCheck`（实测本期有未记账凭证时只有最后一项为 `false`）。向导只按 `GLMonthCheck` 放行（桥同样只按它拒绝结账，对账各项不平不拦）；按 U8 代码，它等于「没有未记账凭证、总账与明细账（含上下级）平衡、其他系统（应收、应付、成本、固定资产、项目、存货核算、薪资、出纳）本期已结账」，辅助账各项对账和试算结果不影响它。
- 检查会写库：报告写进 `GL_AccJZReport`（`cno` 序号、`ctext` 正文、`iperiod`、`iyear`，按 `id` 先后即行序；先删该期再插，实测一次 152 行，含未记账凭证清单如「付款凭证10号」、试算平衡表、账账核对、工作量、其他系统结账状态）；按 U8 代码另写对账错误 `GL_merror` 和 `GL_mend` 的 `dpri_check`、`bpri_check`。不改结账标志。
- `POST balance/MonthSettle` `{iperiod, iyear, isJz, isCloseAcc:false}`：成功 200、正文空；`isJz:true` 置 `GL_mend.bflag=1`，账套总账选项 `bAdjust`（调整期）为 False 时同时置 `bflag_GLGZ=1`，`isJz:false` 取消结账、两个标志清 0（实测）。它不做任何检查（实测本期有 123 张未记账凭证照样结账），用自己的数据库连接提交，调用方的事务管不到；出错回 HTTP 500。`isCloseAcc:true` 是「关账」，只改 `bflag_GLGZ`。取消结账在向导里要输口令是界面行为，接口不要。

### 记账

- U8 界面的「记账」经本机 FAG HTTP 池（`U8FAGHttpPool.exe`，`u8api/fag/balance/*`）调用 `<u8Home>\LZW` 的 `UFIDA.U8.GL.Rules.BalanceRule` → `UFIDA.U8.GL.Dal.BalanceDao`。桥在进程里直接用这两个程序集（AnyCPU、net4.8），另需 `LServer\UFIDA.U8.U8HttpPoolContext.dll`、`Framework\UFSoft.U8.Framework.LoginContext.dll`，其余依赖只在记账调用期间按短名在 `LZW`、`LServer`、`Framework`、`U8Framework`、`Interop`、安装目录下解析。全部反射晚绑定（加载、依赖解析、登录上下文在 `GlNet`、`GlNetCtx`，记账的方法在 `GlPostNet`），缺了 503。
- 上下文：在执行线程上设 `HttpLoginContext.UserData`（`[ThreadStatic]`）：`ConnString4Dn` = 登录对象的 `UfDbName` 去掉 `Provider`（要用 U8 自己的库账号，记账跨库读 `UFSystem`），`UserName` = 操作员姓名（写进 `cbook`），`AccID` = 账套号，`operDate` = 登录日期；`finally` 里清掉。年度是方法参数。
- 顺序（同 U8 界面）：`BalanceDao.VouchPostGather(期间, ccash, tcond, imaster, 年度)`（`ccash` = `bProofSign`、`imaster` = `bMasterSign`；`tcond` 形如 `(isignseq=1 and ino_id in (1,2))`，主管签字开着时列名带 `A.`）先删本年度的 `GL_mpostcond1` 再由 `GL_P_JZA` 填入合格的凭证（不合格的静默跳过），返回的 `Table3` 是范围内未记账的凭证；然后 `BalanceRule.VouchPostAll(期间, 年度)` 记 `GL_accsum` / `GL_accass` / `GL_AccMultiAss` 并回写 `GL_accvouch`、`Gl_mpostcond`。`VouchPostAll` 自己不查任何状态，只记 `GL_mpostcond1` 里的凭证。
- 事务：U8 的 DAL 每条语句新开连接，`VouchPostAll` 里用缺省构造的 `TransactionScope`（单独运行时 Serializable、60 秒），它加入外层事务时不比对隔离级别、不另起计时器。桥在外面包 ReadCommitted、超时 5 分钟的 `TransactionScope`，桥自己的读写用同一个规范化连接串（`Min Pool Size=1`），同一时刻只开一条，不升级 MSDTC；Complete 之前核对 `DistributedIdentifier` 为空，不是就回滚、503；成功响应带 `local_txn: true`。事务第一条语句给 `GL_mpostcond1` 加表级更新锁（`UPDLOCK, HOLDLOCK, TABLOCK`），快照读 `GL_accvouch` 带 `UPDLOCK, HOLDLOCK`，桥的记账一律持锁键 `gl:post`（`GL_Acc_Temp*` 是账套库里的共用表）。`GL_P_JZA` 在 `@ccash=1` 或 `@imaster=1` 时对实例共用的 `tempdb..GL_jztmp` 做 DDL，锁持有到提交：同一实例上所有账套的记账都会等桥提交。
- 错误：死锁、锁超时、执行超时、事务中止都已回滚，503 可重试；U8 组件抛的非 SQL 异常 409 `u8_rejected`；其他 SQL 错误 500（`GlPostErr`）。
- 范围表：`GL_mpostcond1` U8 记完不清；里面有未记账凭证说明有人汇总了范围还没记账或已放弃，U8 自己的汇总直接覆盖，桥也覆盖。`VouchPostAll` 先把本年度范围复制到 `Gl_mpostcond`，桥随后在同一事务里清掉 `GL_mpostcond1` 本年度的范围，所以 U8「恢复记账前状态 → 最近一次」照常可用。
- 与 U8 客户端交错（未实测）：U8 用户在桥加锁前已在记账向导里汇总、桥记完后再点「记账」时，U8 在空范围上什么都不记（可能照样报成功）并清空 `Gl_mpostcond` 本年度，「恢复记账前状态」就撤销不了桥这次的记账。应让对方重新汇总再记账。
- U8 缺陷（实测）：记账回写 `update gl_accvouch set ibook=1, cbook=N'<UserName>' from gl_accvouch INNER JOIN GL_mpostcond1 ON (iperiod, isignseq, ino_id)` 不带年度：别的年度期间、类别、凭证号相同的凭证会被标成本操作员记账。桥在同一事务里快照这个 `UPDATE` 能碰到的全部非本次凭证行（`i_id`、`iyear`、`ibook`、`cbook`），调用后按 `i_id` 改回并核对。姓名直接拼进 SQL，带单引号的操作员桥调用前拒绝。
- 年度首张凭证（本年没有 `ibook=1`）：`bAllowKeepAccouts` 为假时先期初对账 `BalanceRule.QcCheck(0, 年度, -1)`（界面只看 `GLUpper_Lower`、`GLSum_Ass`、`GLSum_MultiAss`、`GLAss_Vouch`；它清写 `GL_merror`、更新 `GL_mend` 第 0 期的 `bpri_check`；这条路径未验证，桥内失败时 409），再期初试算 `BalanceDao.GetTrialBalance(0, 年度)`：一级科目第 1 期 `mb` 借正贷负合计为 0 才平；年中建账（建账年度等于操作年度、建账期间大于 1）时用 `GetTrialBalance(1, 年度)`，即第 1 期的 `me`。
- 作废凭证（`ccheck is null and iflag=1`）也被记账，只打标志，不计入发生额。出纳凭证按 `(code.bbank ^ code.bcash)=1` 判断。桥的预检与此一致。

### 取消记账（只限测试账套）

- U8 的「恢复记账前状态」没有可调用的组件，桥按记账的公式反做：范围取 `Gl_mpostcond` 本年度（记账时从 `GL_mpostcond1` 复制过去的最近一次范围），按记账的联表和 SET 公式把发生额取负再做一遍（`GL_accsum` 本期和后续期间的余额链、`GL_accass`、`GL_AccMultiAss`；按币种分行看总账选项 `IsUseMultiCurrency`，本位币名称取 `UFSYSTEM..UA_Account.cCurName`），凭证改回 `ibook=0`、`cbook` 为空，最后删掉 `Gl_mpostcond` 本年度。锁的顺序同记账（`GL_mpostcond1` 表锁 → 范围 → `GL_mend` → 行），每条语句都带年度。
- 记账时新插的余额行只改回零、不删（U8 不保留记账前的状态，分不出哪些行是那次新插的）。
- 提交前自检：科目总账发生额与已记账凭证重算一致、余额首尾相接、辅助账发生额一致，不符回滚。
- 功能 id 暂按记账 `GL0208`；U8 的恢复记账通常只给账套主管，授权目录里没有单独的 id。

### 红字冲销

- U8 做的红字冲销凭证：摘要前缀 `[冲销yyyy.MM.dd 类别-NNNN号凭证]`（原凭证的制单日期、类别字、补零的凭证号）加原摘要；红字凭证的 `cblueoutno_id` = 原凭证的外部业务号 `coutno_id`，自己的 `coutno_id` 从 `Ap_Proc_CancelNo` 的 `PZ` / `GL` 计数取；辅助项、结算方式、票号、币种汇率、原始单据、业务员照抄，金额、原币、数量取负，附单据数照抄，类别同原凭证。常见用法是跨年冲销（上年 12 月的凭证在本年 1 月冲销）。桥默认整张、一次冲销；传 `entries` 时支持部分冲销（按分录号挑选或指定冲销金额 / 原币 / 数量，现金流量按比例缩放），传 `allow_repeat: true` 时允许对已冲销凭证再次冲销。
- 若原凭证缺少 `coutno_id`，桥在保存红字凭证后的事务里给原凭证补一个（原凭证所在期间已结账时照样补，只是关联标识）。红字凭证的金额、原币、数量、现金流量在 `SaveVoucher` 报文里写负数（单价写正数），红字凭证的 `coutno_id` 由 `GlSaveSvc` 在保存前取得，保存后在事务里补写 `cblueoutno_id` 和附单据数。

### 复制凭证

- U8 客户端的「复制凭证」（授权 `GL0213`，填制凭证 `GL0201` 界面里的按钮，选项 `iCopyVoucher`）是 `ZzPz.clsPZ` 里的模态窗体，没有无界面的复制方法；API 读源凭证后按 `gl/vouchers/create` 的路径经 U8 应用服务 `voucher/SaveVoucher` 新增，新凭证是总账来源、未审核、未出纳签字、未记账，不会动源凭证的审核、记账状态。
- 不带过去的列：`coutsysname`、`coutno_id`、`cblueoutno_id`、`coutbillsign`、`coutid`、`coutsign`（带了会抢占应收、应付、存货核算的关联）。与新增一样不写自定义项。
- 每份新凭证单独保存一次（自己提交），号同新增（自动编号由 U8 取），`GL_CashTable.csign` 由 U8 应用服务写入。

### 现金流量录入

- U8 客户端的「现金流量录入修改」（授权 `GL0077`，填制凭证、凭证查询界面上的按钮）是 `U8CashFlow.clsMain.ShowCashFlow` 的窗体。无界面的组件是 `U8CashFlow.VoucherProvider`：缺省接口只有 `CreateCashFlowCollection`，读取和保存在它实现的 `_IGlVoucherProvider` 接口上，晚绑定看不到，要按接口名取 IID、`QueryInterface` 后走该接口的 `IDispatch`（桥的 `ComIface`）。ProgID `U8CashFlow.IGlVoucherProvider` 是接口类本身，调用全返回空。
- 参数全按值传。类型库写的是按引用，按引用传连接时 `DISP_E_TYPEMISMATCH`。实测可用的调用：`set objLogin = 登录对象`；`GetCashFlowColFromDB(连接, "GL_accvouch", 期间, 类别序号, 凭证号, 制单日期)` 返回集合；集合的 `_IXmlSerializable.Save()` 返回一段 XML：根元素 `root`（属性 `iperiod`、`isignseq`、`ino_id`）下是 `struct` 与 `rows` 两段，每条现金流量一个 `row`；`struct` 列出各字段（`key`、`RowGuid`、`iYear`、`iPeriod`、`iSignSeq`、`csign`、`iNo_id`、`inid`、`cCashItem`、`md`、`mc`、`ccode`、`md_f`、`mc_f`、`nd_s`、`nc_s`、辅助核算、`cDefine1`…`cDefine16`、`dbill_date` 等），行上的日期写成 `2026/9/5` 的样子。
- `SaveCashFlowColFromXml(连接, "GL_accvouch", 期间, 类别序号, 凭证号, XML, true)` 先删后插，替换这张凭证的全部 `GL_CashTable` 行（一条分录拆成多行可以），再从 `GL_accvouch` 回写 `cexch_name`、`csign`。XML 不带 `struct` 时报「不存在的对象！」；新行 `RowGuid` 留空可以保存。
- 组件认调用方的事务（调用前开事务，回滚后表里恢复原样）。最后一个参数为 `true` 时 U8 核对现金流量合计与凭证上现金科目的金额，不符时以 COM 错误抛出「你能录入的现金流量合计金额:流出 …」「实际金额：流出 …」（两行），没有改动。
- 组件不查审核、出纳签字、记账和期间：已记账的凭证照样保存，凭证的审核、签字、记账标志不变。总账已结账月份由桥拒绝（月末结账后报表已定稿）。

### 应收、应付生成的凭证的修改（`gl/vouchers/update` 与 `arap/voucher/redo`）

- **经本机 U8 应用服务修改（`gl/vouchers/update`）**：实测本机 U8 应用服务（`U8FAGHttpPool` `voucher/SaveVoucher`）在修改 `coutsysname` 为 `AR` / `AP` 的未审核未记账凭证时，按 DTO 表头与逐行传入 `coutsysname`、`coutsign`、`coutno_id`、`coutbillsign`、`coutid`、`doutbilldate`、`doutdate`、`bvalueedit`、`bcodeedit`、`bPCSedit`、`bCusSupInput`、`ccodecontrol`、`bvouchAddordele`、`coutaccset`、`ioutyear`、`ioutperiod` 并原样落库且刷新 `cpzchcode`。桥在调用前严格执行原凭证行级锁（`bvalueedit=0`、`bcodeedit=0`、`bvouchAddordele=0`、受控分录不可调序或删除、禁止新增或改用 AR/AP 受控科目），保存后回读核对来源列、锁标志与 `Ar_Detail` / `Ap_Detail` 的 `ino_id` 指向，并按 `bFillbackDigest` 同步回写摘要与项目。当修改未改动制单日期（`head.date == 原凭证日期`）时，桥跳过 `bMakShtSort` 序时检查。
- **原号重做（`arap/voucher/redo`）**：支持 `sale_invoice`、`purchase_invoice`、`ar_receipt`、`ap_payment`、`ar_bill`、`ap_bill`、`ar_refund`、`ap_refund` 全部 8 类 AR/AP 单据（跨月闸门 `DocMonthGate` 按各单据自身类型解析，只读例外另见 [已知限制](limitations.md)）。经本机 U8 应用服务 `voucher/SaveVoucher`（`GlSaveSvc.Replace`，`_status="Update"`）原号替换，沿用原凭证号、原制单人与原外部业务号 `coutno_id`，随请求送出全部来源列与受控锁标志并回读核对；随后在同一事务中幂等执行 `ArapVoucherBack.PatchGl` / `Mark` 补写 `GL_CodeRemark`、`iprice=0` 与往来明细 `ino_id` / `isignseq`（`Ar_Detail.ino_id` / `Ap_Detail.ino_id` 是往来行与结算行的分录号；票据登记行 `iFlag=3` 按单据内同科目首行 `ByAccount` 回写）。注意查询 `GL_accvouch` 时须 `order by GL_accvouch.inid`（不能按 `convert(varchar(6), inid) as inid` 别名排序，否则 ≥10 行凭证会按字符串字典序乱序）。历史未完成补回的凭证仍可经 `repair: true`（`ArapVoucherRedoFix`）修复。

### 期间损益结转、自定义转账（只限测试账套）

- 转账定义只在 `GL_bautotran`：`itype=30` 期间损益，每个转账序号 `ctran_id` 两行（`inid=1` 损益科目、第 2 行本年利润科目），没有公式，`bd_c` 不用（方向按余额）；`itype=10` 自定义转账，`ccode` 行科目、`bd_c` 1 借 0 贷、`cformula` 金额公式（另有数量、外币公式 `cformula_s` / `cformula_f`）、`cdigest` 摘要、`ctext` 说明、`csign` 凭证类别；`itype=50` 是汇兑损益结转定义，只有一行、`ccode` 为空，只用它的凭证类别 `csign`（`gl/transfer/fx` 的缺省类别）。定义上的运行列（`RefVouch*`、`iCount`、`bAuto`、`operater`）U8 不维护。
- 公式：桥只支持 `QM(科目,月)`、`QM(科目,月,,部门)` 乘常数和 `CE()`，`QM` 的科目可以不是本行科目。带方向的按年取数 `QM(…,年,借|贷)`、多辅助项与 `FS`、`JE`、`QC`、`LFS` 均未与 U8 结转金额对照，桥维持 400 / 跳过拒绝。期间损益结转已支持本年利润科目带辅助核算（由 `GetSyJZCreateData` 带出匹配辅助项，缺失必填辅助项时桥在保存前 409 拒绝）；期间损益 / 自定义转账 / 汇兑损益均支持 `allow_repeat: true` 允许在本期已有结转凭证时再次生成。
- U8 生成的结转凭证：`coutsign` 为 `期间损益` / `自定义转账`（摘要改了也不变），`coutno_id` 是 `GL` 加 13 位（`Ap_CancelNo` 的 `PZ` / `GL` 计数），`idoc=-1`，`coutsysname` 为空（作废、删除按总账手工凭证处理），`ioutyear` 为空、`ioutperiod` 是期间、`doutbilldate` 是凭证日期，`bvouchAddordele=0`，`coutid` / `coutbillsign` 为空。凭证上推不回转账序号，「本期已生成」只能按期间、`coutsign`、摘要认。
- 自定义转账取已记账余额（`GL_accsum` / `GL_accass` 的 `me`），生成前本期凭证应已全部记账。桥经本机 U8 应用服务 `voucher/SaveVoucher` 保存（带 `coutsign`「自定义转账」与 `idoc=-1`），保存后在事务里补齐上面这些标记列再回读。`exclude_existing` 去掉已生成的结转凭证后重算，可与 U8 已生成的凭证逐行比对。
- 期间损益结转（`gl/transfer/pnl`）由 U8 组件生成，桥不再计算、不补标记：U8 新界面 `UFIDA.U8.GL.Ending.UCZZSC.TranserQjsy` 的生成是 `BalanceRule().GetSyJZCreateData(yyyyMM, string[] "损益科目,本年利润科目", isaux, isperson, isinclude)`（FAG 同名 `POST balance/GetSyJZCreateData`），与汇兑损益同一套程序集和登录上下文；转账序号 `ctran_id` 不是生成参数。界面的「收入 / 支出 / 全部」只是过滤表格行，不是生成参数：「全部」加全选生成**一张**凭证，收入、费用都在里面；在界面上先筛「收入」生成、再筛「支出」生成就是两张。桥保持两张（与改用组件之前的响应一致）：按损益科目性质（`bproperty`）把定义对分成收入、支出两组（类别或本年利润科目不同的再分组），每组只传这组的定义对各调一次，某组余额为零时那一组不生成。三个开关是界面的复选框：`isaux` 按科目 + 辅助核算 + 自定义项展开、`isperson` 客商往来科目按业务员、`isinclude` 包含未记账凭证（`cbook` 为空、`iflag` 为空或 2），界面缺省都不勾，桥都传 `false`。
- 取数：不带辅助核算的末级科目取 `GL_accsum`，带辅助核算（含辅助自定义项）的取 **`GL_AccMultiAss`**（不是 `GL_accass`），按 `cendd_c` 定正负。支出类（`bproperty` 为真）贷记损益科目、收入类借记；本年利润按净额汇总，净额在借方时那一行 `inid=0`（排在最前），在贷方时 `inid=2`（排在最后）；实测本年利润科目带辅助核算时（无需改动 `isaux`/`isperson`/`isinclude` 缺省 `false`），U8 按本年利润科目启用的辅助维度从损益行带出匹配辅助项并按辅助项汇总分行（同辅助项的多个损益科目合并为一行本年利润），可直接经 `voucher/SaveVoucher` 保存落库并生成 `cpzchcode`（项目核算时 U8 直接复制损益行的项目大类 `citem_class`，不校验与本年利润科目 `cass_item` 是否一致且可保存落库）；若损益科目不含该辅助维度，U8 仍生成空辅助项的本年利润行，保存时被 `VouchCheck` 拒绝（如「部门核算或个人往来科目的部门不能为空」），桥在保存前（含预演）统一检查各行必填辅助核算并 409 拒绝，避免多张凭证部分保存。借贷都为 0 的行不写。外币取 `me_f` 按汇率折算，数量取 `ne_s`。摘要一律「期间损益结转」。
- 生成的 `VoucherDto`：`coutsign` 期间损益、`idoc=-1`、`coutno_id` 由 `VoucherNumberDao.GetXHNum("PZ","GL")`（`Ap_Proc_CancelNo`，独立连接、自己提交）取，所以只生成不保存（桥的预演）也会消耗一个号；凭证日期是登录日期 `UserData.operDate`（`DateTime`），桥改成请求的 `voucher_date`（缺省月末，月末晚于登录日期且登录日期在期间内时取登录日期）；保存时 `VouchCheck` 拒绝晚于服务器当天（`DateTime.Now`）的凭证日期「日期不能滞后系统日期」；类别、期间、凭证号未设，分录 `inid` 不是 1..n、`_status` 为空。保存前的处理同汇兑损益（`GetVouchDefualtValue` 抄表头、`_status=Insert`、分录重排），保存经 U8FAGHttpPool `voucher/SaveVoucher`：U8 按 `coutsign` 设 `ioutperiod`、按凭证日期设分录的 `doutbilldate`、生成 `cpzchcode`，不用桥补 SQL。实测（测试账套）：生成一张 16 行的凭证，`coutno_id` 是 `GL` 加 13 位；手工编号保存返回 `{"id":"<yyyyMM>-<类别序号>-<凭证号>"}`，回读 `inid` 为 1..n、每行有 `cpzchcode`、`coutsysname` 为空，`Gl_mvcontrol` 无残留，没有现金流量行。
- 生成组件不查结账、不查本期是否已结转（已有未记账的期间损益凭证时再生成会重复）、不把本期未记账凭证当作禁止。`BalanceRule().CheckSyJZ(yyyyMM)` 是界面的确认提示：有损益科目没在期间损益定义里指定本年利润科目时「期间损益结转设置有科目(…)未指定本年利润科目」，1 到本期（含本期）有未记账凭证时「{0}月之前有未记账凭证」，再「是否继续结转?」。桥照样结转（同界面确认继续），提示原话去掉问句后放在成功响应的 `message`。余额全为零时界面提示「所选科目余额为零，没有生成转账凭证」。保存时 `VouchCheck` 照手工凭证查结账、摘要、末级、类别限制等。U8 没有「取消结转」，要重做时作废、删除凭证。

### 汇兑损益结转（只限测试账套）

- U8 新界面「转账生成 → 汇兑损益」（`UFIDA.U8.GL.Ending` 的 `UCZZSC`）的计算可在进程内无界面调用，与记账同一套程序集和登录上下文：`BalanceRule().CheckSyJZ("yyyyMM")` 返回 `{result, msg}`，之前月份有未记账凭证时 `result=false`、`msg` 为「{0}月之前有未记账凭证,是否继续结转?」（U8 界面让用户确认，不是禁止）；`GetHdSyTrialData(yyyyMM, 科目, 按人员)` 是试算表（每个科目：外币余额、本位币余额、调整汇率、重估额、差额）；`GetHdSyJZCreateData(yyyyMM, 科目, 按人员)` 返回凭证 `VoucherDto`：`coutsign` 汇兑损益、`coutno_id` 取 `GL` 计数（自己提交，算一次就消耗一个号）、`idoc=-1`、凭证日期是登录日期 `operDate`（不是月末），类别、期间、凭证号未设，分录的 `inid` 不连续。汇率取本期调整汇率（`exch.itype=3`，按期间）；对方科目是 `code.itrans=5` 的汇兑损益科目，U8 要求唯一、末级、无外币和数量核算。
- U8 客户端保存新凭证前的处理（实测照做即可保存）：`VoucherRule().GetVouchDefualtValue(类别, "yyyy-MM-dd")` 的 `isignseq`、`csign`、`ino_id`、`iperiod`、`iyear`、`dbill_date`、`cbill`、`csigntext` 抄到 DTO 上（`isignseq` 必须有），`id` 置空、`_status="Insert"`，分录 `inid` 重排为 1..n、各行 `_status="Insert"`；不设 `_status` 时 `VoucherRule.Save` 空引用。账套选项 `bProofSndSprt=True`（手工编号）时 `Save` 用调用方给的 `ino_id`，必须是新号；否则 `Save` 自己取号。
- 在 32 位进程里直接调 `VoucherRule.Save` 凭证能写进 `GL_accvouch`，但随后生成凭证线索号 `cpzchcode` 的 `LZW\U8GLAPI.dll` 是 64 位本机 DLL，加载失败（BadImageFormatException），凭证没有线索号。2026 年的凭证都有 `cpzchcode`。
- U8 客户端实际经本机 U8 应用服务保存：Windows 服务 U8FAGHttpPool（自承载 Web API，日志里 `Registered WebApi Url:[http://localhost:11525/u8api/fag]`，端口即登录信息里的 `CsHttp`，AnyCPU 按 64 位运行），`POST voucher/SaveVoucher`，头 `userToken`（登录对象的 `userToken`）和 `isDebug`，正文是 `JsonConvert.SerializeObject(VoucherDto, NullValueHandling.Ignore)`（`<u8Home>\Framework\Newtonsoft.Json.dll`，13.0）。实测 `isDebug=True` 明文 JSON 保存成功，返回 `{"id":"<yyyyMM>-<类别序号>-<凭证号>"}`，凭证带 `cpzchcode`、`coutsign` 汇兑损益、`idoc=-1`；`Gl_mvcontrol` 无残留。`isDebug=False` 要求正文经 `UFSoft.U8.Framework.Login.UI.clsLogin.CompressAndEncryptToBase64` 加密，门户外调用空引用。业务错误的响应正文是 `WebApiException:<消息>`；服务没起来时 404 或连不上；token 失效时「token失效,请重新登录」。
- 保存前 U8 的 `VouchCheck` 拒绝应收、应付受控科目（`code.cother` 为 `AR` / `AP`，选项 `bUseYSKM` / `bUseYFKM` 关闭时）：「不能使用【应收系统】的受控科目」。外币往来科目的汇兑损益在应收应付里做。
- U8 新卡片在附单据数为空时同样存 `idoc=-1`；早期由旧卡片生成的汇兑损益凭证是 `idoc=0`、`bvouchedit=0`。

### 凭证整理（只限测试账套）

- U8 新界面的「凭证整理」背后是 `<u8Home>\LZW` 的 `UFIDA.U8.GL.Rules.VoucherRule().FilingVoucher(年度, 期间, sortType)`（sortType 0 按凭证号、1 按制单日期、2 按审核日期），与记账同一套程序集和登录上下文（桥的 `GlNet`、`GlNetCtx`），可无界面调用，返回 true。它在自己的事务里改号并提交，没有反向操作。
- 实测（测试账套，删掉一张收字凭证造出断号后按凭证号整理）：该类别断号之后的未记账凭证号依次减一，`GL_CashTable` 的现金流量行随凭证改号；应收明细 `Ar_Detail.iGLno_id` 随之更新（U8 的 `sp_UpdatePzNo_Ap`），外部业务号 `coutno_id` 不变；已连续的付、转字凭证不动。
- U8 的组件不写 `Gl_mvcontrol`（调用前后都是空的），也就是不占「填制凭证」的锁；桥在调用前查本期的 `Gl_mvcontrol`，有行就 409 `busy`，并持自己的锁（与记账、结转、结账、新增凭证互斥）。
- 存货核算的凭证号副本 `IA_PZNo` 不随之更新（测试账套 2026 年没有这张表的行，U8 客户端整理同样不更新）。
- 凭证内控（`VariationBillOptions` 里 `BillTypeName='gl_accvouch'` 的 `bStartupLog=1`）开着时 U8 不允许整理凭证号，桥同样拒绝；重号凭证（同类别同号码多张）U8 抛「以下凭证重号，不能进行凭证整理」，桥事先按同一口径查出并列出。

### 总账选项修改（只限测试账套）

- U8 新界面「选项」保存走 `<u8Home>\LZW` 的 `UFIDA.U8.GL.Dal.AccInformationDao`：`GetVoucherControlsParameters()` 取整份选项字典（测试账套 327 项，含总账、辅助核算和年度项，`bcdefineass*` 来自 `AccInformation_Year`），改其中的键，再 `SaveOptions(字典)`。只给部分键时 U8 出错（保存打印参数时找不到键），界面也是整份提交。可无界面调用，自己提交。
- 实测：翻转 `bAllowUnCheckOther` 后 `AccInformation` 里该项随之改变、其他项不变；整份保存时库里存成 `1` / `0` 的布尔值被规整成 `True` / `False`（186 个总账选项里 True / False 写法由 84 个变成 86 个，同 U8 界面保存）。
- 登录上下文的工作站名（`UserData.OrginalHostname`）：账套打开 `bPrnSaveInClient` 时，`SaveOptions` 按它在 `GL_AccInformation_Client` 里给该工作站建一份选项（没有时）并更新按工作站保存的打印项；不设时工作站名为空串。桥设为本机名（只留字母、数字、下划线、连字符），与这台机器上的 U8 客户端相同。
- U8 的组件把值直接拼进 `update AccInformation set cvalue=N'<值>' …`，也不看 `bEnable`：给一个 `bEnable=0` 的项（`bAccBookFitPrint`）照样写进去。所以桥在调用前只收 `bEnable=1` 的项，按 `cType` 校验值（布尔只收 True / False，整数只收 int32，其余限字母、数字、汉字、空格、点、连字符、下划线），不收多币种核算 `IsUseMultiCurrency`（关掉时 U8 改写科目、凭证、总账等表的币种列）。

### 损益结转凭证的识别

- 结转之后损益科目在 `GL_accsum` 上本期借贷相等、`me=0`，利润表要从凭证取发生额并排除结转凭证。
- U8 自动转账生成的期间损益结转凭证 `coutsign = N'期间损益'`（系统写入，摘要改了也不变）；手工做的结转按「凭证里有本年利润科目、其余分录全是损益类科目」识别，损益类看科目档案 `code.cclass`（取值有资产、负债、权益、成本、损益）。这两条合起来与按摘要「期间损益结转」筛出的凭证一致，另外还能排除摘要是结转、却只在两个损益科目之间互转（本年利润分录为 0 被省掉）的凭证。「结转销售成本」「结转制造费用」「汇兑损益」是经营业务，不排除。

### 期初与附件

- 期初记账没有账套选项，标志是 `GL_mend` 的第 0 期（`iperiod=0`）：`bflag`（总账）、`bflag_ST`、`bflag_AR`、`bflag_AP`、`bflag_IA` 等。启用年度的这一行在期初记账后为 1；年结会把下一年第 0 期的总账、存货核算标志置 1，库存和往来不置。模块启用日期在 `AccInformation`（`cSysID` 为模块，`cName` 为 `d<模块>StartDate`，值是 `yyyy-MM-dd` 字符串）。
- 库存期初是单据类型 34：`rdrecord34` / `rdrecords34`（卡片 `0319`，`KCQC`），`bIsSTQc=1`，日期是启用日前一天。采购入库单 `bpufirst=1`（采购期初入库）、发货单 `bFirst=1`（销售期初发货）都不是库存期初。
- 应收应付期初是 `Ap_Vouch` 上 `bStartFlag=1` 的应收单 / 应付单，只有表头（`Ap_Vouchs` 没有行），金额在表头 `iAmount`，`bd_c` 1 借 0 贷，审核后写 `Ar_Detail` / `Ap_Detail`，不生成凭证。
- 总账期初余额是 `GL_accsum` / `GL_accass` 在期初期间（启用年度为启用月份，之后各年为 1 月）的 `mb`，方向看 `cbegind_c`；没有第 0 期的行。年中启用时启用前各期是 `md=mc=0` 的空壳。期初试算只加末级科目。
- 凭证电子附件在 `GL_AccAttachs`（`Inid`、`Iperiod`、`isignseq`、`ino_id`、`iyear`、`CClientFileName`、`CServerFileName`、`SubmitTime`、`csource`；触发器补 `iyear`），文件在 U8 文件服务器。`GL_accvouch.idoc` 只是附单据数。
- 单据卡片的附件在通用表 `VoucherAccessories`（`VoucherTypeID`、`VoucherID`、`FileID`、`FileName`、`Memo`、`FileContent`），按 `VoucherTypeID='<卡片号>' and VoucherID='<主键>'` 读写；主键列看 `vouchers.VchTblPrimarykeyNames`（应收应付单是 `cLink`，不是 `Auto_ID`）。

## 11. 基础档案

- `U8SrvTrans.IClsCommon.Transact(xml, login)`，by-ref `{1}`，应答 `<ufinterface roottag="return"><item … succeed="0" dsc="ok" u8key="…"/></ufinterface>`。它自己提交。
- 信封 `<ufinterface roottag='根' proc='add|diffedit|delete' …>`。根标签：`customer`、`vendor`、`inventory`、`department`、`v_aa_hr_hi_person`（人员）、`warehouse`、`customerclass`、`vendorclass`、`inventoryclass`。存货还要 `<body><entry><invcode>编码</invcode></entry></body>`。
- 字段名是 EAI 标签，标签到列的对照在 U8 安装目录的 `EAI\XML\RsXml\<文件>.xml`。桥只读这些文件并缓存。
- 修改用 `proc='diffedit'`，但要发整条记录：当前行所有有对应列、非空、可写的标签打底，再覆盖调用方字段。U8 在 diffedit 时也按档案设置检查全部必输项，只发改动的标签会被拒绝。
- 新增缺省：客户管理类型、供应商至少一种属性（采购/委外/服务）、人员证件类型 `rIDType=0`。人员删除也要带当前的 `rIDType`。
- 读取和列表直接查表：人员合并 `hr_hi_person` 和 `Person`，存货合并 `Inventory` 和 `Inventory_Sub`。
- 存货 EAI 的字段不止 `inventoryxmlrs.xml` 列的那些：`EAI\XML\RsXml\inventoryxmlrs.xml` 的表头只有 `Inventory_Sub` 的 14 列（`fbuyexcess`、`isurenesstype`、`idatetype`、`idatesum`、`idynamicsurenesstype`、`ibestrowsum`、`ipercentumsum`、`bPUQuota`、`bInvROHS`、`fPrjMatLimit`、`bPrjMat`、`bInvAsset`、`bSrvProduct`、`iAcceptDelayDays`），U8 随带的导入样式表 `EAI\XML\StyleSheet\Inventory.xsl`（Excel 导入转 EAI 报文）的表头标签更全，还有 `Inventory_Sub` 的批次、质量、定价自由项、标准成本等约 77 列（其中 13 列实测不写，见下）（标签是列名的小写；样式表里个别驼峰的 `iSupplyPeriodType`、`iAvailabilityDate`、`iTimeBucketId`、`iPlanCheckDay`、`iMaterialsCycle`、`bSCkeyProjections` 原样发送时实测不写入，U8 的存货服务按小写列名取值，桥一律按小写发送），导入走同一个存货 EAI 对象，所以这些标签 U8 认。`Inventory_Sub` 另有 21 列（不含键 `cInvSubCode`）样式表里没有（桥作为只读列返回，`bCheckSubitemCost`、`bConsiderFreeStock`、`bCoupon`、`bFeatureMatch`、`bImport`、`bIsAttachFile`、`bMaintenance`、`bProcessMaterial`、`bProcessProduct`、`bProduceByFeatureAllocate`、`bStoreCard`、`bSuitRetail`、`bX64`、`cInvAppDocNo`、`fMaterialCost`、`fProcessCost`、`fRoundFactor`、`iCalcStartingPoint`、`iMaintenanceCycle`、`iMaintenanceCycleUnit`、`iNearRejectDays`），EAI 不写；样式表里的建档时间 `dinvcreatedatetime` 由 U8 写，桥同样只读返回。U8 的存货 EAI 对不认的标签、被别的列压住的值不报错也不写（实测）：存货未启用批次管理时 `bBatchCreate` 和批次属性 `bBatchProperty1`–`10` 不写，未启用保质期管理时 `iExpiratDateCalcu` 不写；样式表里的 `iPlanCheckDay`、`iMaterialsCycle`、`iTimeBucketId`、`bSCkeyProjections`、`iRequireTrackStyle` 和八个标准成本列（`fCurL*` / `fNextL*`）无论如何都不写，桥把它们列为只读。所以桥写后逐列回读核对（`u8_fields_ignored`）。表体 `<body><entry>` 是 `bas_part`（按自由项组合分行的物料）：`safeqty`、`minqty`、`mulqty`、`fixqty`、`cbasengineerfigno`、`fbasmaxsupply` 加 `free1`–`free10`；样本账套里这些列全空，桥只发 `invcode`。
- 已被单据使用的档案 U8 自己拒绝删除（「…已经在…中使用！不可删除！」）。
- EAI 的路由：`EAI\XML\Operation\Dir.xml` 里 `in="y"` 的根标签可导入，`Distribute.xml` 给出分发目标；下面各类档案注明目标。U8 自己的分发器 `U8Distribute` 对分发目标一律晚绑定 `Transact`。

### 货位、计量单位、自定义项、客户存货对照

- 货位（根标签 `position`，`PositionXmlRs.xml`）、计量单位（`unit`，`UnitXmlRs.xml`）、自定义项档案（`define`，`DefineXmlRs.xml`，表 `UserDefine`）、客户存货对照（`cusinvcontrapose`，`CusInvContraposeXmlRs.xml`）都分发到 `U8SrvTrans.IclsCommon`。`UserdefXmlRs.xml`（根 `userdef`）是自定义项设置，不是档案值。
- 发运方式（`shippingchoice`）、付款条件（`paycondition`）、单据类型与收发类别对照（`vouchrdcontrapose`）、仓库存货对照（`whinvcontrapose`）、存货货位对照（`invposcontrapose`）在 `Distribute.xml` 里都指向 `U8SrvTrans.IclsCommon`。三张对照表没有 `code` 标签，编码按各自的标签发。测试账套实测：
  - 发运方式增、改、删可用，根标签是 `shippingchoice`（`ShippingChoiceXmlRs.xml` 写的 `code` 不用）。
  - 付款条件增、改、删可用。`cPayName` 由 U8 按信用天数和优惠条件生成（如 `2/10,n/30`、`n/30`），传入的 `name` 被忽略，所以不开放。
  - 单据类型与收发类别对照增、删可用；单据业务类型取字典视图 `VouchTypeDic`（`VouchTypeDic_Lang`）的 `cVBTID`，不在字典里回「工业账套不存在[单据业务类型]！」。U8 自己核对收发类别是末级且方向相符（「收类别不存在！」「发类别不存在！」「收类别和发类别不可同时为空！」）。`diffedit` 回「系统忙，稍后再试！」，不开放修改。删除按行 GUID `cVRGUID`。
  - 存货货位对照增、删可用；不给 `iprior` 回「autoid节点不存在！」，所以新增必填；优先顺序重复回「优先顺序不唯一！」，非末级货位回「货位编码不存在或该存货不是末级存货！或者用户没有录入权限」。`diffedit` 回「该修改的记录可能被删除！」，不开放修改。删除按 `AutoID`，只删指定的一行。
  - 仓库存货对照新增不可用：只给编码和数量回「无效的过程调用或参数」，给全部字段回「未设置对象变量或 With block 变量」，只读。
- 自定义项档案和客户存货对照没有 `code` 标签，编码由 `id` + `value`、`ccuscode` + `cinvcode` 给出，桥按这两个标签发。U8 不支持修改这两类（`edit` 回「自定义项档案不提供修改功能！」「对照表不提供修改功能！」，`diffedit` 回「该修改的记录可能被删除！」「系统忙，稍后再试！」），桥的新增走 EAI，修改走受控 SQL：`UserDefine`（主键 `cID`、`cValue`）只改 `cAlias`（nvarchar 20）、`cBarCode`（nvarchar 30），`CusInvContrapose`（主键是行 GUID `cCIGUID`）改 `cCusInvCode`、`cCusInvName`、检验列（`iTestStyle`、`iDTMethod`、`fDTRate`、`fDTNum`、`cDTUnit`、`iDTStyle`、`iDTLevel`、`cDTAQL`、`bOutInvDT`、`cRuleCode`），`pubufts` 由库推进；不改编码两段。对照表唯一索引是（`cCusCode`、`cInvCode`、`cCusInvCode`），而 API 的编码只有（客户、存货）两段：每一对只能管一条，已有多条的在 U8 客户端维护（`limitations.md`「基础档案」）。自定义项档案的删除走 EAI；对照表的 EAI `delete` 只看 `ccuscode`、`cinvcode`，同一对的两条（`cCusInvCode` 不同）一次全部删掉（已实测），所以删除走受控 SQL：带锁数出恰好一行才删，多条 409。表上没有触发器，也没有别的表外键引用它。
- 供应商存货对照（根标签 `venandinv`，`VenAndInvXmlRs.xml`，表 `VenAndInv`，唯一键 `CVenCode`、`cInvCode`、`iSuppProperty`）：新增必须带 `isuppproperty`，缺了回「可能查询条件出错！」。取值 1 采购、2 委外、3 进口（4 回「供应类型不存在！」），分别要求供应商是货物、委外、国外供应商，不符回「对于…供应商，[供应类型]只能选择…供货！」。`edit` 回「对照表不提供修改功能！」，`diffedit` 回「该修改的记录可能被删除！」，所以修改走受控 SQL。`delete` 不看 `isuppproperty`，把同一供应商、存货的各供应类型全部删掉，所以删除也走受控 SQL：按（`CVenCode`、`cInvCode`、`iSuppProperty`）删一行。表上没有触发器，也没有别的表外键引用它。
- 货位编码方案在 `GradeDef_Base` 的 `positionclass`，级次 `grade`（`iPosGrade`）、末级 `end_flag`（`bPosEnd`）；新增下级货位后 U8 把上级 `bPosEnd` 改成 0，删掉下级后改回 1。计量单位组 `ComputationGroup.iGroupType`：0 无换算（每个单位 `bMainUnit=1`、`iChangRate` 为空，`iNumber` 从 0 递增），1 固定换算（主计量单位换算率 1、`iNumber` 为空，辅计量单位 `iNumber` 从 1 递增）。自定义项设置在 `UserDef_Base`（视图 `UserDef` 按语言过滤），`bArchive=1` 才有档案值；使用长度按字符计（`cValue` 是 nvarchar）。
- 未验证：计量单位的主计量单位标志、序号是否由 EAI 自己补（桥先补）；U8 是否允许改已被存货使用的计量单位的换算率（桥先拒绝）。
- 功能 id：自定义项 `AS025A` / `AS025` / `AS025D`，客户存货对照 `AS1204A` / `AS1204E` / `AS1204D`，计量单位 `AS032M`；货位「货位档案查询」`AS030Q`、「货位档案编辑」`AS030`（读取收两者之一，写入查 `AS030`）；本单位开户银行同理 `AS013Q` / `AS013`。

### 计量单位组、结算方式、收发类别等

- 计量单位组（`unitgroup`）、结算方式（`balancetype`）、收发类别（`receivesendtype`）、采购类型（`purchasetype`）、销售类型（`saletype`）、地区分类（`districtclass`）、银行档案（`aa_bank`）都分发到 `U8SrvTrans.IclsCommon`，定位标签只有 `code`，桥发 `diffedit`，增、改、删已在测试账套实测。
- 编码方案（`GradeDef_Base`，`iYear=0`）：结算方式 `settlestyle`（`code_rank` → `iSSGrade`，`end_rank_flag` → `bSSEnd`）、收发类别 `rd_style`（`sort` → `iRdGrade`，`end_flag` → `bRdEnd`）、地区分类 `districtclass`（`sort` → `iDCGrade`，`endflag` → `bDCEnd`）。收发标志 `rsflag` → `bRdFlag`（1 收、0 发）。
- 非空列 `SettleStyle.bSSFlag`、`iSSBillType`，`PurchaseType.bDefault`、`bPFDefault`，`SaleType.bDefault`，`ComputationGroup.iGroupType` 由桥给缺省值（`bPTMPS_MRP`、`bSTMPS_MRP`、`bDefaultGroup`、`AA_Bank.bImport` 不在 RsXml 里，交给 U8）。
- 只能有一个无换算组，再建 U8 回「计量单位分组最多只能有一个无换算单位组！」，桥调用前查、409。档案设置把入库 / 出库类别设为必输时，采购类型、销售类型缺 `rstype_code` 时 U8 回「入库类别不可为空！」「出库类别不可为空！」，原文带回（加「（U8 档案设置为必输）」）。

### 币种、凭证类别、会计科目、汇率

- 币种（`currency`）分发到 `U8PzInsert.icurrency`，凭证类别（`dsign`）分发到 `U8PzInsert.IDsign`。只调 `Transact(xml, login)`（by-ref `{1}`），不设 `ToEAICon`（这两个类没有该成员，报 `DISP_E_UNKNOWNNAME`）；按 `GL` 登录新增成功。`diffedit`、`delete` 回「暂不提供此项功能」，所以桥（`ArcGl`）只经 EAI 新增，修改、删除走受控 SQL（`ArcCurrencySql`、`ArcSignSql`）。
- 币种：`code` → `cexch_code`（币种符号），`name` → `cexch_name`，`id` → 自动编号 `i_id`；`iotherused` -1 本位币，非 0 表示已被其他系统使用；`caltype` → `bcal` 折算方式（1 乘、0 除），`precision` → `idec` 汇率小数位。
- 单据的 `VT_ID` / `iVTid`：本文写的模板号（27、63、65、67、85、87、89、8163、8169 等）是出厂值，桥新增、生单写卡片的缺省模板 `vouchers.DEF_ID`，没有时才用出厂值（`MetaFieldsVt.Stamp`）；普通采购发票固定 8165。
- 凭证类别：`type` → `csign`（最长 2）、`type_name` → `ctext`（唯一）、`order_code` → `isignseq`（改排序号要同时改凭证表和收付款结算表）、`other_use_flag` → `iotherused`；另有 `itype`（限制类型）、`cOtherName`、`iAdjustFlag`，限制科目在 `dsigns`。`csign` 还被 `GL_VouchDraft`、`GL_bfreq`、`GL_bautotran`、`GL_CashTable`、`Ap_Detail`、`Ar_Detail`、`fa_ZWVouchers` 等引用。
- 会计科目（`code`，分发到 `U8PzInsert.ICode`）：`type` → `cclass`、`grade` → `igrade`、`prop` → `bproperty`、`end_item_flag` → `bend`、`ctrled_acc` → `cother`。科目表和编码方案都按年度（`GradeDef_Base` 的 `KEYWORD='code'` 每年一行，不是 `AccInformation` 的 `AA.cGradeLevel`）。给末级科目加下级时 U8 把上级改成非末级并把余额挪到下级。`ICode.Transact` 新增报「未设置对象变量或 With block 变量」，报文也没有年度，科目只读。
- 功能权限：外币设置 Add / Delete 是 `AS028M`；凭证类别 Add / Modify / Delete 都是 `AS026`；会计科目没有表单按钮。
- 汇率（`exch`）：U8 客户端外币设置 `USWBSET.DLL`（`clsWbSet.ShowForm`）为界面组件，无独立业务组件；U8 的 EAI 分发器 `U8Distribute.iDistribute` 须单独许可（本项目不使用）。`exch.i_id` 为自增列、表上无触发器，固定与调整汇率（`itype` 2 / 3）的 `cdate` 存期间号文本（如 `'10'`），浮动汇率（`itype` 1）存自然日期。桥（`ArcExchWrite`、`ArcExchSql`）的新增、修改、删除均在同一事务内走受控 SQL：先以 `HOLDLOCK` 锁币种与总账期间结账标志，再以 `UPDLOCK, HOLDLOCK` 锁 `exch` 校验重复与写入，事务内复查不一致回滚返回 500，提交后新连接回读不一致返回 504，预演 `rollback`。
- 行业（`TradeClass`）、客户收货地址（`CusDeliverAdd`）没有 EAI 根标签，只读。

### 银行账户、联系人

- 表：`CustomerBank` / `VendorBank`（主键（客户或供应商编码, `cAccountNum`），`bDefault` 非空；`cBank` 所属银行编码、`cBranch` 开户银行名称）；`Crm_Contact` / `Ven_Contact`（主键 `OID`；`Crm_Contact.cContactCode` 全表唯一，`Ven_Contact` 没有唯一索引）。客户档案 RsXml 的 `bank_open`、`bank_acc_number`、`contact` 只对应 `Customer` 上的列。
- 银行账户：EAI `diffedit` 附账户子节点时 U8 按整条客户档案校验（如「所属行业是默认值，不可为空！」），供应商回读不符，所以桥走受控 SQL，规则同 U8 档案服务：设默认账户时 `update CustomerBank set bDefault=0 where cCusCode=… and cAccountNum<>…`，再 `update Customer set cCusBank=…, cCusAccount=…, cCusBankCode=…`（取 `cBranch`、`cBank`）；`cBank` 要在 `AA_Bank` 里，账号不能为空、同一客户不重复。
- 联系人 EAI：`customerlinker` 分发到 `U8CRMEAINew.clsCRMEAI`，`vendorcontact` 分发到 `VencontactSrvEAI.clsCRMEAI`（`proc` 为 `add`、`edit`、`Delete`）。标签：`code` → `cContactCode`、`name` → `cContactName`、`of_customer` / `of_vendor`、`title` → `cAppellation`、`sex` → `bcSexID`、`position` → `bcDutyID`、`marriage` → `bcMarriageID`、`favorite` → `bcTasteID`、`be_main_linker` → `bMajor`、`self_define1`… → `cConDefine1`…。性别、婚姻在报文里是文字，表里存 `Crm_BaseCode_Base.ID`（男 / 女 / 不详 6 / 7 / 8；已婚 / 未婚 / 不详 / 离异 9 / 10 / 11 / 250）。`Ven_Contact.bcDutyID`、`bcTasteID` 是整数列，`Crm_Contact` 是文字列。
- 客户联系人按 `Transact(xml, login)`（by-ref `{1}`）可用：`add` 不用报文里的编码，U8 自己编号；`edit` 未送的列保留。`Customer.cCusContactCode`、`Customer_ContraRef.cCusContactCode`、`Vendor.cVenContactCode` 是 `uniqueidentifier`，存联系人 `OID`（要经 `Crm_Contact` 按 `OID` 连）；销售订单、发货单、销售发票、报价单的 `ccuspersoncode`、销售支出单的 `ccontactcode` 是联系人编码。删除时 U8 是否另查 CRM 引用未验证，U8 拒绝时 409 带原文。
- 供应商联系人（`Ven_Contact`）：U8 客户端 `VenContactDLL.IClsCommon` 及门户服务端 `VendorContactServer` 均独立建连（不加入桥的事务），U8 的 EAI 分发器 `U8Distribute.iDistribute` 须单独许可（本项目不使用）；表上无触发器。桥（`ArcVenContact`、`ArcVenContactSql`）的新增、修改、删除均在同一事务内走受控 SQL（预演 `rollback`）：新增时在 `UPDLOCK, HOLDLOCK` 下按供应商编码加 8 位流水号取最大加 1，生成 36 位大写无花括号 GUID 作为 `OID`，写 `cCreator` / `dCreateDate`。U8 客户端在供应商没有有效主要联系人时另写 `Vendor.cVenContactCode` 与 `cVenPerson`；桥不写：`cVenPerson` 是采购单据的默认业务员，且写入后该联系人不能删除。
- 功能权限：供应商联系人 Add / Modify / Del / Filter 是 `AS020305` / `AS020301` / `AS020306` / `AS020302`；客户联系人「客户联系人管理」查询 `CS020202`（读取另收 `AS011Q` / `AS011`）、增加 `CS020204`、编辑 `CS020201`、删除 `CS020205`；客户银行账户没有自己的表单按钮。

### 客户专管业务员

- 路由 `archives/customer_person`（`ArcPerson`）只改 `Customer.cCusPPerson`；当前专管业务员的 `Person.cDepCode` 与客户分管部门 `cCusDepart` 一致、或分管部门为空时，一并改成目标业务员的部门（新部门非空）。已经不一致则只改专管业务员。当前值已是目标时提交、不 `UPDATE`。
- 新部门还须在 `Department` 中、末级（`bDepEnd=1`）且未停用（`dDepEndDate` 为空或晚于登录日期），否则不改 `cCusDepart`，响应 `dept_note`（「分管部门不存在 / 不是末级 / 已停用：编码」），`dept_after` 等于 `dept_before`。
- `cCusDepart` 实际改动时，同一事务同步 `Customer_Auth`：`Account_ID` 为客户编码且 `Privilege_Type=0` 的部门维度行把 `Privilege_ID` 写成新部门；没有则 `INSERT (Account_ID, Privilege_ID, Privilege_Type)`。`autoId` 是 IDENTITY，插入不写该列。回读核对 `Privilege_ID`。其它 `Privilege_Type` 的行不动。
- 不走客户 EAI：`diffedit` 即使只带编码和业务员也会清银行账号、改最近收款日、补助记码，并拒无所属行业的客户。
- `Customer` 行版本列是 `pubufts`（`ArcKind.Flat`）。输出 `CONVERT(varchar(20), CONVERT(bigint, pubufts))`，比较 `pubufts=CONVERT(binary(8), CONVERT(bigint, ?))`。一个事务里 `SELECT … FROM Customer WITH (UPDLOCK, ROWLOCK)`，写后再读：专管业务员和分管部门对上才提交；`pubufts` 没变 409「客户 … 已被他人修改」，变了但对不上 504。不看 `@@ROWCOUNT`。
- 目标业务员必须在 `Person`（`cPersonCode`）。停用日期 `Person.dPInValidDate`：空日期跳过；已填且 `<=` 登录日期 409「业务员已停用：编码」。不存在 409「业务员不存在：编码」。
- 修改人 `cModifyPerson` 写操作员姓名（登录对象 `cUserName`），姓名为空时退回操作员编码。U8 客户卡片这一列存操作员姓名。修改日期 `dModifyDate=CONVERT(datetime, CONVERT(date, ?, 23))`。
- 可选 `expect`：空串表示当前为空；省略或 JSON `null` 不校验；不符 409「当前专管业务员是…」，错误体 `detail.current.person` 是当前编码（空为空串）。预演是 `validate`：闸门和校验之后停，响应 `{ok, dry_run, mode, code, before, dept_before, dept_note}`，回滚已开的事务。
- 功能权限客户档案编辑 `AS011`；记录级客户权限同档案读取。锁键 `arc:customer:<编码>`、`arc:write`。写入分类 `(archives, customer_person)`，放行 `archives/update` 不连带放行。命令行 `arc-customer-person`。

### 客户字段、收货地址

- 路由 `archives/customer_fields`、`archives/customer_address` 走受控 SQL，不走客户 EAI。原因同 `customer_person`：客户 `diffedit` 即使只带编码和一个字段，也会清空开户银行与银行账号、改写最后收款日期、补助记码，并拒绝未填所属行业的客户；而 U8 没有收货地址（`CusDeliverAdd`）的任何组件，EAI 里也没有对应报文。
- `customer_fields` 只更新请求里列出的列（键 → 列见 [客户字段](ref/archives/partners.md#customer-fields)），空值一律写 `NULL`（这些文本列在库里清空后存 `NULL`，不存空串）：
  - 名称 `cCusName`、简称 `cCusAbbName`：简称在 `Customer` 上有唯一索引（不分大小写），改简称前预查、并发撞索引（2627 / 2601）同样 409 `abbrname_taken`；名称唯一与否取账套参数 `AccInformation`（`cSysID='AA'`、`cID='79'`、`cName='RptCusName'`、`cValue='1'`，对应 U8 的 `CheckCusNameMul`），开启时重名 409 `name_taken`，否则不查。名称、税号在库里不唯一时不查重；`Customer` 上没有触发器，单据上的客户名称是开单时的副本，改档案不回写，助记码 `cCusMnemCode` 只在 U8 新增时生成，改名不重算。
  - 引用档案的列（地区、客户分类、所属行业、银行、付款条件、结算方式、发运方式、发货仓库、币种、协议）按 U8 `CustomerSvcFacade` 的 `CheckRef` 校验：编码在档案里不分大小写，写入档案里存的写法；地区、客户分类、所属行业要求末级（`bDCEnd`、`bCCEnd`、`bTradeCEnd`）；协议档案 `AA_Agreement` 不分销售 / 采购，侧别由协议用途 `iLZYJ` 区分：销售默认协议 `cCusSAProtocol` 在销售模块已启用时取 0 或 1、否则取 1，`cCusExProtocol` 取 2 或 3，`cCusOtherProtocol` 取 5，`cCusCMProtocol` 取 5、6、8、9，`cCusImAgentProtocol` 取 12；停用靠 `dEDate`（非空且 `<=` 登录日期即停用，口径同业务员的 `dPInValidDate`）。请求值已等于当前值时不查档案，旧数据原样保留。
  - 所属行业：写 `cCusTradeCCode` 必须同时写行业名称 `cTrade`（取 `TradeClass.cTradeCName`），U8 的 `CheckRef` 同样成对写；EAI 修改客户拒收没有所属行业的客户，正是因为这一对为空。
  - 总公司 `cCusHeadCode`：留空即客户自己（库里总有值，多数是自己）；开票单位 `cInvoiceCompany` 既不是本客户也不是新总公司时，U8 的 `CheckNull` 会把它改回客户自己，桥不替调用方改，直接 409 `head_corp_invoice_company`。
  - 对应供应商 `cRelVendor`：一个供应商只能对应一个客户（`CheckExist`）；供应商档案上有反向关联 `Vendor.cRelCustomer`，库里两边总是成对，所以改 `cRelVendor` 时同一事务里先把本客户原来关联的供应商置空、再指向新的。
  - 自定义项 `cCusDefine1`…`16`：列类型 1–3 `nvarchar(20)`、4–6 `nvarchar(60)`、7–10 `nvarchar(120)`、11–12 `int`、13–14 `float`、15–16 `datetime`；含义和档案约束取账套的 `UserDef_Base`（`cClass=客户`，`cDicDbName`=列名），次序同 U8 `CheckComUserDef`：`bInput=1` 必输不能清空 → `iLength`（`bFixLength=1` 时定长）、`iMaxLen`、`iDecimalDigits` → `bCheckVal=1`（合法性检查）的值必须在自定义项档案 `UserDefine`（`cID` 同 `UserDef_Base.cID`）里，`iDataSource=1` 或 `cRelArchive` 非空的取自其他档案（桥不处理）；`bCheckVal=0` 的任意值都放行。`bArchive`（自动建档）只对 U8 界面录入生效，路由不往 `UserDefine` 里加值。
  - 日期：`dEndDate` 不得早于发展日期 `dCusDevDate`，发展日期为空时不得早于 `dCusCreateDatetime` 的日期。
  - 信用控制、状态与出口列（`credit_*`、`active`、`price_grade`、`limit_sale`、出口各键，口径取 U8 `CustomerSvcFacade` 的 `CheckValid`、`CheckRef`，字段意义不由桥假设）：信用额度 `iCusCreLine` 不小于 0；信用天数 `iCusCreDate` 必须是不小于 0 的整数（U8 在为空时存 0，所以本路由不允许清空）；信用等级 `cCusCreGrade` 列宽 6 个字符；`bCredit`、`bCreditByHead`、`bCreditDate`、`bCusState`、`bLimitSale` 是 NOT NULL 的 `bit`。信用单位 `cCusCreditCompany` 留空即客户自己（U8 保存时同样把空值换成客户自己的编码），不是自己时必须是 `Customer` 里已有的客户（`CheckRef`，不看停用日期）。价格等级 `iCostGrade` 是 `smallint`，库里 −1 表示无（客户卡片的价格档来自 `sa_pricedef`，U8 对该列不做引用检查，桥只收 −1 到 32767 的整数）。国家 `cCusCountryCode`、港口 `cCusPortCode` 引用出口档案 `EX_Nation.cNationCode`、`EX_Port.cPortCode`（`CheckRef` 只查存在，不查末级，也不查港口属于哪个国家）。佣金率 `fCommisionRate`、保险费率 `fInsueRate` 与税率同口径，大于等于 0、小于 100（`CheckRate`）。`bHomeBranch` 为 0 时 U8 保存会把分公司地址、电话清空；桥不替调用方清，请求会造成「非国内分公司却有地址或电话」的新状态时 409 `home_branch_off`，库里已有的组合原样保留；分公司联系人 `cBranchPerson` U8 不清，也不受这条限制。
  - 证照、GSP 与主要供应商列（测试账套实测）：`cPrimaryVen` 引用 `Vendor.cVenCode`（独立于 `cRelVendor`，不改 `Vendor.cRelCustomer`）；`bLicenceDate`/`dLicenceSDate`/`dLicenceEDate`/`iLicenceADays`、`bBusinessDate`/`dBusinessSDate`/`dBusinessEDate`/`iBusinessADays`、`cCusGSPAuthNo`/`dCusGSPSDate`/`dCusGSPEDate`/`iCusGSPADays` 等均可写入，起止日期倒置时 U8 EAI 拒绝「营业执照起始日期不可大于营业执照到期日期！」，桥按同口径校验。可修订项 `bShop` / `bOnGPinStore` 实测选中 `bShop=1` 缺门店配套字段时 U8 EAI 拒绝「当{0}被选中时，{1}不可为空！」，继续不开放。
  - 不进本路由的列：U8 维护的统计列（`iARMoney`、`dLRDate` 等，EAI 修改会改写）、助记码、开票单位（`sa_invoicecustomers` 与 `cInvoiceCompany` 走开票单位路由）、`cCusDepart` 与专管业务员（`customer_person`）、可修订项 `bShop` / `bOnGPinStore`。
  - 客户档案读取不按字段权限遮蔽（`AA_ColumnAuth` 没有客户档案的对象），409 `detail.current` 与 `archives/get` 返回的数据相同。
  - 同一事务内 `SELECT … WITH (UPDLOCK, ROWLOCK)` 读出请求的列、校验要用的列和 `pubufts`，`expect` 逐项核对（空串表示当前为空或 `NULL`；不符 409 `state_mismatch`，`detail.current` 给请求 `fields` 各键的当前值），`UPDATE … WHERE cCusCode=? AND pubufts=<读到的值>`；修改人、修改日期的写法同 `customer_person`；`pubufts` 变了 409，写后回读对不上 504。请求值已等于当前值时提交、不 `UPDATE`，响应 `changed:false`。
- `CusDeliverAdd`：`id` 自增，`cCusCode`、`cAddCode`（每个客户内唯一）、`cDeliverAdd`（地址名称，可为 NULL）、`cDeliverUnit`（收货单位，可为 NULL）、`cLinkPerson`、`bDefault`（NOT NULL）、`cEnglishAdd*`、`cCusAddressGUID`。**没有行版本**，所以 `customer_address` 的 `expect` 必填：它是唯一的并发判据（比较前 NULL 当空串）；事务内先 `UPDLOCK, ROWLOCK` 锁住该客户的全部地址行，再核对、改写、回读。
- `default:true` 把本行 `bDefault` 置 1、同客户其它行置 0，同一事务。不改客户档案的修改人和修改日期（U8 界面改地址也不改）。
- 改地址编码的引用规则：旧编码出现在单据里时，改编码会让单据上的地址编码悬空，所以桥拒绝（409 `address_in_use`）。检查范围不写死表名，运行时从 `INFORMATION_SCHEMA.COLUMNS` 找所有带 `cAddCode` 列（不分大小写）的基表，`CusDeliverAdd` 自己除外；表有客户列（`cCusCode`，不分大小写）时按「客户 + 旧编码」查，没有时只按旧编码查（保守，宁可多拒）。标准 U8 里带这一列的表包括：`DispatchList`、`SO_SOMain`、`SaleBillVouch`、`rdrecord32`、`RdRecord09`（均另有 `…History`）、`SA_QuoMain`、`SA_ReturnsApplyMain`、`SA_SettleVouch`、`Customer`、`Customer_ContraRef`、`AA_ApplyCustomers`、`AA_ApplyCustomersDeliverAdd`。表名、列名只取自 `INFORMATION_SCHEMA`，加方括号引用，值走参数。新编码已被同一客户的另一行占用时 409 `address_code_taken`。
- 功能权限客户档案编辑 `AS011`；记录级客户权限同档案读取。锁键 `arc:customer:<编码>`、`arc:write`。写入分类 `(archives, customer_fields)`、`(archives, customer_address)`，放行 `archives/update` 不连带放行。命令行 `arc-customer-fields`、`arc-customer-address`。
- 新增与删除：`archives/customer_address_add` 往 `CusDeliverAdd` `INSERT` 一行，只写 `cAddCode`、`cDeliverAdd`、`cDeliverUnit`、`bDefault`，行 GUID `cCusAddressGUID` 一律写 `NEWID()`，`id` 自增，`cEnglishAdd*`、`cLinkPerson` 等其余列留 NULL；`default:true` 时同一事务把同客户其它行 `bDefault` 清 0。表上没有「同客户地址编码唯一」「地址名称唯一」的约束，编码不重复是桥在行锁内检查的（同编码且名称、收货单位、默认标志都相同视为重放，`changed:false`，否则 409 `address_code_taken`）；同客户另一行已用同样的名称时 409 `address_name_taken`，是桥自己的约定，免得出现分不清的重名地址。
- `archives/customer_address_delete` 删一行，`expect`（名称、收货单位、默认标志，NULL 按空串）是唯一的并发判据；删之前做和改编码相同的引用检查（任何带 `cAddCode` 列的表引用了该客户的这个编码就 409 `address_in_use`），默认地址且客户还有其它地址时 409 `address_is_default`（先把默认移走），只剩一行时可以删。两条路由都不改客户档案的修改人和修改日期，写入分类 `(archives, customer_address_add)`、`(archives, customer_address_delete)`，锁键与权限同 `customer_address`；新增写错了用删除回滚。

### 人员设置 / 取消业务员

- 路由 `archives/person_salesperson` 走现有人员档案的 EAI 修改：`roottag=v_aa_hr_hi_person`、`proc=diffedit`（`ArcWrite`），只带 `bpsnperson`（`1` / `0`），设为业务员时另带 `cdepcode`、`dpvaliddate`；其余字段是人员当前行的值（同 `archives/update` 的人员修改）。U8 的人员由两张表组成：`hr_hi_person`（人事，`bPsnPerson` 是否业务员）和 `Person`（业务员档案，`cDepCode` 业务部门、`dPValidDate` / `dPInValidDate` 有效期），视图 `V_AA_Hr_hi_Person` 把它们连起来。
- 实测（测试账套，人员 `bPsnPerson` 1 → 0 → 1）：1 → 0 时 `hr_hi_person.bPsnPerson` 置 0，`Person` 行被**删除**；人员已在总账辅助核算中使用时 U8 拒绝，返回「此业务员已经在总账(辅助总账)中使用！不可删除！」，桥 409 `u8_rejected` 原样带回。0 → 1 时必须有业务部门，缺少时 U8 返回「业务员业务或费用部门不可为空！」；带了 `cdepcode` 就重建 `Person` 行，不带 `dpvaliddate` 时 `dPValidDate` 取登录日期。不改系统库（UFSystem）。
- 桥在调用 U8 之前自己查：人员存在（404）、当前标志位已是请求值（`changed:false`，不调 U8）、设为业务员时的部门存在且是末级（`Department.bDepEnd=1`）。部门缺省取 `hr_hi_person.cDept_num`；人事部门和业务部门可以不同，这时调用方要给 `dept`。U8 自己提交，所以先校验完再调用，之后在新连接上回读 `bPsnPerson` 和 `Person` 行是否存在（设为业务员时 `Person.cDepCode` 也核对），不符 504 `outcome_unknown`。
- 功能权限「设置业务员」`AS020T`（人员档案菜单的按钮；「人员档案编辑」`AS020`、查询 `AS020Q` 不连带）；人员和业务部门按记录级数据权限。写入分类 `(archives, person_salesperson)`，放行 `archives/update` 不连带放行；不是客户路由，不进只读例外。锁键 `arc:person:<编码>`、`arc:write`。
- 「取消已在总账辅助核算中使用的人员」被 U8 拒绝这一条没有放进回归用例：用例不去动真实人员（U8 若意外放行就无法还原），只能在有这类数据的账套上人工核对。

### 人员对应操作员

- 路由 `archives/person_operator` 用受控 SQL 只写账套库 `UserHrPersonContro`（`cGUID`、`cPsn_Num`、`cUser_Id`）一行，`UFSYSTEM` 只读。为什么不走组件：人员档案的保存路径（`TransHrPerson`）每次整卡重写人员，勾「是操作员」时还会向系统库新增或改动 `UA_User`；EAI 没有 `UserHrPersonContro` 的入口，`IClsCommon.Add` 报「服务器没有提供客户端对应的表名」。属于「组件副作用大、允许受控 SQL」的情形，所以这里只写这一张表。
- 表结构（库副本核对）：`cGUID` uniqueidentifier 主键（缺省 `newid()`），`cPsn_Num`、`cUser_Id` 各 nvarchar(40)、可空，两列各一个非唯一索引；没有行版本、触发器、外键。库本身不保证唯一，规则全在 U8 代码里。账套库里没有别的表存这个对应（`hr_hi_person`、`Person` 都没有操作员列）；读它的是视图 `V_AA_UserHRPersonContro`、客户专管业务员的权限映射等。
- U8 自己的规则（人员档案保存）：`cUser_Id` 不为空且在 `UA_User` 里（不检查停用、不检查账套授权）；同一个操作员已对应别的人员时拒绝（一个操作员只对应一个人员）；人员按 `cPsn_Num` 取唯一一行，修改即替换，取消「是操作员」即删除（一个人员只对应一个操作员）。离职人员在人事参数 `HM_IsLogoutCpsnNum=1` 时 U8 同时把对应操作员停用（写系统库），该参数缺省为 0。
- 本接口比 U8 更严的几条：已有对应一律 409、不替换；停用（`nState` 非 0）和系统管理员（`iAdmin=1`，`UA_User` 视图不含）不能对应；`HM_IsLogoutCpsnNum` 打开时不在职人员（`rEmployState` 不以 `10` 开头）不能对应，因为桥不写系统库、无法保持操作员状态一致。
- 写法：一个事务内先 `UPDLOCK, HOLDLOCK` 读人员行，再按人员、按操作员各锁一次对应记录（键范围锁防并发插入）；操作员行在系统库，只做普通读取、不加锁（这些行管着 U8 登录），判完再 `INSERT (cPsn_Num, cUser_Id)` 或 `DELETE WHERE cPsn_Num=? AND cUser_Id=?`，同事务回读两个方向的行数，提交后新连接再读一次。写入的编码用库里存的写法（人员取 `hr_hi_person.cPsn_Num`、操作员取 `UA_User.cUser_Id`，去掉首尾空白）。预演是 rollback 模式：实际写入、回读，提交钩子回滚。撤销是反向的 `action`，`cGUID` 不保留（没有别处引用它）。
- 回归用例 `archive-person-operator`（测试账套）取两个没有对应的在职人员和一个没有对应的操作员，核对：预演后行数不变；建立后 `archives/get operator` 的 `person_code` 等于该人员；解除后为空；重复建立、被别的人员占用、操作员或人员不存在、解除对不上都 409 / 404 且不改库。
- 功能权限「对应操作员」`AS020R`（人员档案菜单上的按钮；「人员档案编辑」`AS020`、「设置业务员」`AS020T` 不连带）；人员按记录级数据权限，所在部门另按部门数据权限判断。写入分类 `(archives, person_operator)`，不是客户路由，不进只读例外。锁键 `arc:person:<编码>`、`arc:write`。

### 原因码

- 根标签 `reason`，`ReasonXmlRs.xml`，表 `Reason`；`in="y" out="y"`，分发到 `U8SrvTrans.IclsCommon`，登录子系统 `AS`。标签 `code` → `cReasonCode`、`name` → `cReasonName`、`Reasontype` → `iReasontype`（tinyint，非空）、`ReasonMemo` → `cReasonMemo`（大小写照 RsXml）。长度：编码 10、名称 30、说明 240；所属类型 1 不良品原因、2 让步放行原因、3 采购退货原因、4 销售退货原因、5 变更原因、6 拖欠原因（有的账套另有预置 `Refund` 类型 15 退款退货）。
- `add` 建行；`edit` 带整条记录（桥 `ArcKind.EditProc`）；`delete` 只带 `<code>`；应答同 `IClsCommon`。`query` 忽略条件，不用。U8 桌面「原因码档案」没有功能 id，UFMeta 也没有它的表单按钮。
- 引用原因码的业务列：`QMREJECTVOUCHERS.CREASONCODE`、`QMREJECTVOUCHER.CRETURNREASONCODE`、`QMCHECKVOUCHER.CREASONCODE` / `CRETURNREASONCODE`、`QMINSPECTVOUCHERS.CRETURNREASONCODE`、`DispatchLists`、`SaleBillVouchs`、`SA_ReturnsApplyDetail`、`SA_SettleVouchs` 的 `cReasonCode`；生产、车间表的 `ReasonCode` 未核实。

### 收付款协议、客户开票单位

- 收付款协议 `AA_Agreement`：主键 `cCode`（nvarchar 10）、名称 `cName`，协议条款（`iLZYJ`、`iLZFS`、`iMon`、`iDay1`–`iDay3`、`iLZJZ`、`iPLNum`、`iZQ`、`dblZQNum`、`iGDSZR1`–`iGDSZR3` 等）都在这张表的列上，没有条款子表；`dEDate` 是停用日期，没有 `bInvalid`；`ufts` 是 rowversion（列名就叫 `ufts`）。客户、供应商都引用同一份档案，表上没有销售 / 采购标志。UFMeta 里协议档案表单（`Archives_U8Agreement_List`）的新增、修改、删除按钮都是功能权限 `AS60202`，表单上没有查询按钮；U8 功能持有日志里每次先打开 `AS60201`（协议档案菜单），再在其中打开 `AS60202`，所以读取认 `AS60201` 或 `AS60202`。
- 收付款协议没有 EAI 对象：`Dir.xml`、`Distribute.xml`、`RsXml` 里都没有它（只有付款条件 `PayConditionXmlRs.xml`，是另一张表）。桥写这张表用受控 SQL：新行 `dtDate` 取登录日期、`cMaker` 取操作员名，条款列新增时没给的写 0，`dEDate` 留 NULL（样本账套里所有协议都是这样）。销售订单、发货单、销售发票、报价单、应收应付单及明细、合同、出口单据等单据上的收付款协议栏是 `cGatheringPlan`（执行单上是 `cGatheringPlanCode`），值就是协议编码（样本账套的销售订单 `SO_SOMain.cgatheringplan` 大量取值，如发货后 N 天的协议编码）。引用协议编码的栏：客户 `cCusSAProtocol`、`cCusExProtocol`、`cCusOtherProtocol`、`cCusCMProtocol`、`cCusImAgentProtocol`，供应商 `cVenPUOMProtocol`、`cVenIMProtocol`、`cVenCMProtocol`、`cVenOtherProtocol`，同名列还在对照表、申请单、采购和委外单据、入库单、发票、到货单、供应商资格审批及其历史表上；客户、供应商档案里样本账套只有客户的 `cCusSAProtocol` 有值。单据上的付款条件列 `cPayCode` 引用的是付款条件 `PayCondition`，不是协议。
- 客户开票单位 `sa_invoicecustomers`：`ccuscode`（客户）、`cinvoicecompany`（开票单位，也是客户编码）、`bdefault`（默认开票单位），主键只是自增 `autoid`，没有 rowversion，也没有（客户，开票单位）唯一约束；一个客户可以有几个开票单位。客户档案 `Customer` 本身不带它，客户档案的读取权限 `AS011Q` / `AS011` 同样管它。
- 开票单位的写入走受控 SQL（`archives/customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company`），不走客户 EAI：客户 EAI 的修改总是执行 U8 的 `CusInvoiceCorp.Trans`——缺 `sa_invoicecustomersall` 子节点时合成一条自身默认行，并删掉不在提交列表里的其余行，所以经 `archives/update` 改客户会清掉额外的开票单位（与客户 `diffedit` 清银行账号同类）。U8 客户卡片保存时的做法：先删开票单位不在 `Customer` 里的行，没有默认时把第一行置为默认，再把默认行的编码写到 `Customer.cInvoiceCompany`；新客户至少有一条自身默认行。已有数据里个别客户没有任何开票单位行，`cInvoiceCompany` 仍是自身，所以桥不要求自身行存在，也不强制补行。
- 桥的写法：一个事务内 `UPDLOCK` 锁 `Customer` 行，再 `UPDLOCK, HOLDLOCK, ROWLOCK` 读该客户的全部开票单位行（表没有行版本和唯一索引，锁加判重、`expect.bdefault` 就是并发条件）；开票单位必须是 `Customer` 里的编码，已停用（`dEndDate` 非空）的允许，因为已有数据里存在已停用的映射；同一客户写后恰有一个默认行；默认开票单位变化时才 `UPDATE Customer SET cInvoiceCompany, cModifyPerson, dModifyDate`，按 `pubufts` 乐观锁。单据上的 `cinvoicecompany` 是制单时的副本，桥不回写。

### 固定资产卡片与设备台账

- 固定资产卡片新增与撤销（`archives/create` / `delete` `fa_card`）：U8 客户端的保存与删除都在界面程序 `GDZC/GdzcSql.dll` 里，没有可无界面调用的组件；桥走受控 SQL（`ArcFaWrite`、`FaCardCreateSql`、`FaCardUndoSql`、`FaCardTotalSql`、`FaCardCalc`），单事务内先锁 `fa_Objects` 计数器并持锁（`HOLDLOCK, ROWLOCK`）复核固定资产当前期间与 `GL_mend.bflag_FA`，再写表、回读并在事务内与 `fa_Total` 对账（不一致则回滚），提交后（含提交阶段不确定异常）在新连接回读确认（未确认返回 504 `outcome_unknown`），预演为 `rollback`。
- 卡片受控 SQL 涉及的表与规则（对照多套真实账套的在役首版原始卡片与 `GdzcSql.dll` / `EAIFaCards.dll` SQL 核对）：
  - `fa_Objects` 计数器：`iObjectNum=1` 为 `fa_Cards.sCardID`，`2` 为 `fa_Cards.lOptID`（同时作为 `sZWVoucherNum` 字符串），`5` 为数字卡片号上限，`11` 为 `fa_DeptScale.sID`（无前导零整数字符串）。
  - 卡片编号按 `AccInformation` FA 选项 `bAutoFillNumber`、`iCardNumLen`、`sBeginCardNum` 分配（所有 FA 选项均按 `AccOption` 口径在 `cValue` 为空或 NULL 时回退 `cDefault`）：`bAutoFillNumber=True` 时先在 `[sBeginCardNum, MAX(sBeginCardNum, lMaxID+1))` 填补最小断号（同存储过程 `fa_Q_GetCardNum`，补断号时不递增 `fa_Objects(5)`），否则从 `MAX(sBeginCardNum, lMaxID+1)` 起顺序取号并更新 `fa_Objects(5)`；仅支持纯数字流水号（`iCardNumType=1`、`iCardNumAutoType=1`）。撤销最大卡片号时回退 `fa_Objects(5)` 至 `MAX(sBeginCardNum - 1, 剩余最大数字卡片号)`（保留起始号下界，同 `fa_Q_DelCardNum`）。
  - `fa_Cards`：原始卡片 `iOptType=1`、`iNewType=1`、`bMultiDept=0`、`sOrgID=sOrgAddID`、`sZWVoucherNum=CAST(lOptID AS nvarchar)`、`dblFCValue=0`、`dblExchangeRate=1`、`dblNetValueAct=dblValue`、`dblTransInDeprTCard=dblInputDeprTotal`、`dblValueAndTax=dblValue`、`sDeptNames=fa_Departments.sName`、`sKeeper` 空值写空串（非空时校验存在于 `HR_HI_Person` 的编码或姓名，与卡片修改共用校验）、`sOperator` 写操作员姓名、`dStartdate`/`dInputDate` 不含时间、`iInputPeriod` 为当期月份；原始卡片不写 `fa_ZWVouchers` 与 `fa_Cards_log`（撤销时对 `fa_Cards_log` 执行 `bDeletedRst=1` 更新，对 `iOptType=1` 为空操作，对 U8 客户端录入的 `iOptType=2` 卡片可同步删除标记）。
  - `fa_DeptScale`：单部门 1 行，`dblScale=1`，折旧科目按 `bGetDeprSubjectByType` 取 `fa_AssetTypes.sDefaultDeprSubjectByType`（查 `code.ccode_name`）或 `fa_Departments.sSubjectNum`/`sSubjectName`。
  - `fa_Cards_Detail`：单部门 1 行（`sID` 为自增列），金额与 `fa_Cards` 一致。
  - `fa_DeprTransactions`（主键 `sCardNum, iyear`）与 `fa_DeprTransactions_Detail`（`sID` 自增）：当期为 `P`，`sDeprAssetNum=sAssetNum`，`iInputPeriod=P`，`dblInputValue=dblMonthValue=dblMonthValue0=dblValue`，`dblMonthValue<k>=dblValue`（`k>=P`，明细表含 `dblMonthValue13`），`dblInputDeprTotal=dblMonthDeprTotal=dblDeprT<P>=累计折旧`，`lInputDeprMonths=lDeprMonths<P>=lUsedMonths<P>=已使用月份`，`dblPeriodValue`/`dblPeriodDeprTotal` 仅在 `dStartdate < AccInformation.FA.dStartDate`（开始使用早于本固定资产年度）时取原值与累计折旧，否则为 0。
  - `fa_Total`（主键 `sDeptNum, sTypeNum, iPeriod, iyear`）：全账套按在役卡片（`dInputDate/dTransDate/dDisposeDate <= 期末` 取 `MAX(sCardID)` 且未减少）重算 `lCount = SUM(dblScale)`、`dblValue = SUM(fa_Cards_Detail.dblValue)`、`dblDeprTotal = SUM(fa_DeprTransactions_Detail.dblDeprT<P>)`，并满足恒等式 `dblValue = dblMonthValue + dblAddValue - dblDecValue`、`dblDeprTotal = dblMonthDeprTotal + dblDepr + dblTransInDeprTotal - dblTransOutDeprTotal`（多账套全期全维度复算 0 差异）。金额与对账按会计精度核对（不接受整分偏差）。新增原始卡片对当期 `fa_Total` 行递增 `lCount += 1`、`dblValue += V`、`dblAddValue += V`、`dblDeprTotal += D`、`dblTransInDeprTotal += D`，且 `dStartdate < dStartDate` 时另加 `dblYearValue += V`、`dblYearDeprTotal += D`（行不存在则插入）；撤销时按原值、累计折旧与 `fa_DeprTransactions` 记录的 `dblPeriodValue`/`dblPeriodDeprTotal` 扣减，仅当全部 22 个数值列（含上期/工作量/计提列）均归零时以带条件 `DELETE` 删除该汇总行。
  - `fa_ItemsManual`：每张卡片 1 行（仅插入 `sCardNum`，其余自定义列可空）；撤销时删除。
  - 撤销关联表检查：撤销前核对全部含 `sCardNum` / `sCardID` 的其他 `fa_` 表（`fa_CardOfInv`、`fa_AssetAttached`、`fa_DeptProScale`、`fa_ApplyDeptProScale`、`FA_AccAttachs`、`FA_ApplyDetail`、`fa_WorkLoad*`、`fa_SourceScale`、`fa_Cards_SourceDetail`、`fa_DeprTransactions_SourceDetail`、`fa_CardsSheets`、`fa_CheckCompare`、`fa_CheckDataCache`、`fa_EvaluateVouchers*`、`FA_SourceVouchers`、`fa_splitCards`、`fa_Vouchers_*`）均无该卡片记录，有则拒绝（409）。
  - 引用计数：`fa_AssetTypes`、`fa_Departments`、`fa_Origins`、`fa_Status`、`fa_Depreciations` 的 `lByUsed` 新增时 `+1`、撤销时 `-1`（不低于 0）。
  - `fa_WorkLoad` / `fa_WorkLoad_Detail` 仅用于工作量法（`bNeedWorkInfo=1`），卡片新增接口不接收工作量参数，故工作量法返回 400；`bDeprBySource` / `bDeprByProject` 与 `impairment > 0`（`EAIFaCards` 内部转调变动单保存期初减值准备）返回 409。
  - 期间与选项：`AccInformation` FA `iLastPeriod`（当前期间）、`dWritableDate`（可写日期）、`dStartDate`（本固定资产年度起始日），结账标志 `GL_mend.bflag_FA`。桥在事务外预检并在事务内持锁复核当前未结账期间；新增/撤销原始卡片不改写 `dWritableDate`（变动单会将其前移至变动日期）。
- 变动单（`capitalvouchers`）直接调用 `EAIFaCards.clsFaVouchers`，见下文「变动单」。
- 变动单类型（`vouchertype`）：1 原值增加、2 原值减少、3 部门转移、4 使用状况调整、5 累计折旧调整、6 使用年限（可使用月份）调整、7 折旧方法调整、8 工作总量调整、9 净残值调整、10 类别调整、11 计提减值准备、12 转回减值准备、13 减值准备期初。`voucherdata` 对 1 / 2 / 11–13 是金额，对 4–10 是变动后的值（见下表），部门转移在表体。U8 的 EAI 模板只收 1 到 13（14 增值税调整在范围外）。资产减少没有 EAI，在 U8 客户端做。
- 变动单（`fa/changes/create`）：`ImOperation.xml` 里只有 `capitalasserts`，没有 `capitalvouchers`，经 `ProcessEx` 导入回「未设置对象变量」；直接调 `EAIFaCards.clsFaVouchers.Transact(xml, login)`（登录按引用）可用（探查实测）。
  - 报文：表头带模板的全部节点（`vouchertype`、`assetno`、`voucherdata`、`currency`、`exchangerate`、`memreason`、`siteafter`、`worktotal`、`accwork`、`workunit`、`transdate`、`transperiod`、`operator`，没用到的留空）；表体是平铺的 `<deptscale>` 元素，每个使用部门一个，字段 `assetno`、`deptno`、`deptscale`、`depreciationitemno`、`depreciationitemname`、`relativeprojectno`、`relativeprojectname`、`relativecItemclsId`，后面跟 `<sourcescale>`（资金来源；卡片没有来源比例时一个空的 `sourcenum`、比例 1，也可以写成 `dblScale` / `sSourceNum`）。`assetno` 是资产编号，不是卡片编号。
  - 表体不能照模板包一层 `<entry>`（回「传入的XML没有body节点:deptscale」），没有 `sourcescale` 回 999「未设置对象变量」。
  - 成功时应答 `<item key=资产编号 succeed="0" dsc="ok" u8key=…>`；`fa_Vouchers` 新增一行（`sNum` 顺序编号、`iVoucherType`、`iTransPeriod`、`lOptID` 新版本、`lPreOptID` 变动前版本），`fa_Cards` 新增一个版本（`lOptID` 递增，`dblValue` 按变动更新，`dTransDate` 是变动日期），`fa_DeptScale` 按部门明细复制到新版本。同一卡片同一期间可以连续做多张变动单。
  - 组件自己提交（`IF @@TRANCOUNT > 0 COMMIT TRAN`），并写 UFSystem 的 `UA_Account_Sub.iModiPeri`（U8 自己的行为，不随桥的事务回滚）。
  - 变动期间必须等于固定资产当前期间，变动日期不早于当前期间的第一天；当月原始录入或新增的资产不允许做变动业务（桥在调用前拒绝，409）。
  - `proc=delete` 回 710「固定资产模块暂不提供delete功能」，没有撤销；删除变动单在 U8 客户端（`FA1606`）。
  - 每张变动单成功后固定资产的可写日期（`AccInformation` FA `dWritableDate`）前移到变动日期：之后的变动日期必须在最新会计期间内且不早于它，否则回「变动日期必须在本账套最新会计期间内！」。可写日期因此不一定是当前期间的第一天。
  - 每次 `Transact` 要用新建的 `clsFaVouchers` 对象：同一对象成功调用之后再调用回 3705「对象打开时，不允许操作。」（实测），新对象正常。桥每次调用新建、用完释放。
  - 现场实测通过（测试账套，`succeed="0"`，各多一张变动单和卡片新版本）：1、2、11（金额；11 记在减值准备上），以及下表七类。表体同金额类：照抄当前版本的 `fa_DeptScale`，后跟 `<sourcescale>`。

| 类型 | `voucherdata` | 卡片上变化的列 | 实测要点 |
| --- | --- | --- | --- |
| 4 使用状况调整 | `fa_Status.sID`（末级，不同于现值；`0` 不选） | `sStatusID` | |
| 5 累计折旧调整 | 变动后的累计折旧金额（上限由 U8 判断，桥不核对；与现值相同 U8 不拒绝，照样生成变动单） | 不在 `fa_Cards` 上：实测做完 `dblDecDeprT` 仍是 0，前后值记在 `fa_Vouchers.sBeforeVoucher` / `sAfterVoucher` | `dblDecDeprT` 只在资产减少时记减少时的累计折旧，平时的累计折旧在 `fa_DeprTransactions` |
| 6 使用年限调整 | 变动后的可使用月份（整数） | `lLife` | |
| 7 折旧方法调整 | `fa_Depreciations.sID` | `sDeprMethodID`；改为工作量法时另有 `dblCanWork`、`dblCanWorkAct`、`sWorkUnit` | 改为工作量法（`bNeedWorkInfo=1`）要在表头给 `worktotal`、`workunit`（`accwork` 累计工作量）：实测平均年限法 → 工作量法给 1000 / 0 / 小时，新版本 `sDeprMethodID` 为工作量法、`dblCanWork`=`dblCanWorkAct`=1000、`sWorkUnit` 小时；`workunit` 为空回 101「<工作量单位>不能为空」。两端都不是工作量法时三项留空。从工作量法改出没有实测，桥拒绝。不计提折旧资产由 U8 拒绝（资产类别的计提属性可能盖过使用状况，桥不判断） |
| 8 工作总量调整 | 变动后的工作总量；表头 `worktotal` 同值，`workunit`、`accwork` 带卡片现值 | `dblCanWork`、`dblCanWorkAct` | 卡片要在工作量法上。实测 1000 → 1001：`fa_Vouchers.iVoucherType`=8、`sBeforeVoucher` 1000、`sAfterVoucher` 1001，新版本 `dblCanWork` 1001。`fa_WorkLoad` 按卡片、年度（`iyear`）一行，`dblWork0..12` 是各期工作量，`dblWorkT0..12` 是期初和各期末的累计工作量（另有 `dblPerDepr0..12`、`dblThisMonthWork`、`dblThisMonthWorkT`、`dblDeprWorkThisYear`，没有 `dblWorkT` 列）；实测第 9 期改为工作量法给 accwork 10，U8 写 iyear=2026 一行，`dblWorkT0` 和 `dblWorkT9`..`dblWorkT12` 为 10、其余 0。桥的 `accwork` 取当前年度行的 `dblWorkT<当前期间>`（没有行为 0）；`dblCanWorkAct` 是「变动开始有效月初工作总量」，不是累计工作量。U8 另查「变动后工作总量整数位超长」 |
| 9 净残值调整 | 变动后的净残值**金额**（不是净残值率） | `dblBV`（`dblBVRate` 随之换算） | 换算出的净残值率不变时回「变动后内容不应和变动前内容相同!」；变动单上记的前后值是净残值率 |
| 10 类别调整 | 末级 `fa_AssetTypes.sNum` | `sTypeNum` | 一次生成两个卡片版本，变动单的 `lOptID` 是后一个 |

  - 现场实测失败或未验证：3 部门转移组件内部出错，回「BOF 或 EOF 中有一个是“真”…」（给了对应折旧科目也一样）；12 转回减值准备在报文完整时仍回「未设置对象变量或 With block 变量」；13 减值准备期初对当月录入的原始卡片回 `succeed="0"`，但 U8 存的是一张「计提减值准备」变动单（`iVoucherType`=11、`sVoucherName` 计提减值准备，`dblDecPreValueT` 增加），不是期初，不能当期初用。桥只收 1、2、4、5、6、7、8、9、10、11，其余 3、12、13 一律 409（`FaChangeReq.Supported`，验证通过一个加一个），各类型 `value` 的规则在 `FaChangeValue`，工作量信息在 `FaChangeWork`。部门转移的请求体（`depts`）随之取消。
  - 变动单、减值准备变动单只能在 U8 客户端删除（`FA1606`）。
- 设备台账 `EQ_EQData`（主键 `AutoID` 自增，业务键 `cEQCode`，有 `ufts`，表上无触发器）：U8 客户端 `EQBO.cBillEQData` 通过 `UFEQDB.CSQLServer` 独立建连（不加入桥的事务），U8 的 EAI 分发器须单独许可（本项目不使用）。桥（`ArcEq`、`ArcEqSql`）的新增在同一事务内走受控 SQL（预演 `rollback`）：以 `UPDLOCK, HOLDLOCK` 校验 `cEQCode` 唯一，以 `HOLDLOCK` 校验 `EQ_EQType`（已审核并带出 `cLBCode`）、`EQ_Status` 及可选的 `Department`、`Vendor`、`EQ_ABCType`、`EQ_EQData`（上级设备）、`EQ_Position`、`fa_Cards`（资产编号须唯一对应一张卡片，多于一张 409，按 `sCardID DESC` 取当前版本带出 `cAssetName` / `cCardNum`），补默认列 `VT_ID`（`EQ_VoucherGrp` `'11'`）、`intAudit=0`、`iNumEQ=1`、`EQScheduleFlag=0`、`cSysBarCode='||EQ02|'+cEQCode`。`cAssetNum` / `cCardNum` 可为空；修改、删除不支持。
- 未验证：卡片 `proc=delete` 的实际行为；设备管理的功能权限 id。

## 12. 审批流

审批数据全部在账套库里：

| 表 | 内容 |
| --- | --- |
| `Table_WorkFlowRelease` | 已发布的流程。`Status = 0` 为启用 |
| `Table_Task` | 待办。`cTK_State` 0 待办、2 已办、3 同节点他人已办、9 作废；`cTaskType` 1 审批、4 弃审后重审、5 退回后待重新提交 |
| `WF_ActiveFlow` | 流程实例。`FlagCode` 0 进行中、2 结束 |
| `WFAudit` | 历史。`Action` 0 提交、1 同意、2 不同意、5 撤销、6 退回、7 弃审、8 重新提交 |
| 单据表头 | `iVerifyStateNew`（0 未提交、1 审批中、2 通过、-1 不通过）、`IVERIFYSTATE`、`CVERIFIER`、`cCurrentAuditor` |
| `UserHrPersonContro` | 操作员与人员的对应。审批人配置的是人员，不是操作员 |

| 动作 | 调用 |
| --- | --- |
| 提交 | `UFLTMService.clsService` 开事务，`QMWorkFlowSrv.clsQMFinalVerifyPI.DoSubmit(biz, biz+".Submit", id, login, ufts, ref err)`，成功才提交 |
| 撤销提交 | 同一事务里 `UndoSubmit(id, biz, login, ufts, ref err, code)` |
| 同意 | `AuditServiceProxy.Audit2(keySet, 1, 0, 意见, token, ref result)` |
| 不同意并继续 | `Audit2(keySet, 2, 2, …)` |
| 退回提交人 | `Audit2(keySet, 2, 0, …)` |
| 弃审 | `Abandon2(keySet, 意见, 0, token, ref result)` |
| 退回后重新提交 | `SubmitResubmitMessage2(keySet + ReSubmit, token, ref err)` |

`keySet` 是 `<KeySet><Key name="VoucherId" value="…"/><Key name="VoucherType" value="QM04"/><Key name="VoucherCode" value="…"/></KeySet>`，`token` 是登录对象的 `userToken`。审批代理和事务服务自己开连接和事务，不要再包桥的 ADO 事务。

审批节点带终审插件时（待办 `Table_Task.InfoContainer` 的 `PluginId` 非空），U8 调 `clsQMFinalVerifyPI.DoAudition`，其不同意的 UPDATE 按 `UFTS` 比较，而审批服务已从键集合里去掉 `Ufts`，比较值为空、匹配 0 行，返回「更新审核标志失败！」。不带插件的节点走服务节点，不同意正常；结果取决于当前待办，与单据类型无关。桥不预先拦截，只在 U8 拒绝时附提示改用「退回」。

审批引擎在 .NET 线程池里给 U8 移动端推送消息，所需程序集（`YonYou.U8.MA.*` 等，在 `U8AuditWebSite\bin` 和 `U8AuditWebSite\bin\Query`）在非 U8 进程里解析不到会结束进程。桥缺省拦下不推送；`config.json` 的 `mobilePush` 为 `true` 时从这两个目录加载、照常推送（见 `architecture.md`）。组件日志在 U8 安装目录的 `Workflow\Logs`。

判断单据是否走审批流：`AuditBizObjects` 里要有该表的行；`Table_WorkFlowRelease` 有该业务对象 `Status = 0`、事件为 `<对象ID>.Submit` 的发布，或单据的 `iswfcontrolled` 为真，就是启用。查不到按失败处理，不当成「没有启用」。

### 审批流终审留下的孤儿任务

经桥做终审（最后一个节点的 `Audit2` 同意）或弃审时，U8 的 QM 终审插件在桥的进程里另开 QM 登录且从不注销：每次在 `UFSYSTEM..UA_TaskLog` 留下一到两行（`cSub_Id='QM'`、`cStation` 为本机），`ua_Task_Common` 可能也有对应行，在系统管理的任务列表里越积越多。这些行不额外占加密点数（占点方式见「许可点数（加密点数）」），只是列表残留。

`config.json` 的 `cleanOrphanTasks` 为 `true` 时，桥在每次调到 U8 的审批流操作（提交、撤销提交、同意、不同意、退回、弃审、重新提交，含 U8 拒绝）后自动清理（`TaskOrphans.cs`）：

1. **串行**：审批流操作在任何 U8 调用（含 `IsFlowEnabled2`）之前先取进程内的一把锁，清理结束才放。排队最多 60 秒，且不超过请求期限（入队起 75 秒）减 30 秒；看门狗已判定进程不健康时不再等。等不到在调 U8 之前返回 503 `busy_timeout`（「审批流操作排队中，请稍后重试」），什么都没写，不占幂等键，可以重发。
2. **窗口**：调 U8 前后各取一次 SQL Server 的 `GETDATE()` 作窗口起止，调用前快照 `UA_TaskLog` 里 `cStation` 为本机名（`Environment.MachineName`，等于桥的 SQL 会话的 `HOST_NAME()`）的全部 `cTaskId`。快照失败（`orphan_tasks_failed`）、超过 2000 行（`orphan_tasks_skipped`，`snapshot_too_large`）或请求没有操作员、账套（`no_operator`）时本次不清理，锁照常持有。
3. **候选**：状态回读之后，`cStation` 为本机名、`cSub_Id` 在固定名单里（只有 `QM`）、`cTaskId` 不在快照里、`dInTime` 在窗口内的行。`UA_TaskLog` 没有操作员和账套列，所以再看 `ua_Task_Common`。
4. **删除**：在新连接上（`SET DEADLOCK_PRIORITY LOW`、`SET LOCK_TIMEOUT 2000`）开短事务，`UPDLOCK, ROWLOCK`（不加 `HOLDLOCK`）锁住候选在 `UA_TaskLog` 的全部行。同一任务号还有非 QM 的行时回滚（`orphan_tasks_skipped`，`shared_task`）；锁到的行数不等于候选数时回滚（`count_mismatch`）；`ua_Task_Common` 里有行而 `cUser_Id` / `cAcc_Id` 不是本次请求的操作员、账套的候选去掉（`foreign_owner`，`count` 为去掉的个数），没有行的保留；这些行超过 500 行时回滚（`owner_rows_too_many`）；候选多于 10 个时不删（`too_many`）。通过后先删 `ua_Task_Common`（`cStation` + `cTaskId`），再删 `UA_TaskLog`（`cStation` + `cSub_Id` + `cTaskId`），删后仍有残留就回滚。
5. **结果**：清理从不影响请求结果。失败审计 `orphan_tasks_failed`（带 SQL 错误原文），清掉了审计 `orphan_tasks_cleaned`（数量和子系统）并在成功响应里加 `orphan_tasks_cleaned`。`meta` 的 `features.clean_orphan_tasks` 显示开关的实际值。

缺省关闭：清理要写 `UFSystem`，而同一个 `cStation` 也被服务器上的管理员和 U8 服务使用，窗口内有人在服务器上以同一操作员、同一账套登录 QM 时他的任务行会被误删，所以只在确认没人这样用时打开。打开后审批流操作串行执行。配置了 `sql.json` 时，专用登录要能读写 `UFSYSTEM..UA_TaskLog` 和 `UFSYSTEM..ua_Task_Common`。按 `UA_TaskLog` 统计站点数偏少的原因见「许可点数（加密点数）」。

### 质量单据新增

来料报检单（QM01）、产品报检单（QM02）、来料检验单（QM03）、产品检验单（QM04）的新增、删除（含删除前的报检单弃审）走 U8 质量管理的卡片组件，登录子系统 `QM`。

- **组件**：QM01 `UFQMCo.clsArrInspectCO`、QM02 `UFQMCo.clsProInspectCO`、QM03 `UFQMCo.clsArrCheckCO`、QM04 `UFQMCo.clsProCheckCO`。`Init(login, conn, bOutTrans=false)` 按引用 {0,1,2}，返回 `VT_EMPTY`（不是失败）。`VoucherOperate(DomHead, domBody, actionType, error, voucherid)` 按引用 {0,1,3}，`actionType` 为 `add`、`delete`、`confirm`、`unconfirm`、`update`、`load`。
- **错误**：返回值不可信（`error` 里已有错误时仍可能是 true）；成功 = `error` 为空且没有 COM 异常。U8 报错在 `error` 出参（「错误列表：」后逐条「[描述]:…」）或 COM 异常的 `<ErrBagList><ErrBag … description="…"/>`（取第一个 `description`）。桥都按 409 `u8_rejected` 返回原文。
- **DOM**：新增用空白 DOM（`select * from <视图> where 1=2`）：QM01 `QM_QARRINSPECTB` / `QM_QARRINSPECTT`，QM03 `QM_QARRCHECKB` / `QM_QARRCHECKT`（表体是检验项目），QM02 / QM04 `QM_QPROINSPECTB/T`、`QM_QPROCHECKB/T`。表头行和表体行都要带 `editprop="A"`，否则「表体行数必须大于0行！」。删除、弃审传从同一视图按 `ID` 读出的 DOM、`voucherid` 为 ID 字符串（空白 DOM 报「参照来源单据已被他人修改或删除」）。
- **事务**：QM01 新增在调用方连接的事务里，回滚能撤掉全部；没有外层事务时**失败**的新增也会留下到货行 `fInspectQuantity` 的增量（U8 先回写再校验），所以桥把报检单新增包在事务里。QM03 新增和删除、QM01 弃审和删除由组件自己提交，不能包事务：桥先查完条件，调用后在新连接上回读，调用异常或回读不清 504 `outcome_unknown`。
- **单号**：QM01 由 U8 按编号规则重新编号，但送入时不能为空（「'单据编号'不能为空！」），允许手工改号时占位号可能被当成真单号；QM03 照收送进去的 `CCHECKCODE`。所以两者都由桥按账套的单据编号规则取号（前缀 + 日期 + 流水），事务回滚后编号不退。
- **必输字段**：单据模板里 `voucheritems.IsNull = 1` 的字段（VT 351 到 354）。账套可把表头扩展自定义项（如 `chdefine11`–`chdefine13`，标签如「示例标题」）设为必输；它们不在视图里，作为 DOM 属性送进去 U8 照收。桥按模板读出清单，能推的自己填，其余缺的一次列出，400「缺少必输字段 x（U8 单据模板设置为必输）」。
- **QM01 字段**：表头 `CVOUCHTYPE` QM01、`CSOURCE` 到货单、`CSOURCEID` / `CSOURCECODE`、`DDATE`、`DARRIVALDATE`、`CVENCODE`、`CDEPCODE`、`CINSPECTDEPCODE`、`IVTID` 351、`CCHECKTYPECODE` `ARR`、`CMAKER`（操作员**姓名**，标签「报检人」）、`CINSPECTCODE`；表体 `SOURCEAUTOID`（到货行 `Autoid`）、`CINVCODE`、`FQUANTITY`、`CWHCODE`、`ITESTSTYLE`。保存后 U8 按 `bArrInspectAutoVerify` 自动审核（`CVERIFIER` 为操作员），到货行 `fInspectQuantity` 加本次数量，新 `ID` / `AUTOID` 写回 DOM。
- **QM03 字段**（一张一个存货）：`CCHECKCODE`、`INSPECTID` / `CINSPECTCODE` / `INSPECTAUTOID`（报检单）、`SOURCEID` / `SOURCEAUTOID` / `SOURCECODE`（到货单）、`CDEPCODE` + `CDEPNAME`（检验部门，U8 校验名称）、`CCHECKPERSONCODE`（检验员）、`PROJECTID` + `CPROJECTCODE` + `CPROJECTNAME` + `CCHKNORMALCODE`（检验方案 `QMCHECKPROJECT`；存货到方案的对照 `QMINVPROJECTS` 可能为空）、`FQUANTITY`、`FREGQUANTITY` / `FCONQUANTIY` / `FDISQUANTITY`、`FDTQUANTITY`（抽检量，`ITESTSTYLE=3` 时必须大于 0；不是 `FCHECKQTY`）、`CCHKCONCLUSION`、`ISWFCONTROLLED`（非空；有启用的审批流时 1）、`IVERIFYSTATENEW` 0，另有一组标志列置 0。表体每行一个方案项目（`QMCHECKPROJECTS`，至少 1 行）：`CCHKITEMCODE`、`CCHKGUIDECODE`、`CSTANDARD`、`CCHECKVALUE`、`CTARGETQJUG`，计量单位组 `CGROUPCODE` 与单位 `CGCOMUNITCODE` 要么都给要么都不给。保存后报检单行 `FSUMCHECKQTY` 加本次数量、检完 `BFLAG=1`；新检验单 `IsWfControlled=1`、`iVerifyStateNew=0`，照常提交审批。
- **删除**：QM03 删除后报检单行 `FSUMCHECKQTY`、`BFLAG` 回 0。已审核的 QM01 删除报「单据已审核不能删除！」，要先 `unconfirm`（清 `CVERIFIER` / `DVERIFYDATE`）、重新读 DOM 再 `delete`；到货行 `fInspectQuantity`、`fInspectNum`、`bInspect` 回 0。弃审后删除失败时不能恢复审核：504 `outcome_unknown`，消息注明「报检单已弃审且未删除」，只能再次删除或在 U8 客户端处理。单独弃审（`unconfirm`）不退回到货行 `fInspectQuantity`，删除报检单时才退回。对已弃审的报检单再次 `unconfirm`，U8 照样返回 true，须由调用方先核对已审核、还没有检验单。
- **报检单不能经接口审核**：`confirm` 总是失败（「单据审核失败！」）：组件的审核语句要写 `IVERIFYSTATE`，而报检单表 `QMINSPECTVOUCHER` 没有这一列。U8 只在保存时按 `bArrInspectAutoVerify` / `bProInspectAutoVerify` 自动审核报检单；`unconfirm` 正常。所以桥对报检单的单独审核 400；来料、产品报检单可单独弃审。
- **到货单的 `bInspect`** 是「已全部报检」（`fInspectQuantity` = `iQuantity`），可以分次报检（参照视图 `QM_QREFARR` 只列 `binspect=0` 且有剩余的行），桥对已全部报检的行 409。「要检验」是 `bGsp`（存货 `bPropertyCheck`）；产品报检只针对 `QcFlag=1` 的生产订单行。

### 报检数量控制

- **产品报检单**：`UFQMCo.clsProInspectCO` 的 `VoucherOperate(…, "add")` 不核对累计报检数量（选项设为严格控制，超过后照样保存）。核对在同一组件的 `ProInspectQtyAddCheck(MoDId, bBPFlag, QcQty, VoucherType, oConn, sErrMsg, [DomMsg], [autoid])`，按引用 {4,5}，返回短整数：0 不超过或不检查、1 超过但只提示、2 超过且严格控制，`sErrMsg` 是原文（「按生产订单控制，第1行存货的累计报检量超过生产订单可报检量!」）。返回值取决于 `AccInformation`（`QM`）的 `iProInspectControlType`（0 不检查、1 提示不控制、2 严格控制）；上限取决于 `bControledByMOQty` / `bControledByRoutingQty` / `bControledByMoIssQty` 和存货 `fInExcess`（按生产订单控制时实测为订单数量 ×（1 + `fInExcess`），其余两种未实测）。桥在保存前对每行调用它，返回 1 时放行。
- **来料报检单**：没有这类选项，累计报检超过到货数量时 U8 保存报「回写到货单失败:到货单到货数量必须大于等于累计报检数量!」。

### 检验单合并检验

U8 质量管理没有单独的「合并检验」菜单：在产品检验单参照产品报检单时勾选「合并检验」（参照过滤模板 `QMREFQM02` 的 `BMergeCheckFlag`、合并规则 `MergeCheckRule`），选 2 条以上报检行合成一张产品检验单。

- **数据**：表头 `QMCHECKVOUCHER` `BMERGECHECKFLAG=1`、`MERGECHECKRULE`（`nvarchar`，勾选的合并规则编码，缺省 `0` 即「自由项」）、`BPRODUCECHECKDETAIL=1`，多数 `BWITHINSPECTINFO=1`（表头带一条来源的报检单号、生产订单信息；为 0 时这些列空）；`INSPECTID` / `INSPECTAUTOID` 只是其中一条来源（多数是 `AUTOID` 最大的一条），`CPROORDERCODE` 是各来源订单号逗号连接；数量、件数是各来源之和，自由项同来源。`QMCHECKVOUCHERS` 仍是检验项目。合并明细在 `QMMergeCheckDetail`（卡片视图 `QM_QProCheckMergeDetailB`），每条来源一行：`INSPECTID` / `INSPECTAUTOID` / `CINSPECTCODE`（报检单）、`SOURCEID` / `SOURCEAUTOID` / `SOURCECODE`（生产订单 `MoId` / `MoDId` / 订单号）、`FQUANTITY`、`FREGQUANTITY` / `FCONQUANTIY` / `FDISQUANTITY` 及件数、自由项，没有存货列（存货只在表头）；`CPROORDERCODE`、`CWHCODE` 为空，`ISOURCEPROORDERID` / `ISOURCEPROORDERAUTOID` 为 0。保存后每条来源报检行 `FSUMCHECKQTY` 加该行数量、`FSUMCHECKNUM` 加件数、检完 `BFLAG=1`；报检行自己的 `BMERGECHECKFLAG` 仍是 0（为 1 的是不良品分拣后再报检的行）。U8 保存的合并检验单，合并明细各行之和与表头相等，报检行回写与明细一致。
- **规则**（`QMReferNew` / `UFQMBr` 的提示）：至少 2 条（「合并检验需要选择2条以上的表体数据」）；缺省合并依据是检验类型、检验方式、存货、辅计量单位、批号（「…是默认的合并依据」）；合并规则 `MergeCheckRule` 是枚举 `QM.ProMergeCheckRule`（`AA_Enum`）编码的多选：0 自由项、1 生产部门、2 仓库、3 需求跟踪信息、4 合同号、5 生产订单号、6 客户、7 生产批号、8 项目大类+项目，勾选的项各来源须相同；累计检验数量大于 0 的报检行不能再合并（「累计检验数量大于零的单据已生成过检验单」）；分拣后的报检行不能和普通报检行合并。保存时 `UFQMBr.CheckMergeDtlDataCheck` 核对每行合格 + 让步 + 不良 = 该行数量、各行之和等于表头。合并明细的数量可小于报检行数量：保存后报检行累计检验数量加上该数量、`BFLAG` 仍为 0，剩余数量可再按普通检验单检验，不能再合并。经 `AddVoucherWithMergeDetail` 保存时 `MERGECHECKRULE` 写成逗号分隔的多个编码，单据与回写都已写入，但 U8 随后报「获取单据失败，请重试！」；只写一个编码正常。
- **组件**：`VoucherOperate` 只收表头、检验项目两个 DOM，写不了合并明细。`UFQMCo.clsProCheckCO` 另有 VO（`UFQMVOCom.clsVoucherVO`）接口：`AddVoucherWithMergeDetail(mLogin, VO, detailVO, [oDetailVODic])`（保存带合并明细的检验单）、`AddVoucherByRefMulti(cnn, VO, rst, bmergeCheck, bWithInspectInfo, bAutoDistrDisQty, mergeCheckRule, mergeDetialVO)`（按参照记录集带入，不写库）、`GetMergeDetailVoucher(mLogin, VO, ID)`、`UpdateMergeDetailAlone`、`DelVoucher(mLogin, VO, [IVTID], [detailVO])`；数据层 `UFQMDmo` 的 `AddVoucherMergeDetail` 每次插一行 `QMMergeCheckDetail`：同一个 VO 上用 `HeaditemValue` 取表头的 `ID`（新检验单）、`CINVCODE`、`FCHECKCHANGRATE`，用 `BodyItemValue(字段, 行号)` 取该行的 `INSPECTID`、`INSPECTAUTOID`、`SOURCEID`、`SOURCECODE`、`SOURCEAUTOID`、数量等，即合并明细 VO 的表头是检验单表头、表体是合并明细。来源报检行的回写是 `update QMInspectVouchers set FSUMCHECKQTY=isnull(FSUMCHECKQTY,0)±…, FSUMCHECKNUM=…` 再按数量重算 `BFLAG`。实测：合并明细 VO 用 `InitByXml(检验单表头, 合并明细)`，`AddVoucherWithMergeDetail` 保存后合并明细和各来源回写都正确。删除：`VoucherOperate("delete")` 对合并检验单报「未设置对象变量或 With block 变量」，不能用；VO 接口 `GetTheVoucher` → `GetMergeDetailVoucher(mLogin, detailVO, ID)` → `DelVoucher(mLogin, VO, , detailVO)` 删掉检验单和合并明细，并回退每条来源报检行的 `FSUMCHECKQTY` / `FSUMCHECKNUM` / `BFLAG`。
- **来料检验单**：同一套接口，组件 `UFQMCo.clsArrCheckCO`，参照视图 `QM_MergeDetail4Rej`，合并规则枚举 `QM.MergeCheckRule`（0 自由项、1 采购部门、2 仓库、3 需求跟踪信息、4 合同编号、5 采购 / 委外订单号、6 项目大类+项目），缺省合并依据是检验类型、供应商、存货、辅计量单位、批号；保存、合并明细和报检行回写、删除回退已实测。
- **入库**：合并检验的检验单按来源参照生成产成品入库、采购入库，见上文「产成品入库 ← 合并检验的产品检验单」「采购入库 ← 合并检验的来料检验单」。

### 不良品处理单

来料不良品处理单（QM05，VT 355）、产品不良品处理单（QM06，VT 356）的新增、修改、审核、弃审、删除，登录子系统 `QM`。组件是基于 VO（`UFQMVOCom.clsVoucherVO`）的接口：QM05 `UFQMCo.clsArrRejectCO`、QM06 `UFQMCo.clsProRejectCO`。

- **初始化**：`Init()` 不带参数；`bOutAuth`、`LoadTemp` 设 True，`bOutTrans` 设 False（U8 自己开、提交事务；设 True 而外部不包事务时保存可能半截落库）。`GetVtidList(login, False)` 按引用 {0,1}，返回的记录集用完组件前不要释放，也不要赋给 `VO.TemplateData`（报 91）。`GetVTID(login, 355|356, 0, vo, False)` 按引用 {0,2,3}。
- **新增**：先用 `QMREJECTVOUCHER` / `QMREJECTVOUCHERS` 的空白 DOM 各挂一行 `z:row`，`vo.InitByXml(头, 体)`（否则 `HaveData=false`，后续每一步都「成功」但什么也不做）；`AddNewVoucher(login, vo, "")` {0,1} 盖上 `DDATE`、`CMAKER`、`CVOUCHTYPE`；用客户端游标（`CursorLocation=3`，`Open(…, 3, 4)`）打开 `select * from QM_QARRCHECKB`（QM06 `QM_QPROCHECKB`）`where ID=? and isnull(PU_CBCLOSER,'')=''`，`AddVoucherByRef(conn, vo, rs)` {0,1,2} 带入 `CHECKID`、`CCHECKCODE`、`CINVCODE`、`FSUMQUANTITY`（= 检验单不良数量）、`CSOURCE`、`SOURCEID`、`CWHCODE`、`DCHECKDATE`、`CVENCODE` 等；改完 `vo.domHead` / `vo.domBody` 再 `vo.InitByXml` 交回；`AddVoucher(login, vo)` {0,1} 保存。
- **表头**：`editprop="A"`、`IVTID`、`CREJECTCODE`、`ISWFCONTROLLED`。属性名一律照 `voucheritems.FieldName` 的原样大小写：U8 只读全大写的 `ISWFCONTROLLED`，送 schema 里的 `IsWfControlled` 会写入 NULL 并报「不能将值 NULL 插入列 'IsWfControlled'」。U8 只在审批流启用时写 1、不启用时不写，且照存送来的值，所以桥按 QM05 / QM06 的提交流程是否已发布并启用写 1 或 0：`Table_WorkFlowRelease` 有一行 `Status=0`、`cBizEventId` 为业务对象 ID 加 `.Submit`，且业务对象已在 `AuditBizObjects` 登记（检验单 QM03 / QM04 同样）。`AuditBizObjectFlows.nStatus` 每种单据出厂都是 3，不能用来判断。扩展自定义项 `chdefine11`–`16` 的 `FieldName` 是小写（如 `chdefine15`，界面标题取 `UserDef`，如「示例标题」）：送大写会被忽略，设为必输时报「'示例标题'不能为空！」；送小写时 U8 自己写 `QMREJECTVOUCHER_extradefine`。缺必输字段时桥 400，写请求字段名和界面标题，如「缺少必输字段 chDefine15（示例标题）」。
- **表体**：每行 `editprop="A"`、`FQUANTITY`、`IDISPOSEFLOW`（处理流程）、`CSCRAPDISCODE` + `CSCRAPDISNAME`（`QMSCRAPDISPOSE`）、`CREASONCODE` + `CREASONNAME`（`Reason`，质量管理类 `iReasontype=1`；U8 核对的是名称）、`CINVCODE`；处理流程 2（降级）另写 `CDIMINVCODE`、`FDIMQUANTITY`。U8 参照生单不带部门和计量列，桥按 U8 客户端的结果补：`CDEPCODE` = 检验单所属报检单的部门（读不到用检验单 `CINSPECTDEPCODE`）；检验单有辅计量时 `FNUM` = 数量 / 检验单 `FCHANGRATE`（按件数小数位 `iNumDecDgt`）；降级行 `CDIMUNITID` 取处理后存货的库存单位（`cSTComUnitCode`，没有时主计量单位），`FDIMCHANGRATE` 取 `ComputationUnit.iChangRate`，`FDIMNUM` = 处理后数量 / 换算率，处理后存货无换算（`iGroupType=0`）时不写这三列；有辅计量而不送时 U8 报「降级后存货必须输入降级后件数!」等。多行处置时其余行由 U8 留下的那一行复制，去掉 `AUTOID`、`IROWNO`、`CBSYSBARCODE`、`UFTS`。
- **单号**：`AddVoucher` 不取号（空时「单据编号不能为空」）。U8 的取号是 `UFQMCo.clsCommon.GetBillNumber(login, vo, "QM05"|"QM06", 单号)`（按引用 {0,1,2,3}，前缀、日期、流水位数按账套的编号规则）；桥按单据编号规则取号（`QmNo` / `BillNo`），取了不退。
- **保存结果**：U8 把检验单 `QMCHECKVOUCHER.BREJFLAG` 置 1，在自己的连接上提交，请求连接的事务撤不掉。桥不包事务，预演在取号和保存之前停；保存后在新连接上按 `CHECKID` / `CREJECTCODE` 确认，核对表体行数和 `BREJFLAG`，不清或不符 504 `outcome_unknown`，不要盲目重投。删除后同样核对表头、表体已不在、`BREJFLAG` 已回 0。
- **审核、弃审、删除**：同样的前奏，`GetTheVoucher(login, vo, id)` {0,1} 载入，再 `AuditVoucher` / `UnAuditVoucher` / `DelVoucher(login, vo)`（{0,1}，返回布尔，自己提交）。审核写 `CVERIFIER`、`IVERIFYSTATE=1`；删除后 U8 回退 `BREJFLAG`。`GetTheVoucher` 失败时按对应单据表头行是否存在判定：表头行不存在回 404，存在时保持 U8 原拒绝 409 `u8_rejected`。
- **修改**：组件没有 `VoucherOperate`。U8 卡片「修改」走 `CanModifyVoucher` → `ModifyVoucher`（`ModifyCheck`、`VoucherIsChanged` 只做核对）→ `UpdateVoucher` 保存，所以桥同其他检验单：`GetTheVoucher` 载入 → 改 `vo.domHead` / `vo.domBody`（表头 `editprop=M`；改的行 `M`、删的行 `D`、新增行复制已有一行后 `A`）→ `vo.InitByXml` → **`UpdateVoucher(login, vo)` {0,1}**，在 U8 自己的连接上提交（`bOutTrans=False`）。U8 写 `CMODIFIER`、`DMODIFYDATE`、`DMODIFYTIME`，换 `UFTS`；不改 `CHECKID`、`CCHECKCODE`、`CREJECTCODE`。不要用 `ModifyVoucher` 保存（其他检验单实测返回 true 但不写库）。U8 保存时核对：各行处理数量之和等于待处理不良品数量（「待处理不良品数量与处理的不良品数量之和必相等」）、不良原因 + 处理方式不重复、降级行「'降级后存货编码'不能为空」「'降级后数量'必须大于零」；已审核「单据已审核，不能修改」，审批中按审批流设置「流程设置审核中不允许修改」。U8 弃审时拦「被入库单参照」「已生成报检单」的行，桥对修改同样先拦下游。卡片的修改与保存按钮用新增的功能 id（`QM02010303` / `QM02020303`）。处理单表头 `FSUMQUANTITY` 是本单的待处理不良品数量（U8 生单时写入，保存时按它核对表体合计），修改时的数量合计按它核对。表头扩展自定义项不在 `QMREJECTVOUCHER_extradefine` 里的，`UpdateVoucher` 丢掉该字段却照样保存，桥在调用前拦。
- **合并检验**：合并检验的检验单（`BMERGECHECKFLAG=1`）由 U8 按合并明细（`QMMergeCheckDetail`）逐条生成处理单，一张检验单可以有多张处理单：每张的 `BMERGECHECKFLAG=1`、`MERGECHECKAUTOID` 指向一条明细、`FSUMQUANTITY` 等于该明细的 `FDISQUANTITY`；不良品处理标记 `BREJFLAG` 写在明细上，只生成了部分明细时检验单的 `BREJFLAG` 可能仍为 0。U8 产品处理单参照的是视图 `QM_QPROMergeDetail4Rej`（来料是 `QM_MergeDetail4Rej`）：每条合并明细一行（`AUTOID` 是明细 `AUTOID`，非合并检验为 0），不良数量、`BREJFLAG`、来源、生产订单、报检部门等列取明细；U8 生成的处理单这些表头列与该明细一致，表体部门是该明细的报检部门。无界面调用：从该视图按 `ID`、`AUTOID` 取一行交给 `AddVoucherByRef`，它带出的 `BMERGECHECKFLAG`（文本 `True`）、`MERGECHECKAUTOID`、`UFTS`（明细的）原样保留再 `AddVoucher`，U8 就按明细登记 `BREJFLAG`；不要改写这几列：把 `UFTS` 换成检验单的，处理单只登记到检验单，明细的标记仍为 0（实测）；U8 判断合并检验时拿 `BMERGECHECKFLAG` 与文本 `True` 比。来料、产品两边的生单、删除已实测，删除后明细的 `BREJFLAG` 回到 0；产品一侧另实测经审批流审核、弃审。 视图 `QM_QProCheckMergeDetailB` 的 `PU_CBCLOSER` 按 `SOURCEAUTOID` 关联到货单行，而产品检验的 `SOURCEAUTOID` 是生产订单行，编号相同时会取到无关到货行的关闭人；桥对产品合并明细改取 `mom_orderdetail.CloseUser`，同单张检验的视图 `QM_QPROCHECKB`。
- **档案**：`QMSCRAPDISPOSE` 标准有 `Sys01` 拒收（流程 0）到 `Sys13`，可能另有自定义项（如升级，流程 2）。`Reason` 里可能没有质量管理类原因，可经 `archives/create`（`archive=reason`）建一条。

### 其他报检单、其他检验单

其他报检单（QM11，VT 361，卡片 `QM_QOthInspect`）、其他检验单（QM15，VT 365，卡片 `QM_QOthCheck`）与来料 / 产品报检单、检验单同表（按 `CVOUCHTYPE` 区分），`CCHECKTYPECODE=OTH`，没有来源单据（来源列为 NULL）、审批流和出入库单。检验单 `INSPECTID` / `INSPECTAUTOID` 指向报检单和表体行。

- **组件**：`UFQMCo.clsOtherInspectVoucherCO`、`UFQMCo.clsOtherCheckVoucherCO`，接口同不良品处理单（没有 `Init(login, conn, bOutTrans)` 和 `VoucherOperate`）：`GetVtidList`、`GetVTID(login, VT, 0, vo, False)`、`InitByXml`、`AddNewVoucher`、`AddVoucher`、`GetTheVoucher` + `AuditVoucher` / `UnAuditVoucher` / `DelVoucher`。其他报检单组件只有 `LoadTemp`（桥只设它为 True）；其他检验单组件另设 `bOutAuth=True`、`bOutTrans=False`，并有 `AddVoucherByRef(cnn, vo, rst, [login])`。可选尾参数桥不传。保存、审核、弃审、删除都在 U8 自己的连接上提交。
- **空白 DOM**：视图 `QM_QOthInspectB/T`、`QM_QOthCheckB/T`（`…B` 表头、`…T` 表体）。属性名照 `voucheritems.FieldName` 的原样大小写。
- **其他报检单新增**（`vouchers/create`）：表头 `CVOUCHTYPE` QM11、`IVTID` 361、`CCHECKTYPECODE` OTH、`DDATE`、`CTIME`、`CINSPECTDEPCODE`、`CMAKER`（操作员姓名）、自定义项；表体 `CINVCODE`、`FQUANTITY`、`ITESTSTYLE`、`IORDERTYPE` / `BEXIGENCY` 0，存货有换算时 `CUNITID` + `FCHANGRATE` + `FNUM`。U8 可能把桥取的单号顺延一位（审计记「U8 换了单号」），桥按调用前最大 ID 与操作员回读。`QM.bOtherInspectAutoVerify` 为 True 时 U8 客户端保存即审核，`AddVoucher` 却不审；桥在选项为 True、操作员有审核权限（`QM02060105`）时保存后补审核，失败不改变新增结果（200 带 `id`、`code` 和 `auto_verify_error`，之后用 `vouchers/verify` 补审）。失败的新增是否留下半截数据未验证。
- **其他检验单生单**：`AddNewVoucher` 后（`QmOthSpec.CheckByRef` 为真时）用客户端游标打开列表视图 `select * from QM_QOTHINSPECTLIST where AUTOID=? and ID=?` 交给 `AddVoucherByRef` 带入（不能用只有表体的 `QM_QOthInspectT`），再按来料检验单的字段集改写表头和检验项目（检验部门 `CDEPCODE` 缺省取检验员的所属部门，不用报检部门；`CINSPECTPERSON` = 报检单制单人；`ISWFCONTROLLED` / `IVERIFYSTATE` / `IVERIFYSTATENEW` 0）。有的账套上 `AddVoucherByRef` 报「单据体行不存在！」，桥遇到这一句就重新 `AddNewVoucher`、表头表体全由桥填。U8 不写报检单行的 `FSUMCHECKQTY`；「已检」是行 `BFLAG=1`，未检可能是 NULL。
- **审核**：其他检验单 `IVERIFYSTATE` 随审核置 1（`IsWfControlled`、`iVerifyStateNew` 恒为 0）；其他报检单表没有 `IVERIFYSTATE` 列，但 VO 组件能审核、弃审。两者桥都开放 `vouchers/verify`（报检单弃审要求还没有其他检验单）；删除已审核的先 `UnAuditVoucher`。
- **功能 id**（`UA_Auth`）：其他报检单查询 `QM02060101`、新增 `QM02060103`、删除 `QM02060104`、审核 `QM02060105`、弃审 `QM02060107`；其他检验单查询 `QM02060201`、新增 `QM02060203`、删除 `QM02060204`、审核 `QM02060205`、弃审 `QM02060207`。

### 质检单修改

来料检验单（QM03）、产品检验单（QM04）、其他检验单（QM15）、其他报检单（QM11）的修改（`vouchers/update`，桥 `QmEdit` / `QmOthEdit`），登录子系统 `QM`。产品报检单（QM02）和来料报检单不开放修改。

- **QM03 / QM04**：`clsArrCheckCO` / `clsProCheckCO` 的 `Init(login, conn, False)` → 从 `QM_QARRCHECKB/T`（`QM_QPROCHECKB/T`）按 `ID` 读出 DOM（保留 `UFTS`）→ 表头 `editprop=M` 并改字段 → `VoucherOperate(头, 体, "update", "", ID)`。U8 盖修改人 `CMODIFIER`（操作员姓名）、换 `UFTS`，并**自己提交**（外层事务回滚撤不掉），所以不包 `CoTrans`，预演只做校验。读出的视图不带 `chdefine11`–`16`，而保存时按模板核对必输，桥把 `QMCHECKVOUCHER_extradefine` 上的已有值按模板字段名照抄进表头，请求改了的以请求为准。
- **QM15**：`clsOtherCheckVoucherCO`（同上节的前奏），`GetTheVoucher` 后改 `vo.domHead` / `vo.domBody`（表头 `editprop=M`）→ `vo.InitByXml` → **`UpdateVoucher(login, vo)` {0,1}**，自己提交，盖 `CMODIFIER`、换 `UFTS`。`ModifyVoucher` 返回 true 但什么也不改，不要用。
- **QM11**：`clsOtherInspectVoucherCO`，同样 `UpdateVoucher`。U8 **接受修改已审核的其他报检单**，也**不盖** `CMODIFIER`，闸门全部由桥做（已审核 409，先弃审；已有其他检验单 409）。
- **闸门**（调用前）：QM03 / QM04 `IsWfControlled=1` 且（`iVerifyStateNew<>0` 或已有 `CVERIFIER`）409 `workflow_enabled`（受控、已提交、未审核的另按下条「审批中修改」放行）；已审核 409（QM15 先经 `vouchers/verify` 弃审，桥不自动弃审）；已入库（`FSUMQUANTITY`、入库行 `iCheckIdBaks`）、已生成不良品处理单（`BREJFLAG`、`QMREJECTVOUCHER.CHECKID`）409。
- **审批中修改（QM03 / QM04）**：受控、已提交（`iVerifyStateNew<>0`）、未审核时，`Init` 之后先 `GetTheVoucher(login, VO, id)` {0,1}（`VO` 用 `UFQMVOCom.clsVoucherVO`），再 `UFQMCo.clsCommon.bVerifyCanModify(login, "QM03"|"QM04", VO, err, 功能 id)` {0,2,3}（来料 `QM02010211`、产品 `QM02020211`），为 True 再 `ReEditVoucher(login, VO)` {0,1}，之后同样 `VoucherOperate(…, "update", …)`。**实测 `bVerifyCanModify` 在无界面下对不是待办人的操作员也返回 True**，所以桥自己查（只读）：①功能 id；②审批流实例（`WF_ActiveFlow` 按 `VoucherType`、`VoucherId`，只取在途的 `FlagCode=0`；已结束、终止的单据不走本路径，仍 409 `workflow_enabled`）的 `PDID` 关联 `Table_WorkFlowRelease.PDID`，其 `bModifyBizData` 为 1（`Table_Task.cProcID` 不是 `PDID`，待办任务靠 `cProcInstID` = `WF_ActiveFlow.PIID` 关联流程）；③`Table_Task` 里该单据 `cTK_State=0` 且 `cUserID`（人员编码）是操作员所属人员的待办（任务类型 1 审批、4 弃审后重审、5 退回后重新提交；2、3 是通知类不算），且任务属于在途实例（`cProcInstID` = `WF_ActiveFlow.PIID`、`FlagCode=0`）。修改不改 `iVerifyStateNew`、不动待办任务，桥保存后回读核对。测试账套 QM03 / QM04 的已发布流程均 `bModifyBizData=1`。
- **数量**：不改检验数量 `FQUANTITY`（U8 的修改不回写报检单累计）。合格 / 让步 / 不良之和按已有 `FQUANTITY` 核对；有辅计量时件数按单据换算率同时写。
- **让步接收原因**：`CREASONCODE` 是「让步接收原因」。QM15 带原因而没有让步数量 `FCONQUANTIY` 时修改能保存，但审核报「没有'让步接收数量'，'让步接收原因'不能填写！」，所以桥对 QM15 调用前 400；QM03 / QM04 只在单据模板把 `CREASONCODE` 设为必输时要求「有让步数量必须有原因」。
- **让步接收核准人**：有让步数量时 U8 可能要求「让步接收核准人」。模板（VT 353 / 354，表头）里核准人编码是 `CYIELDERCODE`（人员编码）、姓名 `CYIELDERNAME`、核准日期 `DYIELDDATE`。核准人是模板固有字段，不在表头扩展自定义项里。桥（`QmYield`）：修改和生单都收 `cyieldercode` / `dyielddate`，按人员档案写姓名，日期缺省取单据日期或登录日期；产品检验单让步数量大于 0 而没有核准人（请求或单据上已有）时 400，来料检验单在模板把核准人设为必输时同样 400，否则交给 U8 判断。让步数量改回 0 时不清这三列。
- **回读**：`UFTS` 变了、请求字段都读到、报检单行 `FSUMCHECKQTY` / `BFLAG` 没变才算成功；`UFTS` 没变 409（U8 原文），否则 504 `outcome_unknown`。
- **QM02 不开放修改**：`clsProInspectCO` 的 `VoucherOperate(…, "update", …)` 都失败且不写入：表体行不标 `editprop` 时「表体行数必须大于0行！」，标 `editprop=M`（即使不改字段）时「更新发退货报检单失败！」。QM02 上的 `CMODIFIER` 是保存即审核时盖的，不代表真实修改。来料、产品报检单只开放单独弃审（`vouchers/verify action=unverify`，即 `unconfirm`）。
- **功能 id**：修改与新增、保存同一个 id（来料检验单 `QM02010203`、产品检验单 `QM02020203`、其他检验单 `QM02060203`、其他报检单 `QM02060103`），见 UFMeta `AA_FormButtonAuths` 里 `cButtonKey='Modify'`（卡片 `QM_QM020102_Doc`、`QM_QM020202_Doc`、`QM_QM020602_Doc`、`QM_QM020601_Doc`；`QmEditReq.Auth`）。

## 13. SQL

- 列表：`TOP (?)` 带整数参数；日期参数 `CONVERT(date, ?, 23)`；rowversion 输出 `CONVERT(varchar(20), CONVERT(bigint, ufts))`，比较 `CONVERT(binary(8), CONVERT(bigint, ?))`；水位 `CONVERT(bigint, MIN_ACTIVE_ROWVERSION()) - 1` 在查询前取。
- 现存量 `CurrentStock.fAvaQuantity` U8 通常不填。U8 自己的可用量公式（`ST_GetStockFormula`）：整行冻结（`bStopFlag` 或 `bGSPStop`）为 0，否则 `iQuantity − fStopQuantity`；待入、调拨待入、待出、调拨待出只在库存选项 `bNormalOn*`（非批次）/ `bBatchOn*`（批次）为 True 时计入。
- 聚合子查询不要引用外层查询的列，否则 SQL Server 报 8124。相关条件写在子查询的 `WHERE` 里。
- 销售发票复核后又弃复时，发货行的已复核开票数量 `fVeriBillQty` 有时不会被触发器减回去；比较时加 `0.000001` 容差，并只统计已复核发票。

### 经营管理报表的取数

- 销售发票复核人是 `SaleBillVouch.cChecker`（统计已复核收入看它）；`cVerifier` 是应收审核人。
- 销售成本取存货核算明细 `IA_Subsidiary` 的 `iAOutPrice`（不是 `iOutCost`）、数量 `iAOutQuantity`，条件 `bSale=1`、`bRdFlag=0`。成本按什么单据结转由存货核算选项 `bSaleType` 决定（销售出库单、发出商品、销售发票），对应的单据类型（`cVouType`）不同，如 `32`、`3201`，但都带 `bSale=1`，所以按标志取、不按类型列举。出入库调整单对销售成本的调整行（`bSale=1`、`bRdFlag=1`）不计入。核算明细上没有业务员、部门时取对应销售出库单表头的。
- 应收票据 `AP_Note`（`cFlag='AR'`）：未结的判断是余额 `iRAmount` 不为 0（U8 的结算、贴现、背书、退回都会把它减到 0），本币余额是 `iRAmount_Local`。往来单位取 `cDwCode`，为空时取 `cEndorser`（出票单位可能只记在 `cEndorser` 上）。数据权限和名称都按这个单位。
- 会计期间的起止日期在 `UFSYSTEM..UA_Period`（`cAcc_Id`、`iYear`、`iId`，排除 `bIsDelete=1`）；专用 SQL 登录读不到系统库时（错误 229、208、916、4060）按自然月，并给提醒。
- 数据水位：`GL_accvouch` 没有 rowversion，按本年度凭证的行数、已记账和作废行数、分录内容校验和 `CHECKSUM_AGG(BINARY_CHECKSUM(i_id, ccode, iperiod, md, mc, ibook, iflag))`、整表 `MAX(i_id)` 判断有没有变化（只改辅助项或摘要的修改不改变水位），并附登录操作员的权限指纹 `perm_fingerprint`，权限变了缓存键也变。

### 按显示模板读取（`vouchers/view`）

- 模板：卡片号与 `meta/fields` 同一张登记表。表头显示视图有模板号列（`IVTID`，质量、销售、采购单据；`VT_ID`，库存、应收应付单据）、值大于 0、且在 `vouchertemplates_lang` 里属于本卡片时用单据自己的模板，否则用卡片的缺省显示模板 `vouchers.DEF_ID`；自己的模板没有可见项时退到缺省模板。`vt_name` 是 `vouchertemplates_lang`（简体中文）的模板名。
- 字段：模板行 `voucheritems` 里 `ShowIt=1` 的项，表头 `CardSection='T'`，表体 `'B'`。标签依次取 `voucheritems_lang`（简体中文）、`voucheritems.carditemname`。自定义项（表头项按「单据头」、表体项按「单据体」、批次属性按「批次属性」，字段名对 `UserDef_Base.cDicDbName`）的设置名称取 `UserDef_Lang`（zh-CN）；模板标题改过的照用模板标题。口令类列名跳过。
- 顺序：表头先按纵坐标 `COY` 分行（与该行第一项相差不超过 150 缇算同一行），行内按横坐标 `COX`，再按 `TabIndex`；`TabIndex` 只是焦点顺序，与版面不一致，不用它排行。表体项的 `COY` 是列号，相同时按 `TabIndex`、`COX`。
- 值：表头取自 `vouchers.BTQName`、表体取自 `vouchers.BWQName`，按卡片主键 `vouchers.VchTblPrimarykeyNames` 过滤；表体与表头相连的列取 `vouchers.BodyFKName`，没有时用同一主键列。表头另加 `vouchers.cDefWhere`：只含该视图的列名、少数关键字（`and`、`or`、`not`、`null`、`is`、`in`、`like`、`between`）、单引号常量、数字和比较符，括号配对、列名后面不紧跟括号时才加，否则不加。同一张表头表分几个类型的单据（收付款单、应收应付单、质量单据、形态转换等），先在表头表上按本类型的列表条件核对，不属于本类型时 404。表体行按该类型的表体行主键升序，否则按表体表的标识列，再否则按 `autoid`。视图名、列名只来自 U8 元数据，只收字母、数字和下划线，加方括号拼进 SQL；值都走参数。
- 枚举取自 `AA_Enum`（zh-CN）：按 `EnumCode` 找 `EnumName`，`bit` 列的编码可以是 `1` / `0` 或 `True` / `False`。
- `code` 取 `vouchers.ReceiptNOFieldName` 的表头部分，视图里没有时取该类型的单号列。
- 只查数据库，不调用 U8 业务组件。

## 14. 事务行为汇总

| 组件 | 在请求连接的事务里能回滚吗 |
| --- | --- |
| 销售、采购、库存 CO 的保存、审核、删除、关闭 | 能。但采购 `VoucherSave2` 有时会自行提交 |
| UFAPBO `SaveVouch`、`Sign`、`CancelSign`、`DeleteVouch` | 能；单号记录不退 |
| UFAPBO `clsPub_AP.Sign_PurBill`、`CancelSign_PurBill`（`Init` 传请求连接） | 能（采购、销售发票均已实测） |
| 档案导入组件（`U8SrvTrans.IClsCommon` 等） | 不能，自己提交 |
| 生产制造 .NET 组件（`MoOrderU8`：生产订单新增、修改、审核、弃审、删除） | 不在请求连接的 `CoTrans` 里；桥以 `TransactionCreator`（`MoU8Ctx.InTransaction`）自包事务，提交前拒绝整笔回滚 |
| 物料清单 .NET 组件（`BomU8`：新增、修改、删除、审核、弃审） | 不在请求连接的 `CoTrans` 里；新增、修改、删除由桥以 `TransactionCreator`（`MoU8Ctx.InTransaction`）自包事务，审核、弃审由组件自行开启 `RequiresNew` 事务 |
| 质量管理卡片组件 `VoucherOperate`（报检单新增） | 能。失败的新增不回滚会留下来源累计报检数 |
| 质量管理卡片组件 `VoucherOperate`（检验单新增、修改、删除；报检单删除、弃审） | 不能，自己提交（修改时调用后 `@@TRANCOUNT` 为 1，但回滚撤不掉） |
| 不良品处理单组件 `AddVoucher`、`UpdateVoucher`、`AuditVoucher`、`UnAuditVoucher`、`DelVoucher` | 不能，在 U8 自己的连接上提交 |
| 其他报检单、其他检验单组件（同族 VO 接口）`AddVoucher`、`AuditVoucher`、`UnAuditVoucher`、`DelVoucher`、`UpdateVoucher` | 不能，按同族组件不包事务；`UpdateVoucher` 实测自己提交 |
| 采购结算 `VoucherCO_PU.CheckSettle`、`bRdBVAutoSettle`、结算单 `Delete` | 能（`bOutTrans=true`） |
| 采购手工结算（与 U8 界面执行的 SQL 一致：`INSERT` + `PU_GetID` + `PU_SettleWriteBKRDS`） | 能（都在请求连接的事务里） |
| 销售 CO 退货申请单（VT 34）的 `Save`、`Delete`、`VerifyVouch` | 不能：转给 .NET 的 `SaVoucherService` 自己开、提交事务，不看 `bManualTrans` |
| 销售 CO 退货申请单（VT 34）的 `OrderClose` | 能（在请求连接的事务里） |
| 销售 CO 红冲蓝字发票 `GetNegaVouchData` + `Save` | 能（同其他销售发票） |
| 总账记账（`BalanceRule.VouchPostAll`，桥外包 `TransactionScope`） | 能（见「记账」） |
| 总账取消记账（桥按记账公式反做的 SQL） | 能（一个事务，锁同记账） |
| 审批代理、`UFLTMService` | 自己开连接和事务 |

`UFSystem` 里的登录记录、主键计数（`UA_Identity`）和开放接口令牌行不在账套库里，恢复账套库备份还原不了它们，只会留下主键断号。

## 15. 与 U8 客户端行为的对照

以下行为已用 U8 自己的组件或接口对照：

- **他人锁定的销售订单**：U8 销售组件 `VoucherCO_Sa.VerifyVouch` 不看锁定人，他人锁定的订单照样审核成功；锁定只由 U8 界面和本桥的闸门执行（桥对他人锁定的单据修改、删除、审核一律 409）。
- **应收单给定单号（未验证）**：预演组合新增 `ar_bill` 时桥在表头 DOM 给 `cVouchID`（`PREVIEW` 加六个字母），`SaveVouch` 是否照用、是否仍推进 `VoucherHistory` 未实测，由用例 `arap-voucher-invoice-bill` 核对；桥按保存前后的 `VoucherHistory` 和库里存下的单号决定是否提醒 `number_may_skip`，两者有一样对不上或读不全就提醒。
- **其他应收单编号**：经 `vouchers/create` 新建的 `ar_bill` 单号是 `YS` + 单据日期 + 4 位流水（与 `VoucherNumber` 卡片 R0 的规则一致），`VoucherHistory` 的流水同步加一（`cSeed` 为空即按全局流水，不按日期重排），与 U8 卡片界面取号同源。
- **汇率导入的登录子系统**：`AS`、`GL` 登录均可写入，年度取登录年度（见「币种、凭证类别、会计科目、汇率」）。
- **信用检查**：打开信用控制后保存销售订单时 U8 自己检查并拒绝（「信用检查不通过」）；信用余额表未重算时只按本单金额比较（见 [客户信用](ref/reports/arap.md#customer_credit)）。
- **设置指纹与单据画像**：`GET meta/settings_fingerprint` 在只读连接上读取 12 个 U8 元数据/设置分块：两个结构分块（`sys.views` 参照视图列、`sys.tables` 扩展自定义列）和十个表分块（`voucheritems_base` 默认模板、`voucheritems_lang` 公式与标题、`vouchers` 单据默认模板指向、`sa_voucherfieldconfig`、`SA_ReferFillConfig`、`SA_VoucherCellCheck`、`SA_FieldExch`、`AccInformation` 桥读取的选项、`AA_Agreement`、`Bank` 仅 `cBCode`/`bBFlag`）。表分块读该表的全部可读列（`sys.columns`，排除计算列和时间戳列），所有标识符加方括号（`checkpoint` 等保留字不能裸写），主键取 `sys.indexes`；每个分块各自读取，失败的只报简短原因。哈希按规范行转储计算 SHA-256。`POST meta/parity_profile` 在 SQL Server 上按 `ISDATE`/`CONVERT`（兼容 SQL Server 2008 R2，不用 `TRY_CONVERT`）规整并聚合参照视图与目标表交集列；运行时 `CopyInto` 只跳过 `own`（`SAME ≤ 1%`）列，`mixed` 照搬，受保护的列（P01–P07、`SaleCredit` / `SaleBank` / `SaleOutLink` / `SaleTaxFlag` 读写的列、表头键与标识列、数量金额列、自定义项族）永不跳过；画像差异仅作告警输出，在提交之后计算。

## 16. 账套复制与维护（UFSystem 与备份恢复）

- **无命令行引入接口**：U8 的「账套输出 / 账套引入」位于 VB6 界面程序 `Admin.exe`（无 COM 注册、无命令行参数、无 `UFSystem` 存储过程）。界面输出会在来源 `UFDATA` 内写入 `*_Ex` 快照表，且改号时做简单字符串替换（若源账套号与年份数字重叠会拼错库名）。
- **T-SQL 复现最小集合与版本化清单**：创建一个可登录、可测试的副本账套只需 2 个数据库（`UFDATA_<target>_<beginYear>`、`UFMeta_<target>`）与 6 张 `UFSystem` 表：`UA_Account`（`cAcc_Path` 为父目录 `dataRoot\`）、`UA_AccountDatabase`、`UA_Period`、`UA_Account_sub`（与 U8 引入一致排除 `cSub_Id='PP'`，且条件对 NULL 安全）、`UA_Identity`、`UA_HoldAuth`；`UA_Message`、`UA_Log` 及 `UFDATA` 内 `*_Ex` 表的改写均非运行必需。全部表名、账套列、排除规则与命名模式集中保存在内嵌数据文件 `co/bridge/res/account-copy.json`。
- **`COPY_ONLY`、`RESTORE FILELISTONLY` 与 `UA_Identity` 采样时序**：对来源账套只执行 `BACKUP DATABASE ... WITH COPY_ONLY, CHECKSUM, COMPRESSION, INIT`（不破坏 U8 夜间备份链、不向来源库写任何表），备份完成后立即采样 `UA_Identity`（确保目标计数器不低于备份镜像内的最大主键），并按 `RESTORE FILELISTONLY` 从备份头读取实际逻辑文件与类型后执行不带 `REPLACE` 的 `RESTORE WITH MOVE`。
- **触发器与同批 `@@ROWCOUNT` 捕获**：`UFSystem` 上这组账套维护触及的表里，唯一触发器是 `UA_HoldAuth` 上的 `TR_UA_HoldAuth_Timestamp`（`FOR INSERT,UPDATE,DELETE`；正文为 `SET NOCOUNT ON; UPDATE AA_Timestamp SET dChangeDate=GETDATE() WHERE cTableName=N'UA_HoldAuth'; SET NOCOUNT OFF`）。尽管当前触发器自带 `SET NOCOUNT ON` 不会抬高 `ExecuteNonQuery` 返回值，桥仍统一采用同批 `SET NOCOUNT ON; <单条已校验 DML>; SELECT CAST(@@ROWCOUNT AS bigint);` 直接捕获该条 DML 的真实 `@@ROWCOUNT`，且所有分批删除均设硬性批数上限 `ceil(expected / batchSize) + 1`（超限即回滚并报 409 `rowcount_mismatch`），免疫触发器变化。
- **为何以目标字面量过滤 + 精确 `@@ROWCOUNT` 替代非目标行全局指纹**：在生产业务时段对 `UA_Identity`、`UA_Message`、`ua_Task_Common` 等表做非目标行全表 `CHECKSUM_AGG` 会与正常生产单据保存和登录发生误报，而对非目标行或上万行目标权限全量加 `UPDLOCK` 会阻塞登录或触发 `>= 5000` 行表级锁升级。改为单事务内：所有 `UFSystem` 写入经共享严格词法器 `SqlLexer`（正确切分方括号 `]]` 与双引号 `""` 转义标识符，拒绝注释与多语句）与语法守卫 `AccountSqlGuard` 严格校验单条语句及 `INSERT…SELECT` 尾部，强制限定字面量 `N'<target>'`——非目标行即靠每条 DML 的字面量目标过滤保证不受触碰。事务内仅对小型核心表加 `ROWLOCK, UPDLOCK`，对 `UA_HoldAuth` 与运行期表不做全量 `UPDLOCK` 扫描；`master` 上的事务级排他应用锁（`sp_getapplock`，`LockOwner='Transaction'`）**仅串行化桥自身的维护事务**，并不阻挡 U8（`Admin.exe`、登录写 `UA_Task`/`UA_Message`），若目标行在维护期间被 U8 并发修改，逐句同批 `SELECT @@ROWCOUNT` 与提交前目标行最终计数校验会立即发现并回滚（fail-closed）。`UA_HoldAuth` 与超出批大小的运行期表均按 `< 5000` 行分批 `WITH (ROWLOCK)` 删除。
- **收编证明与创建证明授权清理**：收编已有测试账套（`accounts/adopt`）须由 `msdb.dbo.restorehistory` 联查 `msdb.dbo.backupset` 证明目标 `UFDATA` 最近一次完整还原来自另一个不同数据库的备份且与请求来源一致，且先写入标记表再执行 `UFSystem` 改名（改名失败则撤回标记）。`copy` 任务仅在单库 `RESTORE` 成功后读取并持久化 `database_id`、`create_date` 与 `restore_history_id` 作为创建证明，`UFSystem` 注册标记仅在事务提交成功后置位；一旦事务已尝试提交或已登记提交，失败自动清理即跳过删库，避免留下无库注册。失败/中断任务仅按创建证明核对一致的对象授权清理（绝不按库名授权；若 `msdb` 还原历史已被例行清理但 `database_id` 与 `create_date` 均匹配，仍放行清理并在结果中回报 `msdb_restore_history_missing`），已成功或已清理任务及 `refresh` 任务均不能授权 `accounts/cleanup`。
- **为何不以 `UFSystem` 备份作为回退手段**：恢复旧的 `UFSystem` 备份会把备份之后其他正式账套推进的 `UA_Identity`、密码、权限和日志一并回退，导致生产单据主键重复。回退测试账套只应按目标账套号定向删除 `UFSystem` 注册行（含 `UA_Message`、`UA_SupAuths`、`ua_Task_Common`、`UA_UserExtendAuth`、`UA_FlowItems`、`UA_FlowLines`、`UA_Log` 等运行期表）再删目标两库。`UA_Log`（登录日志）经外键 `cAcc_Id` 引用 `UA_Account`，账套登录过就有行，不先删则删除 `UA_Account` 报外键冲突；它按账套号有索引，量大（单个测试通道数万行），按批删除避免锁升级阻塞登录（每条语句 < 5000 行，不触发按条数升级；整笔事务持有的行锁约为行数 × 索引数，数万行时仅几十 MB 锁内存，远低于按内存升级的阈值）。列为 `nvarchar(3)`，与 `N'<target>'` 比较无隐式转换，走 `cAcc_Id` 索引；无外键子表。
- **测试账套显示名称与前缀约束**：U8 登录账套列表、企业应用平台标题与系统管理均只读取 `UFSystem.dbo.UA_Account.cAcc_Name`（实测目录定义 `nvarchar(40)`，`max_length=80` 字节；`UA_Account_sub` 无名称列，`UFDATA` 内 `AccInformation` 不保存账套名）。桥将默认模板 `{prefix}{target} {sourceName}`、长度上限 `40` 与列清单/角色列固化在 `res/account-copy.json`（运行期强制以该列清单约束目录可写列），并在 `copy` / `refresh` / `adopt` 的 `UFSystem` 事务内写入后、提交前回读校验名称以 `accountOps.namePrefix` 开头，不符即回滚。
- **维护连接与 U8 系统管理同源**：U8 系统管理（`Admin.exe`）执行建账 / 输出 / 引入时直接使用 U8 应用服务器配置的数据库登录（`sa`）。桥不另配独立维护密码文件，统一由 `AccConnStore.ResolveServerConn` 按种子优先级（`sql.json` → 指定账套最近登录 → 进程内其他已登录账套）切换至 `master` 库，并在任务受理前同步探测 `IS_SRVROLEMEMBER('sysadmin') = 1`：若 `sql.json` 登录权限不足会自动跳过并沿用后续具备 `sysadmin` 的 U8 登录种子；无可用种子返回 503 `unavailable`（提示「需先有一次 U8 登录」），无 `sysadmin` 种子同步返回 503 `unavailable`。



### 大行数写入实测耗时与超时缩放（`LineCap`）

- **桥侧经真实路径实测耗时（测试账套，含 U8 登录与提交）**：
  - `other_in`（其他入库单）300 行：新增预演 5.2 s（端到端 12.7 s）、新增 2.7 s（端到端 9.9 s）、全量改 300 行数量 6.6 s（端到端 14.4 s）、删除 1.1 s（端到端 8.0 s）。
  - `other_in` 500 行：新增预演 4.5 s（端到端 12.0 s）、新增 4.5 s（端到端 12.4 s）、全量改 500 行数量 14.0 s（端到端 21.2 s）、删除 1.4 s（端到端 8.5 s）。
  - `transfer_request`（调拨申请单）500 行新增 7.0 s、审核 1.1 s；参照生成 `transfer`（调拨单）500 行：生单预演 12.5 s（端到端 20.2 s）、生单提交 9.7 s（端到端 17.2 s）、删除 4.3 s（端到端 11.7 s）。
- **超时与组合写入保护**：当请求 `lines` / `line_ids` 超过 200 行时，桥在 `LineCap.ScaleStart` 中**保持 HTTP 等待 `WorkItem.WaitMs` 为 75 秒不变**（始终严格小于 API 允许的最低 80 秒超时，启动与自检锁定该不变量），仅通过 `WorkItem.ExtraStartMs` 按 `(count - 200) × 30 ms` 提高写入起跑余量 `MinStartMs`（例如 500 行时 `MinStartMs = 39 s`；2000 行时封顶在 70 s，保留 5 s 排队预算），排队过久时拒绝起跑返回可重试的 503 `busy_timeout`，避免 U8 已提交后 HTTP 先 504 `outcome_unknown`。同时，`ComposeGuard.CheckWaitMs` 对超过 200 行的单据步骤返回专用拒绝 400 `not_composable`「超过 200 行的单据不能参与组合写入」，不会撞上 20 s `composeMaxMs`。
- **行上限归属**：`LineCap`（配置项 `maxLines`，缺省 500，范围 1–2000）为唯一真源，全部常规单据族（销售、采购、库存、关闭、应收应付、BOM、质量、生产订单参照生单、预演预览与 `arap/voucher` 的 `income_accounts` / `line_digests`）均统一跟随 `LineCap`，`meta.features.max_lines` 报告生效值，`meta` 各类型的 `lines_max` 如实上报实际生效上限；采购手工结算按 U8 选项 `PU.iSettleLoadRowCount`（出厂 400，最多 2000，登录后检查，`meta` 报出厂值）；桥内部读一张单据的全部明细用 `LineCap.QueryLines`，超过 2000 行 409 `state_mismatch`，不截断。固定上限仅限组合写入 200（一个事务持锁时间）、税额拆分修正 200（同一事务逐行更新）、生产订单新增与修改 50、产成品入库参照合并检验 20、检验单参照报检单 1、总账手工凭证分录 2–200（应收应付制单与处理制单上限 1000）以及多来源发票 `sources` 张数 200。API（`U8CO_MAX_LINES`，启动校验 1–2000 并在与桥 `maxLines` 不一致时记警告）与桥同步；客户端不做通用行数上限拦截。

### 库存已有行货位改写、盘点单 / 期初修改与档案写入实测补充

- **已有行改货位（`01`/`08`/`09`/`32`/`34` 实测）**：
  - 单货位行改写 `cposition`（`P_A -> P_B`）或改为空串 `""` 清空（以及 `position_clear` 后重新指定），U8 `USERPCO.VoucherCO.Update` 同步更新 `RdRecords*`、`InvPosition` 与 `InvPositionSum`。实测 `InvPosition` 按 `(RdID, cVouchType, RdsID)` 归属本单，入库（`01`/`08`/`34`）`bRdFlag=1`、出库（`09`/`32`）`bRdFlag=0`、`iQuantity` 均存正数；`InvPositionSum` 无 `RdID` 且 `InvPosition` 上无触发器，由 `VoucherCO.Update` 维护全局货位结存。
  - **出库单（`09` / `32`）与期初（`34`）改货位**：目标货位有存量时 `09`、`32` 与 `34` 均成功改写并同步更新 `InvPosition` / `InvPositionSum`；目标货位无存量时 `09` / `32` 被 U8 拒绝并返回 409 `u8_rejected`：「仓库[...]存货[...]的货位[...]不允许零出库!」，台账不变。入库单（`08`）移出货位会导致原货位结存为负时同样被 U8 拒绝「不允许零出库!」。
  - **多货位行（`InvPosition` > 1 条）**：实测 `USERPCO.VoucherCO.Update` 拒绝返回 `false`：「存货[...]已经指定了多条货位,不能修改！」（用表体 `cPosition` 改货位时）；桥在调用前即拒绝 409，改用 `positions`。
  - **有货位行改数量与写后回读**：实测 `Update` 接受增加数量与改单价/金额，但拒绝缩减数量：「存货(...)数量小于已指定货位的数量(...),请先修改该存货的货位数量.」；桥在有货位行上只允许改 `cposition`、项目、`cbmemo` 和自定义项。提交前 `StockPosVerify` **只核对本单在 `InvPosition` 中拥有的行**（`RdID + cVouchType`，校验每条改货位行的仓库、存货、货位、数量与 `bRdFlag`，以及整单含同一请求内 `op=add` 写入同货位的新行在内的汇总增量），不比对全局 `InvPositionSum`，避免并发过账误报 409；不符回滚 409 `u8_rejected`。
- **一行多货位（`01`/`08`/`09`/`11`/`32` 实测）**：
  - 写入用 `USERPCO.VoucherCO.SavePositionByTempTable(conn, "<临时表名>", 状态, err)`，by-ref `{3}`，状态 1 修改、2 新增；数据层是 `USERPDMO.InvPostionPst.SavePosition`（同样 4 个参数）。认调用方事务。
  - 临时表列名同 `InvPosition`，另有 `iId`（自增）和 `editprop`：1 为要写的记录，-1 为要去掉的记录（`autoid` 是原记录、数量和件数取反）。组件写 `InvPosition`、`InvPositionSum`，并回写表体 `cPosition`（一个货位写该货位，多个写空串）和 `iposflag`。只装 -1 的记录即取消该行货位，其他行不动。
  - 入库、出库、红字（记录数量为负）、批次存货、固定换算率的件数都可用。出库超过货位结存返回 false：「仓库[...]存货[...]的货位[...]不允许零出库!」，此时已写了一部分，必须回滚。组件不核对各货位合计与明细行数量，由桥核对。
  - 对同一批记录再调用一次会重复写入，-1 的记录已不存在时也不报错；桥写后逐条回读。
  - 顺序：已有货位记录的行在 `Update` 之前写（数量改小时 `Update` 查已指定货位的合计），之后再回读一次；没有货位记录的已有行（可同时换存货）和新行在 `Insert` / `Update` 之后写。`Update` 的货位 DOM 是改之前装的，不影响结果；多货位行在 `Update` 后记录不变。
  - `Insert` 的货位 DOM（第 4 个参数）带行时，组件先写了记录和结存，随后报「“,”附近有语法错误。」，不能用；只有结构没有行的 DOM 会让 `Insert` 返回 true 而不保存单据，所以传空文档。
  - 交给组件的 DOM，`SelectionNamespaces` 必须含 `s`（`uuid:BDC6E3F0-6DA3-11d1-A2A3-00AA00C14882`）；缺了 `Update` 报「未设置对象变量或 With block 变量」。
- **盘点单修改（`stock_check` 实测）**：`USERPCO.VoucherCO.Update` 修改表头 `cWhCode` 时返回 `true` 但不重算各行 `iCVQuantity`；修改非批次存货的 `cCVBatch` 时 U8 拒绝「存货...没有批次管理，请不要输入批号」。U8 客户端盘点进行中尚未录入实盘的行（`iCVCQuantity IS NULL`），修改同单其他行时保持 `NULL`。桥因此拒绝变更表头 `cwhcode`（409），改批号、货位或自由项时把调整数量清 0，没给账面数量的重取。`Update` 不动调整数量：只改盘点对象时原来的 `iAdInQuantity` 等原样留在行上。
- **期初结存单新增与修改（`stock_opening`）**：
  - **新增（`USERPCO.VoucherCO.Insert("34", …)`）**：`USERPDMO.OtherInPst.Insert` 在遍历表体行时无条件执行 `rsBody.Fields("Id_1") = Head.Fields("Id")`（无容错跳过），并自行按新主键生成 `cCode`（形如 `-100000001`，`VoucherNumber` 中无卡片 `0319` 的编号规则）。`USERPCO.VoucherCO.Load("34", "1=2", …, bGetBlank=true)` 调 `OtherInPst.Load` 查 `KCQCHead` / `KCQCBody`，两视图均不含 `Id_1`，因此直接送给 `Insert("34")` 会触发 ADO 错误 3265「在对应所需名称或序数的集合中，未找到项目」。U8 自身的 `kcinit` 录入与导入均以 `select *, 0 as id_1, '' as editprop from kcinit where 1=2` 建空白 DOM（`kcinit` 涵盖 `KCQCHead` 与 `KCQCBody` 全部列），填 `editprop="A"`、`id_1="0"`、`cvouchtype="34"`、`csource="库存"`、`brdflag="1"`、`bisstqc="1"`、`bpufirst="0"`、`biafirst="0"`、`bcosting="0"`（`rdrecords34.bCosting` 为 0，新增与修改增行共用 `StockOpening.CostingFlag`）、`vt_id` 与业务列后送 `Insert("34")`；`domPosition` 传空文档，货位管理仓库由 U8 `SetDefPos` 按表体 `cPosition` 写 `InvPosition` / `InvPositionSum`。全部请求行在请求连接的单个 `CoTrans` 事务内逐行保存，提交前逐张回读核对唯一单据与单条明细（仓库、存货、数量、单价金额、批号）及 `InvPosition`（按 `RdsID = AutoID`），提交后在新连接复核并返回落库值，支持回滚预演。
  - **修改（`stock_opening` 实测）**：实测 `op=add` 新增第二行与在两行单据上 `op=delete` 删除其中一行均被 U8 接受；删除单据全部明细行被桥拒绝 400「不能删除全部明细」（不留空单）；修改表头 `cwhcode` 换仓库（不论换到货位仓还是非货位仓）均被 U8 `Update` 拒绝并抛 ADO 错误「BOF 或 EOF 中有一个是“真”……」，桥改在调用前以 409 `state_mismatch` 明确拒绝。
- **费用项目删除（`expense_item` 实测）**：实测在 `ExpenseVouchs` 或 `Ap_Vouchs` 中引用 `cExpCode` 后调用 EAI 删除，U8 `U8SrvTrans.IClsCommon`（`ArchIsUsed`）直接拒绝并返回原文：「此费用项目已经在销售管理(代垫费用单子表)中使用！不可删除！」/「此费用项目已经在应付管理(应付应收单子表)中使用！不可删除！」，桥直接透传 409 `u8_rejected`。
- **客户主要供应商（`cPrimaryVen`）与固定资产卡片列类型**：实测 U8 EAI `diffedit` 允许将 `Customer.cPrimaryVen` 设为已停用供应商；`fa_Cards.lBuildNum` / `lMachinNum` 为 `int`（非 `smallint`），`dblBuildArea` / `dblMachinW` 为 `float(53)`，桥通过 `CONVERT(decimal(28,6), col)` 回读并按十进制数值比较，避免 `varchar` 6 位有效数字 / 科学计数法误判。

## 项目额外栏目、项目分类与批次属性

- 项目结构 `fitemstructure`：`iSubItem=0` 是主表栏目，`1` 是子表栏目；`itype` 1 整数、2 实数、3 文本、4 日期、5 逻辑；`iSource=1` 表示值来自系统档案（`cTableName`、`cFieldName`）。额外栏目是项目表 `fitemss<大类>` 上的同名列，桥按表列类型写（测试账套实测新增和修改；中文列名、系统档案来源的栏目账套里没有，未实测）。
- 项目分类 `fitemss<大类>class`（`cItemCcode`、`cItemCname`、`iItemCgrade`、`bItemCend`），级次按 `fitem.crule`。EAI 的项目导入（`U8PzInsert.iFitem`）以整个大类为单位（结构和分类一起），没有单个分类的修改、删除，所以分类用受控 SQL（测试账套实测两级新增、改名、删除和上级末级标志）。
- 批次属性 `AA_BatchProperty`：U8 的「批次档案」界面（`U8Archive.dll`）经 `U8SrvTrans.IClsCommon`（`TransSrv.dll`）按 `cBatchPropertyGUID` 修改，日志进 `AA_BatchProperty_Log`（账套没启用批次属性修改记录时不写）。EAI 目录里有 `aa_batchproperty` 根标签但没有 RsXml，所以桥用界面同样的 `InitNew` → `Modify`，报文为 `<data><aa_batchproperty>…`，标签是小写列名。
  - 测试账套实测：文本属性写入、清空（空标签成 NULL）可用，`&<'"` 原样入库，没发的空自由项列不变。
  - 数值属性（`cBatchProperty1`–`5`）和日期属性（`10`）：存货启用后 `Modify` 仍回成功，但列保持 NULL；同一次请求里的文本属性照常写入。所以只开放文本属性。
  - `Modify` 只改报文里发来的列：只带 `cbatchpropertyguid` 和要改的属性时，批号、自由项和其他属性（含数值、日期列已有的值）保持原值（实测）。桥因此不发当前值打底。
- 单据保存时 U8 用存储过程 `Scm_SaveBatchProperty` 写批次属性行，存货没有启用的属性（`Inventory_Sub.bBatchPropertyN`）置空。
