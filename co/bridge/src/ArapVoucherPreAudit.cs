using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 模拟审核用的 UFAPBO 组件、审核规格和权限规则。
    internal sealed class PreAudit
    {
        public ArapAuditSpec Spec;
        public PermRule Rule;
        public object[] Com;
    }

    // 制单预演 with_arap_verify：预览还没应收（应付）审核的发票会生成什么凭证。
    // 制单要用审核时登记的往来明细（往来科目由 U8 的 CusVenToCtrlKMForSAPU 在审核时定），桥不另算：在制单预演的同一个事务里，
    // 读单据之前对未审核的发票照 vouchers/verify action=arap_verify 执行审核（U8 Sign_SaleBill / Sign_PurBill + 补往来科目，
    // 同一套代码 ArapAudit.SignInTran，测试账套实测在请求连接的事务里、回滚能撤销），再照常拼分录；预演的提交钩子把审核登记、
    // 外部业务号一并回滚。所以预览的分录就是「先审核、再制单」实际会写的分录（审核日期 = 请求的登录日期 date，与之后真正审核时
    // 用同一个 date 才一致）。已审核的发票不再审核，照常预演。只收发票（sale_invoice / purchase_invoice），只能和 dry_run 一起用；
    // 要求应收（应付）审核的功能权限和数据权限，与真正审核相同。
    internal static class ArapVoucherPreAudit
    {
        public const string Field = "with_arap_verify";

        // 登录前（400）：不给或 null 为 false；必须是布尔；为 true 时全部单据只能是同一类发票。
        public static bool Parse(object value, string kind)
        {
            return Parse(value, kind, null);
        }

        public static bool Parse(object value, string kind, List<VoucherDocRef> refs)
        {
            if (value == null)
            {
                return false;
            }
            if (!(value is bool))
            {
                throw BridgeException.BadField(Field, "with_arap_verify 只能是 true 或 false");
            }
            bool on = (bool)value;
            if (!on)
            {
                return false;
            }
            if (kind != "sale_invoice" && kind != "purchase_invoice")
            {
                throw BridgeException.BadField(Field, "with_arap_verify 只用于销售发票、采购发票");
            }
            if (refs != null)
            {
                foreach (VoucherDocRef one in refs)
                {
                    if (one.Kind != kind)
                    {
                        throw BridgeException.BadField(Field, "with_arap_verify 只用于同一类发票（混合类型合并制单请先审核）");
                    }
                }
            }
            return true;
        }

        // 登录后、开事务之前：没要求时返回 null；要求时核对是预演、查审核的功能权限，建好 UFAPBO 组件（用完 Close）。
        public static PreAudit Open(WorkContext ctx, VoucherAsk ask)
        {
            if (!ask.WithVerify)
            {
                return null;
            }
            if (!DryRun.Active)
            {
                throw BridgeException.BadField(Field, "with_arap_verify 仅可与 dry_run 同时使用（预览未审核发票的凭证）");
            }
            PreAudit pre = new PreAudit();
            pre.Spec = ArapAuditSpec.Of(Kinds.Find(ask.Kind));
            pre.Rule = PermRegistry.ForKey(pre.Spec.VerifyRule);
            PermCheck.RequireRule(PermCheck.Of(ctx), pre.Rule);
            pre.Com = ArapAudit.Components(ctx, pre.Spec);
            return pre;
        }

        // 制单事务里、读单据之前：逐张发票，未审核的在本事务里审核（闸门、数据权限同 vouchers/verify），已审核的跳过。
        // 记下模拟审核的发票（ask.Simulated）。合并制单时拒绝原因前加「ids 第 i 张」。
        public static void Sign(WorkContext ctx, PreAudit pre, VoucherAsk ask)
        {
            if (pre == null)
            {
                return;
            }
            if (!DryRun.Active)
            {
                throw new BridgeException(500, "internal", "模拟审核只能在预演里");
            }
            for (int i = 0; i < ask.Ids.Count; i++)
            {
                int id = ask.Ids[i];
                try
                {
                    Dictionary<string, object> head = ArapAuditSql.Locked(ctx.Conn, pre.Spec, id);
                    if (CoRows.Col(head, "auditor").Length > 0)
                    {
                        continue;
                    }
                    ArapAudit.SignInTran(ctx, pre.Spec, pre.Com[1], id, false, pre.Rule);
                    ask.Simulated.Add(id);
                }
                catch (BridgeException ex)
                {
                    // 5xx（含预演时组件自行提交的 504）原样抛出，不加 ids 的 field。
                    if (!ask.Merge || ex.Status >= 500)
                    {
                        throw;
                    }
                    throw new BridgeException(ex.Status, ex.Code, "ids 第 " + (i + 1).ToString(CultureInfo.InvariantCulture) + " 张（id "
                        + id.ToString(CultureInfo.InvariantCulture) + "）：" + ex.Message, FieldPath.Item("ids", i));
                }
            }
        }

        public static void Close(PreAudit pre)
        {
            if (pre != null)
            {
                ArapAudit.Release(pre.Com);
            }
        }
    }
}
