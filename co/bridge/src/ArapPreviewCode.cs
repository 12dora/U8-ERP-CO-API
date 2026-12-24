using System;
using System.Text;

namespace U8Co
{
    // 预演组合里新增应收单（R0）的预览单号：不让 U8 取号。单号记录 VoucherHistory 在 U8 自己的连接上推进、回滚不退，
    // 反复预览会让真单据跳号；这里直接在表头 DOM 上给一个只用于预览的单号，单据随外层回滚消失。
    // 预览单号是 PREVIEW 加随机字母：没有数字，不会被当成流水号，也不会与真单号或同时进行的别的预览相同。
    // SaveVouch 是否照用给定的单号还没有在测试账套上实测（用例 arap-voucher-invoice-bill 核对），所以保存后核对：
    // 单号记录没变、库里存的正是预览单号才算没有占号，否则（含记录读不到、读不全）组合响应照常带 number_may_skip。U8 拒绝这个单号时预览 409，不会改用真单号。
    internal static class ArapPreviewCode
    {
        // 应收单在 VoucherNumber / VoucherHistory 里的卡片号。
        const string Card = "R0";
        const string Prefix = "PREVIEW";
        const int Letters = 6;

        // 调用 U8 之前：是预演组合里的应收单就给单号，返回当时的单号记录；否则为 null。到这里还没有占号。
        public static string Give(WorkContext ctx, ArapSpec spec, ArapInput input)
        {
            if (!DryRun.Active || !Compose.Active || spec.VouchType != Card)
            {
                return null;
            }
            input.PreviewCode = New();
            ctx.Item.NumberKept = true;
            return History(ctx);
        }

        // 新增结束（成功或失败）都核对一次。stored 是库里存的单号：没有保存成为 null，保存了但没读到为空串。
        public static void Settle(WorkContext ctx, ArapInput input, string before, string stored)
        {
            if (before != null)
            {
                ctx.Item.NumberKept = Kept(before, History(ctx)) && Same(stored, input.PreviewCode);
            }
        }

        internal static bool Kept(string before, string after)
        {
            return before.Length > 0 && string.Equals(before, after, StringComparison.Ordinal);
        }

        internal static bool Same(string stored, string given)
        {
            return stored == null || string.Equals(stored, given, StringComparison.Ordinal);
        }

        // 读不到按「不知道」（空串）处理，只影响提醒，不盖住新增本身的错误。
        static string History(WorkContext ctx)
        {
            try
            {
                return CodeKeep.WholeHistory(ctx.Conn, Card);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "preview number " + ex.Message);
                return "";
            }
        }

        internal static string New()
        {
            byte[] raw = Guid.NewGuid().ToByteArray();
            StringBuilder code = new StringBuilder(Prefix);
            for (int i = 0; i < Letters; i++)
            {
                code.Append((char)('A' + raw[i] % 26));
            }
            return code.ToString();
        }
    }
}
