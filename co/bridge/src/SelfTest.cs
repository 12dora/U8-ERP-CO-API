using System;
using System.Text;

namespace U8Co
{
    // 接口协议公布的测试向量，不是生产密钥。
    internal static class SelfTest
    {
        // 失败时指出是哪个自检方法（调用栈里最近的 *SelfTest 帧），便于在没有 U8 的机器上定位。
        static int Fail(Exception ex)
        {
            Console.Error.WriteLine("selftest 失败: " + ex.Message);
            Console.Error.WriteLine(FailedAt(ex));
            return 1;
        }

        static string FailedAt(Exception ex)
        {
            string trace = ex.StackTrace ?? "";
            foreach (string line in trace.Split('\n'))
            {
                if (line.IndexOf("SelfTest.", StringComparison.Ordinal) >= 0)
                {
                    return "位置: " + line.Trim();
                }
            }
            return "位置: 未知";
        }

        internal const string SecretHex = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
        const string MacHex = "a85c2c38ccf25d1c837ec12b0a3707ee6aa584ed7834f8eac3302f81098b6407";
        const string EncHex = "3d9103ebd3f1448ce0dab668a4ce27c51a2ff0ac0b10c90cc5c300520e3411bc";
        internal const string PasswordEnc = "Dw4NDAsKCQgHBgUEAwIBAK86wvyLgq4AmzNMoENmeZU=";
        const string Password = "测试Pass#01";
        const string BodySha = "98c5d2571d4765701ddcfc1ade19102114b4c8658a0d4b4e3596ece98084c106";
        const string Sig = "dfc80957a80e21188add47a0bea3cfc917379139105a48337f91933a43b27a3a";
        const string Ts = "1790434800";
        const string Nonce = "a1b2c3d4e5f60718293a4b5c6d7e8f90";
        const string Path = "/u8co/v1/sale-orders/verify";
        const long Now = 1790434800L;
        // 文档用地址（RFC 5737），只在自检里用。
        const string Client = "203.0.113.5";

