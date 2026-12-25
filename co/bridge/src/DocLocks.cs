using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 单据锁只用于排程：键被占用的任务留在队列里，不会有线程拿着键等待。
    // 实例不自带锁，调用方持有所在线程池的锁。
    internal sealed class DocLocks
    {
        const string CreatePath = "/u8co/v1/vouchers/create";
        const string GeneratePath = "/u8co/v1/vouchers/generate";
        static readonly string[] None = new string[0];
        readonly HashSet<string> _held = new HashSet<string>(StringComparer.Ordinal);

        public bool Free(string[] keys)
        {
            if (keys == null)
            {
                return true;
            }
            for (int i = 0; i < keys.Length; i++)
            {
                if (_held.Contains(keys[i]))
                {
                    return false;
                }
            }
            return true;
        }

        public void Hold(string[] keys)
        {
            if (keys == null)
            {
                return;
            }
            for (int i = 0; i < keys.Length; i++)
            {
                _held.Add(keys[i]);
            }
        }

        public void Release(string[] keys)
        {
            if (keys == null)
            {
                return;
            }
            for (int i = 0; i < keys.Length; i++)
            {
                _held.Remove(keys[i]);
            }
        }

        // 有 id 的路由锁 "<kind>:<id>"；新增锁 "new:<kind>"，同类单据的编号串行；
        // 生单的 id 是来源单据，锁来源 "<来源类型>:<id>"，并和新增一样锁 "new:<kind>"。
        // 总账凭证锁 "gl:<年>:<期间>:<凭证类别>:<凭证号>"，新凭证编号锁 "new:gl"（GlLocks）；档案锁 "arc:<档案>:<编码>"；列表不锁。
        // 开了 serializeWrites 时，写入另持闸门键 "u8:write"，按账套时 "u8:write:<账套>"（WriteGate.KeyOf）。
        public static string[] KeysOf(WorkItem item)
        {
            if (item == null)
            {
                return None;
            }
            if (item.Path == ComposeReq.Path)
            {
                return WriteGate.Apply(item, ComposeReq.LockKeys(item));
            }
            return WriteGate.Apply(item, DocKeys(item));
        }

        internal static string[] DocKeys(WorkItem item)
        {
            string[] route = RouteKeys(item);
            if (route != null)
            {
                return route;
            }
            if (item.Kind == WorkItem.SaleKind)
            {
                return new string[] { Key("sale_order", item.Id) };
            }
            if (item.Kind == WorkItem.DispatchKind)
            {
                return new string[] { Key("dispatch", item.Id) };
            }
            if (item.Type == null || item.Type.Name == null)
            {
                return None;
            }
            string kind = item.Type.Name;
            if (item.Path == CreatePath)
            {
                // 退货单另锁 new:dispatch，到货单另锁 new:purchase_return（SrcLess.CreateLocks）。
                return SrcLess.CreateLocks(kind);
            }
            if (item.Path == GeneratePath)
            {
                return GenerateKeys(item, kind);
            }
            if (!item.HasId)
            {
                return None;
            }
            return IdKeys(item, kind);
        }

        // 质量单据删除：来源单据的 id 要查库才知道，锁不到 "arrival:<id>" 这类键；改为另锁同类生单的 "new:<kind>"，
        // 与同类单据的生单（持来源键和 "new:<kind>"）串行。报检单删除还持本单键，与参照它生成检验单、弃审串行。
        // 不良品处理单删除同样另锁 "new:<kind>"（U8 删除时回退检验单的 BREJFLAG）；其他报检单、其他检验单同理。
        // 采购结算单删除也另锁 "new:purchase_settle"：与参照发票结算串行（删除回退发票的结算日期）。
        static string[] IdKeys(WorkItem item, string kind)
        {
            // 历史发货单表头修正：发货单与退货单两把键都锁。
            if (item.Path == VoucherHeadFix.Path)
            {
                return VoucherHeadFix.LockKeys(item.Id);
            }
            // 销售出库单修改另锁 "new:sale_out"，带 dispatch 时再锁发货单（SaleOutJointReq.LockKeys）。
            string[] joint = item.Path == "/u8co/v1/vouchers/update" ? SaleOutJointReq.LockKeys(item) : null;
            if (joint != null)
            {
                return joint;
            }
            // 来料、产品报检单单独弃审另锁 "new:<kind>"：合并检验只知道报检单行，靠这把键（QmMergeReq.LockKeys）与弃审串行。
            // 退货单修改、删除另锁 "new:sale_return"：与生单锁同一批发货行、退货申请行，加锁顺序不同，须串行。
            if (LocksNew(item))
            {
                return new string[] { Key(kind, item.Id), "new:" + kind };
            }
            // 其他出入库单的写入与生成它们的来源单据弃审另锁 "made:<类型>"（StockMisc.MadeLocks）。
            string[] made = StockMisc.MadeLocks(item);
            if (made.Length > 0)
            {
                List<string> keys = new List<string>(made);
                keys.Insert(0, Key(kind, item.Id));
                return keys.ToArray();
            }
            return (item.Path == "/u8co/v1/vouchers/verify" ? VerifyKeys(item, kind) : null)
                ?? new string[] { Key(kind, item.Id) };
        }

        // 审核、弃审除本单外另锁的类型；返回 null 表示只锁本单。
        static string[] VerifyKeys(WorkItem item, string kind)
        {
            // 收付款单审核、弃审另锁 "note:<AR|AP>"、"arap:writeoff:<AR|AP>"：票据生成的收付款单弃审要查票据未处理，与票据登记删除、票据处理串行。
            if (kind == "ar_receipt" || kind == "ap_payment")
            {
                string flag = kind == "ar_receipt" ? "AR" : "AP";
                return new string[] { Key(kind, item.Id), "note:" + flag, "arap:writeoff:" + flag };
            }
            // 供应商存货调价单审核先查价格是否已存在再写价格表，两张单同时审核会重复插入，互相串行。
            if (PuPriceReq.Is(item.Type))
            {
                return new string[] { Key(kind, item.Id), "vendor_price" };
            }
            // 销售发票复核、弃复另锁 "new:dispatch"：先开票的发票复核时 U8 生成发货单 / 退货单并取号，弃复时删除，与发货单、退货单新增串行。
            return kind == "sale_invoice" ? new string[] { Key(kind, item.Id), "new:dispatch" } : null;
        }

        static bool LocksNew(WorkItem item)
        {
            return (item.Path == "/u8co/v1/vouchers/delete" && DeleteLocksNew(item.Type))
                || (item.Path == "/u8co/v1/vouchers/verify" && QmInsUnverify.Handles(item.Type))
                || (item.Type.Name == SaleReturn.KindName && ReturnWrite(item.Path));
        }

        static bool ReturnWrite(string path)
        {
            return path == "/u8co/v1/vouchers/update" || path == "/u8co/v1/vouchers/delete";
        }

        // 质量单据、采购结算单的删除另锁 "new:<kind>"。销售出库单删除同样：删除会退回来源发货 / 退货行的累计出库数量，
        // 要与参照发货单 / 退货单生成销售出库（持 "new:sale_out"）串行，否则生单读到的基线会被并发删除改掉。
        // 材料出库单删除同理：会退回领料申请单行的累计出库数量，与参照领料申请单生成材料出库（持 "new:material_out"）串行。
        static bool DeleteLocksNew(VoucherKind type)
        {
            return QmSpec.Handles(type) || QmRejSpec.Handles(type) || QmOthSpec.Handles(type) || PuSettleReq.Handles(type)
                || (type != null && (type.Name == "sale_out" || type.Name == "material_out"));
        }

        // 不加单据锁的只读路由：列表、现存量、单据一致性校验。
        static bool Unlocked(string path)
        {
            return Requests.IsList(path) || path == SaleParityRoute.Path;
        }

        // 不按单据类型分的路由；返回 null 表示不是这类路由。
        static string[] RouteKeys(WorkItem item)
        {
            string path = item.Path ?? "";
            if (path.StartsWith(Requests.GlRoot, StringComparison.Ordinal))
            {
                return GlKeys(item, path);
            }
            if (path.StartsWith(Requests.ArcRoot, StringComparison.Ordinal))
            {
                return ArcKeys(item);
            }
            if (Unlocked(path))
            {
                return None;
            }
            // 单据批量读取：与单张 vouchers/load 一样逐张锁 "<类型>:<id>"（LoadManyReq.LockKeys）。
            if (path == LoadMany.Path)
            {
                return LoadManyReq.LockKeys(item);
            }
            // 取消应收冲应付 / 应付冲应收 / 并账：每个涉及的账 "arap:writeoff:<AR|AP>"、"arap:proc:<处理号>"（ArapProcCancelReq.LockKeys）。
            if (ArapProcCancelReq.IsPath(path))
            {
                return ArapProcCancelReq.LockKeys(item.Body);
            }
            // 处理制单："arap:proc:<批次号>"、"new:gl"、"arap:voucher:<AR|AP>"（ArapProcVoucherReq.LockKeys）。
            if (path == ArapProcVoucherReq.Path)
            {
                return ArapProcVoucherReq.LockKeys(item.Body);
            }
            // 应收冲应付 / 应付冲应收："arap:writeoff:AP"、"arap:writeoff:AR"（两侧余额都动，ArapTransferReq.LockKeys）。
            if (path == Requests.TransferPath)
            {
                return ArapTransferReq.LockKeys(item.Body);
            }
            return ArapKeys(item, path);
        }

        // 应收应付的核销、取消核销、自动核销、制单、取消制单；返回 null 表示不是这类路由。
        static string[] ArapKeys(WorkItem item, string path)
        {
            // 核销：收付款单、各被核销单据，另加 "arap:writeoff:<AR|AP>"（ArapWriteoffReq.LockKeys）。
            if (path == Requests.WriteoffPath)
            {
                return ArapWriteoffReq.LockKeys(item.Body);
            }
            // 取消核销：只有 "arap:writeoff:<AR|AP>"（收付款单和单据入队前查不到，ArapUnwriteoffReq.LockKeys）。
            if (path == Requests.WriteoffCancelPath)
            {
                return ArapUnwriteoffReq.LockKeys(item.Body);
            }
            // 自动核销：只有 "arap:writeoff:<AR|AP>"（要核销的单据入队前查不到，ArapAutoWriteoffReq.LockKeys）。
            if (path == Requests.WriteoffAutoPath)
            {
                return ArapAutoWriteoffReq.LockKeys(item.Body);
            }
            // 制单：单据键、"new:gl"（与总账新增共用，凭证编号串行）、"arap:voucher:<AR|AP>"；
            // 取消制单只有 "arap:voucher:<AR|AP>"（ArapVoucherReq.LockKeys）。
            if (path == Requests.ArapVoucherPath || path == Requests.ArapVoucherDropPath)
            {
                return ArapVoucherReq.LockKeys(item.Body, path == Requests.ArapVoucherDropPath);
            }
            // 期初记账 / 取消记账：同一模块串行 "opening:<模块>"（OpeningPostReq.LockKeys）。
            if (path == OpeningPostReq.Path)
            {
                return OpeningPostReq.LockKeys(item.Body);
            }
            // 应收 / 应付期初单据：与 ar_bill / ap_bill 共用 "new:<类型>" / "<类型>:<id>"（OpeningsArapReq.LockKeys）。
            if (path == OpeningsArapReq.Path)
            {
                return OpeningsArapReq.LockKeys(item.Body);
            }
            // 月末结账 / 取消结账："period:<模块>"，through 锁全部模块；涉及总账经 U8 应用服务时另锁 "gl:post"（PeriodCloseReq.LockKeys）。
            if (path == PeriodCloseReq.Path)
            {
                return PeriodCloseReq.LockKeys(item.Body, item.DryRun);
            }
            return IaKeys(item, path) ?? MoreArapKeys(item, path);
        }

        // 存货核算的锁键；返回 null 表示不是存货核算路由。
        static string[] IaKeys(WorkItem item, string path)
        {
            // 记账、期末处理："ia:<年度>-<期间>" 和 "period:ia"（IaReq.LockKeys）。
            if (IaReq.IsPath(path))
            {
                return IaReq.LockKeys(path, item.Body);
            }
            // 暂估成本录入："period:ia" 和每行 "ia:estimate:<AutoID>"（IaEstimateReq.LockKeys）。
            if (IaEstimateReq.IsPath(path))
            {
                return IaEstimateReq.LockKeys(item.Body);
            }
            // 制单、取消制单："period:ia"、"ia:voucher"，制单另锁新凭证编号（IaVoucherReq.LockKeys）。
            return IaVoucherReq.IsPath(path) ? IaVoucherReq.LockKeys(path, item.Body) : FaKeys(item, path);
        }

        // 固定资产变动单新增："arc:fa_card:<卡片编号或资产编号>"、"arc:write"（FaChangeReq.LockKeys）；不是这条路由返回 null。
        static string[] FaKeys(WorkItem item, string path)
        {
            return path == FaChangeReq.Path ? FaChangeReq.LockKeys(item.Body) : null;
        }

        // ArapKeys 的下一档：凭证重做、汇兑损益、并账；返回 null 表示不是这类路由。
        static string[] MoreArapKeys(WorkItem item, string path)
        {
            // 凭证重做：同取消制单，只有 "arap:voucher:<AR|AP>"（ArapVoucherRedoReq.LockKeys）。
            if (path == Requests.ArapVoucherRedoPath)
            {
                return ArapVoucherRedoReq.LockKeys(item.Body);
            }
            // 汇兑损益、取消汇兑损益："arap:writeoff:<AR|AP>"、"arap:exgain:<AR|AP>"（ArapExGainReq.LockKeys）。
            if (ArapExGainReq.IsPath(path))
            {
                return ArapExGainReq.LockKeys(path, item.Body);
            }
            // 坏账处理（发生、收回、计提）："arap:writeoff:AR"、"arap:bad:AR"（ArapBadReq.LockKeys）。
            if (ArapBadReq.IsPath(path))
            {
                return ArapBadReq.LockKeys(item.Body);
            }
            // 期间损益结转、自定义转账："gl:transfer:<年度>-<期间>"、"gl:post"、"period:gl"、"new:gl"（GlTransferReq.LockKeys）。
            if (GlTransferReq.IsPath(path))
            {
                return GlTransferReq.LockKeys(item.Body);
            }
            // 汇兑损益结转：同期间损益结转（GlFxReq.LockKeys）。
            if (GlFxReq.IsPath(path))
            {
                return GlFxReq.LockKeys(item.Body);
            }
            // 总账选项修改："gl:options"（GlOptionsReq.LockKeys）。
            if (GlOptionsReq.IsPath(path))
            {
                return GlOptionsReq.LockKeys();
            }
            // 红票对冲："arap:writeoff:<AR|AP>"（ArapRedReq.LockKeysOf）。
            if (ArapRedReq.IsPath(path))
            {
                return ArapRedReq.LockKeysOf(path, item.Body);
            }
            // 票据处理："arap:writeoff:<AR|AP>"，背书两侧都锁（NotesProcReq.LockKeysOf）。
            if (NotesProcReq.IsPath(path))
            {
                return NotesProcReq.LockKeysOf(path, item.Body);
            }
            // 票据登记、删除："note:AR" 加 "new:ar_receipt" / "arap:writeoff:AR"（NotesRegReq.LockKeysOf）。
            if (NotesRegReq.IsPath(path))
            {
                return NotesRegReq.LockKeysOf(path, item.Body);
            }
            // 并账："arap:writeoff:<AR|AP>"（ArapMergeReq.LockKeysOf；不是并账路由返回 null）。
            return ArapMergeReq.LockKeysOf(path, item.Body);
        }

        static string[] GlKeys(WorkItem item, string path)
        {
            Dictionary<string, object> body = item.Body;
            if (path == Requests.GlRoot + "create")
            {
                return new string[] { GlLocks.New };
            }
            // 记账：全局 "gl:post" 加每张凭证的键（GlPostParse.LockKeys）。取消记账同一把 "gl:post"，
            // 带了 vouchers 时再加这些凭证的键（不带时范围在事务里才读到，靠 SQL 锁）。
            if (path == Requests.GlRoot + "post" || path == GlUnpostReq.Path)
            {
                return GlPostParse.LockKeys(body, GlYear(item));
            }
            // 红字冲销：原凭证的键、新凭证编号 "new:gl" 和 "gl:post"（GlReverseReq.LockKeys）。
            if (path == GlReverseReq.Path)
            {
                return GlReverseReq.LockKeys(body, GlYear(item));
            }
            // 复制凭证：源凭证的键和新凭证编号 "new:gl"（GlCopyReq.LockKeys）。
            if (path == GlCopyReq.Path)
            {
                return GlCopyReq.LockKeys(body, GlYear(item));
            }
            // 凭证整理："gl:compact:<年度>-<期间>"、"gl:post"、"period:gl"、"gl:transfer:<年度>-<期间>"、"new:gl"（GlCompactReq.LockKeys）。
            if (path == GlCompactReq.Path)
            {
                return GlCompactReq.LockKeys(body, GlYear(item));
            }
            return OneVoucherKeys(item, path, body);
        }

        // 单张凭证：GlLocks.Voucher。作废、取消作废、审核、取消审核、签字、取消签字、删除经 U8 应用服务时
        // （GlOpsSvc）检查后先放了 SQL 锁，另锁结账 "period:gl"、记账 / 取消记账 "gl:post"、本期整理 "gl:compact:<年度>-<期间>"；
        // 预演走 SQL 路径（GlOps.Run），只锁这张凭证，与迁移前一致。
        static string[] OneVoucherKeys(WorkItem item, string path, Dictionary<string, object> body)
        {
            if (body == null || !body.ContainsKey("no"))
            {
                return None;
            }
            string period = Requests.KeyPart(Requests.Field(body, "period"));
            string one = GlLocks.Voucher(GlYear(item), Requests.Field(body, "period"), Requests.Field(body, "sign"), Requests.Field(body, "no"));
            if (!GlOps.Known(path.Substring(Requests.GlRoot.Length)) || !GlStateConfig.ViaService || item.DryRun)
            {
                return new string[] { one };
            }
            return new string[] { one, "period:gl", "gl:post", "gl:compact:" + GlYear(item) + "-" + period };
        }

        // 会计年度取登录日期的年份，与总账处理一致（请求里的 year 是账套库年度）。
        static string GlYear(WorkItem item)
        {
            string date = item.Date ?? "";
            return date.Length >= 4 ? date.Substring(0, 4) : date;
        }

        // 人员对应操作员（ArcPersonOperator）：锁人员，请求体里是 person 不是 code；不是这条路由返回 null。
        static string[] PersonOperatorKeys(WorkItem item)
        {
            if (item.Path != ArcPersonOperator.Path || item.Body == null || !item.Body.ContainsKey("person"))
            {
                return null;
            }
            string person = Requests.KeyPart(Requests.Field(item.Body, "person")).ToUpperInvariant();
            return WithArcGate(new string[] { "arc:person:" + person });
        }

        // 档案编码在 U8 里不分大小写，键统一成大写。
        static string[] ArcKeys(WorkItem item)
        {
            Dictionary<string, object> body = item.Body;
            string[] pairing = PersonOperatorKeys(item);
            if (pairing != null)
            {
                return pairing;
            }
            if (body == null || !body.ContainsKey("code"))
            {
                return None;
            }
            string archive = ArcCustomerOps.IsPath(item.Path)
                ? "customer" : Requests.KeyPart(Requests.Field(body, "archive"));
            if (item.Path == ArcSalesperson.Path)
            {
                archive = "person";
            }
            string code = Requests.KeyPart(Requests.Field(body, "code")).ToUpperInvariant();
            if (ArcCustomerOps.IsPath(item.Path))
            {
                code = ArcCustomerOps.LockCode(code);
            }
            // 客户、供应商的银行账户和联系人另锁上级档案（ArcPartner.LockKeys）。
            string[] partner = ArcPartner.LockKeys(archive, code);
            string[] keys = partner != null ? partner : new string[] { "arc:" + archive + ":" + code };
            return ArcWrite(item.Path) ? WithArcGate(keys) : keys;
        }

        // 实测：几个 STA 工人同时做 EAI 档案写（部门修改、仓库删除、客户新增）时一起卡住约 3.5 分钟，
        // SQL Server 不报死锁（等在 U8 组件里），四个工人占满后其余请求排队超时。档案写入一律再持全局键 "arc:write" 串行。
        static bool ArcWrite(string path)
        {
            return path != null && path.StartsWith(Requests.ArcRoot, StringComparison.Ordinal)
                && WriteGate.IsWrite(path);
        }

        static string[] WithArcGate(string[] keys)
        {
            string[] all = new string[keys.Length + 1];
            Array.Copy(keys, all, keys.Length);
            all[keys.Length] = "arc:write";
            return all;
        }

        // 退货单与发货单同表、共用 cDLCode 编号：生单时另锁 "new:dispatch"，与发货单生单串行。
        static string[] GenerateKeys(WorkItem item, string kind)
        {
            // 支持多来源的目标：单张与多张来源都按声明加锁（GenSources.LockKeys）。
            GenSourceTarget multi = GenSources.Find(kind);
            if (multi != null)
            {
                return GenSources.LockKeys(item, multi);
            }
            // 检验单合并检验：来源报检单要查库才知道（QmMergeReq.LockKeys）。
            if (QmMergeReq.Is(item))
            {
                return QmMergeReq.LockKeys(QmSpec.Of(item.Type));
            }
            if (kind == "sale_return")
            {
                return new string[] { Key(SourceName(item), item.Id), "new:" + kind, "new:dispatch" };
            }
            return new string[] { Key(SourceName(item), item.Id), "new:" + kind };
        }

        static string SourceName(WorkItem item)
        {
            if (item.Source != null && item.Source.Name != null)
            {
                return item.Source.Name;
            }
            return item.Type.GenerateFrom ?? "";
        }

        static string Key(string kind, int id)
        {
            return kind + ":" + id.ToString(CultureInfo.InvariantCulture);
        }
    }
}