        public static int Run()
        {
            try
            {
                RunBasics();
                RunVoucherWrites();
                RunReadsAndLedger();
                RunArapAndClose();
                Console.WriteLine("selftest 通过");
                return 0;
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        // 签名、授权、配置与生产、档案、质检等基础自检（从 Run 拆出，按领域分组控制函数长度）。
        static void RunBasics()
        {
            CheckKeys();
            CheckPassword();
            CheckSignature();
            CheckAuthorize();
            CheckRules();
            IdemSelfTest.Run();
            // 健康检查的产品版本字段（ReleaseSelfTest）。
            ReleaseSelfTest.Run();
            // 幂等台账：提交钩子、封存、status 判定表（假台账，不连库）。
            IdemMarkSelfTest.Run();
            PermSelfTest.Run();
            LicenseSelfTest.Run();
            // 密钥文件访问掩码的判定（FileAclSelfTest）。
            FileAclSelfTest.Run();
            AuditLogRetentionSelfTest.Run();
            AuditLogCompressionSelfTest.Run();
            // 兼容性自检：差异与状态规则、引用清单、配置、命令行、健康检查字段、状态 JSON、探测队列（CompatSelfTest）。
            CompatSelfTest.Run();
            // 账套维护：范围解析、配置校验、结构性保护、计划构造、UFSystem SQL 过滤断言、指纹比对、任务中断恢复（AccountOpsSelfTest）。
            AccountOpsSelfTest.Run();
            MoCreateSelfTest.Run();
            MoCreateReqSelfTest.Run();
            MoGenSelfTest.Run();
            MoUpdateSelfTest.Run();
            // 生产订单子件增删改（MoCompSelfTest）。
            MoCompSelfTest.Run();
            MoFieldsSelfTest.Run();
            BomSelfTest.Run();
            ArcGlSelfTest.Run();
            VoucherLockSelfTest.Run();
            StockMiscSelfTest.Run();
            // 币种折算、账套缺省税率与单价位数、单据模板候选（CurrencyCalcSelfTest）。
            CurrencyCalcSelfTest.Run();
            QmSelfTest.Run();
            // 不良品处理单（QmRejSelfTest）。
            QmRejSelfTest.Run();
            // 采购入库参照来料不良品处理单（StockGenRejSelfTest）。
            StockGenRejSelfTest.Run();
            StockDomPurInSelfTest.Run();
            // 红字销售出库参照退货单（StockGenSaleRedSelfTest）与事务内库存 DOM 装载（StockDomLoadSelfTest）。
            StockGen.SaleRedSelfTest();
            StockGen.SaleRowSelfTest();  // 销售出库按来源行新增：上限、分单、组装（StockGenSaleRowSelfTest）
            StockDomLoadSelfTest.Run();
            ArcPartnerSelfTest.Run();
            // 原因码档案（ArcReasonSelfTest）。
            ArcReasonSelfTest.Run();
            // 发运方式、付款条件、对照表档案（ArcContraSelfTest）；账套清单、自定义项设置读取（MetaAccountsSelfTest）。
            ArcContraSelfTest.Run();
            MetaAccountsSelfTest.Run();
            // 受控 SQL 档案写入：列校验、存货 Inventory_Sub 扩展标签、收付款协议、自定义项和客户存货对照的修改（ArcSqlWriteSelfTest）。
            ArcSqlWriteSelfTest.Run();
            // 档案列表 keys_only、end_date / disabled（ArcListExtraSelfTest）。
            ArcListExtraSelfTest.Run();
            // 票据列表 ar_note / ap_note、单张读取 notes/get（NotesReadSelfTest）。
            NotesReadSelfTest.Run();
            // 同表分两个类型的单据（发货单 / 退货单，到货单 / 采购退货单）的读取核对（VoucherScopeSelfTest）。
            VoucherScopeSelfTest.Run();
            // 新增、生单保存之后认新单：按 Save 给的主键读回单号、本类型，不按保存前的单号回查（SavedVoucherSelfTest）。
            SavedVoucherSelfTest.Run();
        }

        // 单据、报表、无来源单据、生单核对字段与写闸门 / 写入策略。
        static void RunVoucherWrites()
        {
            // 单据与经营管理报表（RunVouchersAndReports）。
            RunVouchersAndReports();
            SrcLessSelfTest.Run();
            // 到货单、采购退货单、到货拒收单新行的辅计量和自由项（PuSrcUnitSelfTest）。
            PuSrcUnitSelfTest.Run();
            // 到货单、采购退货单、到货拒收单的来源回写计划（PuMovesSelfTest）。
            PuMovesSelfTest.Run();
            // 销售订单、发货单生单的核对字段与扩展自定义项（SalePinsSelfTest）。
            SalePinsSelfTest.Run();
            // 销售发票参照多张发货单（sources）与蓝字发票表体扩展自定义项 cbdefineN（SaleInvSourcesSelfTest）。
            SaleInvSourcesSelfTest.Run();
            // 发货单参照多张销售订单（SaleGenSoSrcSelfTest）。
            SaleGenSoSrcSelfTest.Run();
            // 多来源生单的通用声明（GenSourcesSelfTest）。
            GenSourcesSelfTest.Run();
            // 采购发票、到货单生单（PuInvSelfTest）。
            PuInvSelfTest.Run();
            // 请购单的行币种与销售订单行跟踪（PuAppSelfTest）。
            PuAppSelfTest.Run();
            // 运费发票（PuInvFeeSelfTest）。
            PuInvFeeSelfTest.Run();
            // 采购订单参照请购单（PuAppGenSelfTest）。
            PuAppGenSelfTest.Run();
            // 供应商存货调价单（PuPriceSelfTest）。
            PuPriceSelfTest.Run();
            // 采购入库单、到货单参照多张来源（PuGenSourcesSelfTest）。
            PuGenSourcesSelfTest.Run();
            MfgGenSelfTest.Run();
            // 蓝字发票表体价税合计 isum 与表头扩展自定义项 chdefineN（SaleInvSumSelfTest）。
            SaleInvSumSelfTest.Run();
            // 蓝字发票表头汇率 iexchrate 与保存后本币核对（SaleInvRate）。
            SaleInvRateSelfTest.Run();
            // 蓝字发票并入已开票退货单行与多来源退货单红字发票（SaleInvMixedSelfTest）。
            SaleInvMixedSelfTest.Run();
            // 发货单与销售发票的表头立账字段（SaleCreditSelfTest）。
            SaleCreditSelfTest.Run();
            // 销售发票关联销售出库行与本单位开户银行缺省（SaleOutLinkSelfTest）。
            SaleOutLinkSelfTest.Run();
            // 销售单据新增的 U8 元数据缺省与单元格联动（SaleCardDefaultsSelfTest）。
            SaleCardDefaultsSelfTest.Run();
            // 销售单据写后一致性校验规则、逃生阀与只读路由（SaleParitySelfTest）。
            SaleParitySelfTest.Run();
            // U8 设置指纹与单据画像（SettingsFingerprintSelfTest、SaleParityProfileSelfTest）。
            SettingsFingerprintSelfTest.Run();
            SaleParityProfileSelfTest.Run();
            // 发货单参照订单的表体扩展自定义项 cbdefineN（DispatchLists_extradefine，SaleDispPinsSelfTest）。
            SaleDispPinsSelfTest.Run();
            SaleDispEditPinsSelfTest.Run();  // 发货单修改的表头扩展自定义项 chdefineN（SaleDispEditPinsSelfTest）
            SaleOutEditPinsSelfTest.Run();  // 销售出库单修改的表头扩展自定义项 chdefineN（rdrecord32_extradefine）
            CodeKeepSelfTest.Run();  // 修改时改单号：销售出库单 ccode、发货单 cdlcode、销售发票 csbvcode（CodeKeep）
            StockGen.SaleCodeSelfTest();  // 销售出库生单的 ccode、code_to_head（StockGenSaleCode）
            SaleOutJointSelfTest.Run();  // 销售出库单复合修改的 dispatch、reverify（SaleOutJointReq）
            // 退货单参照销售订单、无来源退货单（SaleReturnSoSelfTest）。
            SaleReturnSoSelfTest.Run();
            // 写闸门与写入策略（RunWritePolicy）。
            RunWritePolicy();
        }

        // 名称解析、搜索与读取、字段说明、总账记账、期初记账。
        static void RunReadsAndLedger()
        {
            // 管理命令：探测判定、名单改写、脱敏、ZIP、错误行（AdminSelfTest）。
            AdminSelfTest.Run();
            // 名称解析、幂等结果查询（ArcResolveSelfTest）。
            ArcResolveSelfTest.Run();
            // 单据搜索、批量读取（VoucherSearchSelfTest、LoadManySelfTest）。
            VoucherSearchSelfTest.Run();
            ListFilterSelfTest.Run();
            ArcBatchSelfTest.Run();
            ArcColTypeSelfTest.Run();
            ArcProjectCatSelfTest.Run();
            // order 为 desc 的降序分页（vouchers/search、order_execution）、stock/current 的 inv_unit（DescPagingSelfTest）。
            DescPagingSelfTest.Run();
            // 货位流水 stock/position_moves、现存量增量与读取的 positions（PositionMovesSelfTest）。
            PositionMovesSelfTest.Run();
            // 序列号状态与单据历史 stock/serials、stock/serial_history（ListSnSelfTest）。
            ListSnSelfTest.Run();
            // 账龄分析 {INNER} 的 ? 顺序、default_credit_days（ReportsAgingSelfTest）。
            ReportsAgingSelfTest.Run();
            LoadManySelfTest.Run();
            // 字段说明（MetaFieldsSelfTest）。
            MetaFieldsSelfTest.Run();
            // --dump-meta 的静态 meta 快照（MetaDumpSelfTest）。
            MetaDumpSelfTest.Run();
            // 按显示模板读取单据 vouchers/view（VoucherViewSelfTest）。
            VoucherViewSelfTest.Run();
            GlPostSelfTest.Run();
            // 期初记账 openings/post（OpeningPostSelfTest）。
            OpeningPostSelfTest.Run();
        }

        // 应收应付、期初、结账、存货核算、体检、登录复用、SQL 脚本与写预演。
        static void RunArapAndClose()
        {
            // 外币核销（同币种同汇率）、自动核销按币种配对、预收行（ArapWriteoffSelfTest）。
            ArapWriteoffSelfTest.Run();
            // 核销按整张单据：同一张发票合并成一个 vouch、整张核对加逐行不为负（ArapWriteoffMergeSelfTest）。
            ArapWriteoffMergeSelfTest.Run();
            // 应收应付其他处理与票据处理（RunArapProc）。
            RunArapProc();
            // 汇兑损益 arap/exchange_gain、取消（ArapExGainSelfTest）。
            ArapExGainSelfTest.Run();
            // 计提坏账准备 arap/bad_debt provision（ArapBadProvisionSelfTest）。
            ArapBadProvisionSelfTest.Run();
            // 坏账处理 arap/bad_debt 的请求、坏账发生 / 收回（ArapBadSelfTest）。
            ArapBadSelfTest.Run();
            // 凭证摘要 gl/vouchers/digest（GlDigestSelfTest）。
            GlDigestSelfTest.Run();
            // 总账新增 / 修改请求：红字金额与数量符号（GlReqSelfTest）。
            GlReqSelfTest.Run();
            // 应收 / 应付期初单据 openings/arap（OpeningsArapSelfTest）。
            OpeningsArapSelfTest.Run();
            // 应收 / 应付制单、收入科目改写、反向列示、按行摘要、数量、合并、U8 一致性、回写与凭证重做。
            ArapVoucherSelfTest.Run();
            ArapVoucherIncomeSelfTest.Run();
            ArapVoucherOppositeSelfTest.Run();
            ArapVoucherLineDigestSelfTest.Run();
            ArapVoucherRedoDigestSelfTest.Run();
            ArapVoucherQtySelfTest.Run();
            ArapVoucherMergeSelfTest.Run();
            ArapMixedVoucherSelfTest.Run();
            ArapPreviewCodeSelfTest.Run();
            ArapVoucherParitySelfTest.Run();
            ArapVoucherFillSelfTest.Run();
            ArapVoucherRedoSelfTest.Run();
            ArapVoucherRedoKeepSelfTest.Run();
            // 处理制单 arap/process/voucher 与无界面 U8 制单引擎（ArapZdSelfTest）。
            ArapProcVoucherSelfTest.Run();
            ArapZdSelfTest.Run();
            // 外币应收 / 应付单的行币种按科目定（ArapLineFxSelfTest）。
            ArapLineFxSelfTest.Run();
            // 库存期初结存 stock_opening（StockOpeningSelfTest：EAI storeqc 报文、返回解析、新单对应、闸门）。
            StockOpeningSelfTest.Run();
            // 月末结账 periods/close（PeriodCloseSelfTest）。
            PeriodCloseSelfTest.Run();
            // 存货核算记账、期末处理 ia/post、ia/period_end（IaSelfTest）。
            IaSelfTest.Run();
            // 存货核算制单、取消制单 ia/voucher、ia/voucher/delete（IaVoucherSelfTest）。
            IaVoucherSelfTest.Run();
            // 存货核算暂估成本录入 ia/estimate_cost（IaEstimateSelfTest）。
            IaEstimateSelfTest.Run();
            // 固定资产变动单新增 fa/changes/create（FaChangeSelfTest）。
            FaChangeSelfTest.Run();
            // 账套体检 reports/account_readiness（ReportsReadinessSelfTest）。
            ReportsReadinessSelfTest.Run();
            // 登录复用与操作员固定写线程（RunLogins）。
            RunLogins();
            SqlScriptSelfTest.Run();
            // 写预演（DryRunModes、DryRunReq、DryRunValue、meta）。
            DryRunSelfTest.Run();
        }

        // 登录复用与操作员固定写线程的自检（从 Run 拆出，控制函数长度）。
        static void RunLogins()
        {
            // 登录复用（LoginCacheSelfTest，不建 COM）。
            LoginCacheSelfTest.Run();
            // 操作员固定到写线程（OperatorPinSelfTest，不起线程、不建 COM）。
            OperatorPinSelfTest.Run();
            // 「登录状态不是 0」自愈（WedgedLoginSelfTest，不起线程、不建 COM；只在系统临时目录写一个文件，用完删掉）。
            WedgedLoginSelfTest.Run();
            // U8MPool 全机串行锁（U8PoolGateSelfTest，进程内无名 Mutex 与假锁，不建 Global\ 互斥量、不建 COM）。
            U8PoolGateSelfTest.Run();
            // 稳定原因码 detail.reason、detail.current 与透传（ReasonsSelfTest）。
            ReasonsSelfTest.Run();
        }

        // 写闸门与写入策略的自检（从 Run 拆出，控制函数长度）。
        static void RunWritePolicy()
        {
            WriteGateSelfTest.Run();
            // 写入分类与两处策略检查、测试账套调用点登记表（WriteClassSelfTest）。
            WriteClassSelfTest.Run();
            // 写入操作目录与请求 → 操作 id（WriteOperationsSelfTest）。
            WriteOperationsSelfTest.Run();
            // 只读账套（ReadOnlyGateSelfTest）。
            ReadOnlyGateSelfTest.Run();
            // 客户专管业务员 archives/customer_person（ArcPersonSelfTest）。
            ArcPersonSelfTest.Run();
            // 人员设置 / 取消业务员 archives/person_salesperson（ArcSalespersonSelfTest）。
            ArcSalespersonSelfTest.Run();
            // 人员对应操作员 archives/person_operator（ArcPersonOperatorSelfTest）。
            ArcPersonOperatorSelfTest.Run();
            // 客户字段修改 archives/customer_fields（ArcCusFieldsSelfTest）、客户收货地址 archives/customer_address（ArcCusAddrSelfTest）。
            ArcCusFieldsSelfTest.Run();
            ArcCusAddrSelfTest.Run();
            // 客户收货地址新增、删除 archives/customer_address_add / customer_address_delete（ArcCusAddrRowsSelfTest）。
            ArcCusAddrRowsSelfTest.Run();
            // 客户开票单位新增、删除、设默认 archives/customer_invoice_company_add / _delete / customer_invoice_company（ArcCusInvoiceSelfTest）。
            ArcCusInvoiceSelfTest.Run();
            // 历史发货单表头修正 vouchers/head_fix（VoucherHeadFixSelfTest）。
            VoucherHeadFixSelfTest.Run();
            // 销售订单表头自定义项写入 vouchers/so_defines（VoucherSoDefinesSelfTest）。
            VoucherSoDefinesSelfTest.Run();
            // 销售发票行税额拆分修正 vouchers/tax_fix（VoucherTaxFixSelfTest）。
            VoucherTaxFixSelfTest.Run();
            // 已审核单据变更 vouchers/change（VoucherChangeSelfTest）。
            VoucherChangeSelfTest.Run();
            // 取消货位 vouchers/position_clear（StockPosClearSelfTest）。
            StockPosClearSelfTest.Run();
            StockPosLinesSelfTest.Run();
            StockCallInSelfTest.Run();
            // 审批流闸门（WorkflowGateSelfTest）。
            WorkflowGateSelfTest.Run();
            SqlNativeErrorSelfTest.Run();
            // 第二级写入路由矩阵：每条路由经 Requests.ForPath 的开关、测试账套、只读账套顺序（TestAccountRouteSelfTest）。
            TestAccountRouteSelfTest.Run();
            // 写入策略（WritePolicySelfTest）。
            WritePolicySelfTest.Run();
            // 写入策略 sameMonth 跨月检查（WritePolicyMonthSelfTest）。
            WritePolicyMonthSelfTest.Run();
            // 写入策略管理命令 --write-policy（WritePolicyCliSelfTest）。
            WritePolicyCliSelfTest.Run();
            // 数据库连接管理命令 --database：权限清单、授权脚本、错误归类（DatabaseCliSelfTest）。
            DatabaseCliSelfTest.Run();
            // 写入限额与许可保护（WriteQuotaSelfTest）。
            WriteQuotaSelfTest.Run();
            // 组合写入：环境钩子、非组合路径不变性、引用解析、配置上限、登记表不变量、请求校验、配额（ComposeSelfTest）。
            ComposeSelfTest.Run();
        }

        // 单据（采购结算、调整单、退货申请、红冲、到货单关闭、固定资产）与经营管理报表的自检（从 Run 拆出，控制函数长度）。
        static void RunVouchersAndReports()
        {
            // 读取字段与生产订单水位（ReadColumnsSelfTest）。
            ReadColumnsSelfTest.Run();
            // 读 U8 视图的采购、库存单据（ViewReadSelfTest）。
            ViewReadSelfTest.Run();
            // 采购结算单只读（PuSettleSelfTest）。
            PuSettleSelfTest.Run();
            // 出入库调整单、存货调价单只读，固定资产变动单与折旧报表（IaSaFaSelfTest）。
            IaSaFaSelfTest.Run();
            // 退货申请单只读（ReturnsApplySelfTest）。
            ReturnsApplySelfTest.Run();
            // 销售报价单（SaleQuoteSelfTest）。
            SaleQuoteSelfTest.Run();
            // 红冲蓝字销售发票（SaleBlueRedSelfTest）。
            SaleBlueRedSelfTest.Run();
            // 销售类单据系统戳记的共用定义与各构造路径的复制 / 清除列表（SaStampSelfTest）。
            SaStampSelfTest.Run();
            // 经营管理报表（总账口径）mgmt/pnl、mgmt/meta、mgmt/cash_stock（MgmtGlSelfTest）。
            MgmtGlSelfTest.Run();
            // 经营管理销售分析、往来账期 mgmt/sales、mgmt/arap_terms（ReportsMgmtSalesSelfTest、ReportsMgmtArapSelfTest）。
            ReportsMgmtSalesSelfTest.Run();
            ReportsMgmtArapSelfTest.Run();
            // 单据关闭 / 打开统一分派（VoucherCloseSelfTest）。
            VoucherCloseSelfTest.Run();
            // 固定资产卡片新增 / 撤销、变动单新增、设备台账（FaWriteSelfTest）。
            FaWriteSelfTest.Run();
            // 按角色分族的报表：接线与各族自己的校验、SQL。
            RunReportFamilies();
        }

        // 分族报表（质量、生产、库龄、采购、销售、收付款与现金流、账务核对）的自检（从 RunVouchersAndReports 拆出，控制函数长度）。
        static void RunReportFamilies()
        {
            ReportsFamiliesSelfTest.Run();
            // 通用报表（UAP）：过滤定义解析、条件校验、缓存键、游标、分页 SQL、护栏、字段权限（UapSelfTest）。
            UapSelfTest.Run();
            ReportsQmSelfTest.Run();
            MfgSelfTest.Run();
            ReportsMoLinesSelfTest.Run();
            ReportsMfgPlanSelfTest.Run();
            StockAgeSelfTest.Run();
            ReportsStockForecastSelfTest.Run();
            ReportsSalesMarginSelfTest.Run();
            PuSelfTest.Run();
            SaSelfTest.Run();
            ReportsSaDispatchSelfTest.Run();
            ReportsSaOtifSelfTest.Run();
            FinSelfTest.Run();
            CashFlowSelfTest.Run();
            ReportsCashierSelfTest.Run();
            AcctSelfTest.Run();
            WorkSelfTest.Run();
            CaInputsSelfTest.Run();
            CaDetailSelfTest.Run();
            ReportsIaSelfTest.Run();
        }

        // 应收应付其他处理、票据处理的自检（从 Run 拆出，控制函数长度）。
        static void RunArapProc()
        {
            // 取消应收冲应付 / 应付冲应收 / 并账 arap/process/cancel（ArapProcCancelSelfTest）。
            ArapProcCancelSelfTest.Run();
            // 并账 arap/merge（ArapMergeSelfTest）。
            ArapMergeSelfTest.Run();
            // 应收冲应付 / 应付冲应收 arap/transfer（ArapTransferSelfTest）。
            ArapTransferSelfTest.Run();
            // 红票对冲 arap/red_offset（ArapRedSelfTest）。
            ArapRedSelfTest.Run();
            // 票据处理 notes/process（NotesProcSelfTest）。
            NotesProcSelfTest.Run();
            // 票据登记、删除 notes/create、notes/delete（NotesRegSelfTest）。
            NotesRegSelfTest.Run();
            // 应付票据 notes/create、notes/delete、notes/process 的 flag AP（NotesApSelfTest）。
            NotesApSelfTest.Run();
            // 制单的 cash_items、坏账收回用过的收款单（ArapCashItemsSelfTest）。
            ArapCashItemsSelfTest.Run();
            // 供应商退款 ap_refund（AP48）、客户退款 ar_refund（AR49）（ArapRefundSelfTest）。
            ArapRefundSelfTest.Run();
        }

        static void CheckKeys()
        {
            byte[] secret = Crypto.ParseHexLower(SecretHex);
            Expect("k_mac", MacHex, Crypto.Hex(Crypto.MacKey(secret)));
            Expect("k_enc", EncHex, Crypto.Hex(Crypto.EncKey(secret)));
        }

        static void CheckPassword()
        {
            byte[] secret = Crypto.ParseHexLower(SecretHex);
            string plain = Crypto.Decrypt(Crypto.EncKey(secret), PasswordEnc);
            Expect("password", Password, plain);
        }

        static void CheckSignature()
        {
            byte[] body = BodyBytes();
            Expect("body sha256", BodySha, Crypto.Hex(Crypto.Sha256(body)));
            byte[] secret = Crypto.ParseHexLower(SecretHex);
            string sig = Auth.Sign(Crypto.MacKey(secret), "POST", Path, Ts, Nonce, body);
            Expect("sig", Sig, sig);
        }

        static void CheckAuthorize()
        {
            BridgeConfig cfg = VectorConfig();
            byte[] body = BodyBytes();
            if (!Auth.Allow(cfg, Attempt(body, Nonce, Sig, Client, Now)))
            {
                throw new InvalidOperationException("authorize");
            }
            if (Auth.Allow(cfg, Attempt(body, Nonce, Sig, Client, Now)))
            {
                throw new InvalidOperationException("replay");
            }
            Reject(cfg, Attempt(body, "b1b2c3d4e5f60718293a4b5c6d7e8f90", Sig, Client, Now), "bad sig");
            string ipNonce = "c1b2c3d4e5f60718293a4b5c6d7e8f90";
            string ipSig = Auth.Sign(cfg.MacKey, "POST", Path, Ts, ipNonce, body);
            Reject(cfg, Attempt(body, ipNonce, ipSig, "198.51.100.99", Now), "bad ip");
            string lateNonce = "d1b2c3d4e5f60718293a4b5c6d7e8f90";
            string lateSig = Auth.Sign(cfg.MacKey, "POST", Path, Ts, lateNonce, body);
            Reject(cfg, Attempt(body, lateNonce, lateSig, Client, Now + 1000L), "bad time");
        }

        // 配置校验：空白名单不放行，写法不对的值启动前就拒绝。
        static void CheckRules()
        {
            BridgeConfig empty = new BridgeConfig();
            if (BridgeConfig.AllowsAccount(empty, "998") || Auth.IpAllowed(empty, Client))
            {
                throw new InvalidOperationException("empty allowlist");
            }
            ConfigRules.CheckPrefix("http://+:18089/u8co/");
            ConfigRules.CheckClients(new string[] { Client, "2001:db8::5" });
            CheckBadPrefix();
            CheckBadValues();
        }

        static void CheckBadPrefix()
        {
            ExpectThrow("prefix path", delegate { ConfigRules.CheckPrefix("http://+:18089/other/"); });
            ExpectThrow("prefix port", delegate { ConfigRules.CheckPrefix("http://+/u8co/"); });
            ExpectThrow("server", delegate { ConfigRules.CheckServer("a b"); });
            ExpectThrow("account", delegate { ConfigRules.CheckAccounts(new string[] { "99" }); });
        }

        static void CheckBadValues()
        {
            ExpectThrow("client cidr", delegate { ConfigRules.CheckClients(new string[] { "203.0.113.0/24" }); });
            ExpectThrow("client host", delegate { ConfigRules.CheckClients(new string[] { "bridge.example.com" }); });
            ExpectThrow("dir relative", delegate { Paths.CheckDir("U8SOFT", "u8Home"); });
            ExpectThrow("dir drive root", delegate { Paths.CheckDir("E:\\", "u8Home"); });
        }

        static void ExpectThrow(string name, Action act)
        {
            try
            {
                act();
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException(name);
        }

        static AuthAttempt Attempt(byte[] body, string nonce, string sig, string ip, long now)
        {
            AuthAttempt attempt = new AuthAttempt();
            attempt.Method = "POST";
            attempt.Path = Path;
            attempt.Ts = Ts;
            attempt.Nonce = nonce;
            attempt.Sig = sig;
            attempt.Body = body;
            attempt.Ip = ip;
            attempt.Now = now;
            return attempt;
        }

        static void Reject(BridgeConfig cfg, AuthAttempt attempt, string name)
        {
            if (Auth.Allow(cfg, attempt))
            {
                throw new InvalidOperationException(name);
            }
        }

        static BridgeConfig VectorConfig()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.Secret = Crypto.ParseHexLower(SecretHex);
            cfg.MacKey = Crypto.MacKey(cfg.Secret);
            cfg.EncKey = Crypto.EncKey(cfg.Secret);
            cfg.AllowedClients = new string[] { Client };
            cfg.AllowedAccounts = new string[] { "998" };
            return cfg;
        }

        static byte[] BodyBytes()
        {
            return Encoding.UTF8.GetBytes(
                "{\"acc\":\"998\",\"year\":\"2026\",\"operator\":\"op001\",\"password_enc\":\""
                + PasswordEnc
                + "\",\"date\":\"2026-09-26\",\"id\":9000000003,\"action\":\"verify\"}");
        }

        static void Expect(string name, string want, string got)
        {
            if (!string.Equals(want, got, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
