namespace U8Co
{
    // 应收 / 应付制单的凭证行、往来明细与 U8 自己制单逐列一致的列值（按账套里 U8 制的应收 / 应付凭证实测核对，
    // 发票、收付款单、应收应付单两侧相同）。导入器不写或写得不同，由回写事务补（ArapVoucherBack.PatchGl / Mark）：
    // - 每行按受控系统（Role）：科目 code.cother 非空（AR / AP，受控科目）的行 bvalueedit、bPCSedit、bCusSupInput 都是 0、
    //   ccodecontrol = cother；其余行这三列 1、ccodecontrol = '! AR AP #'。导入器 ccodecontrol 写 NULL、另三列写 1。
    // - 整张：bvouchmoneyhold=0（导入器写 1）；iprice=0（U8 制单带数量也不写单价，U8 客户端修改凭证后才按总账单价小数位写）；
    //   ctext1、ctext2 为 NULL（导入器修改凭证时写空串）。
    // - 每行 doutdate = 该行来源单据的单据日期（往来明细 dVouchDate；doutbilldate 是制单日期）；GL_CodeRemark 每个分录一行
    //   （U8 制的凭证大多如此，少数没有；导入器不写，修改凭证时导入器删掉；桥一律每个分录写一行）。这两项在 ArapVoucherBack.PatchGl。
    // - 往来明细 isignseq = 凭证的会计期间（制单时写，不是审核时；取消制单时桥清空——账套里没有凭证的行都是空，U8 自己取消制单是否清空未观察到）。
    // 凭证重做（arap/voucher/redo）导入之后的补回同用这里的值，往来明细 isignseq 另由 ArapVoucherRedoNorm 写成凭证期间。
    internal static class ArapVoucherParity
    {
        internal const string Uncontrolled = "! AR AP #";

        // 整张凭证一条 update 的列（参数是 Role("") 的四个值，先按非受控行写，受控行再按 RoleSet 改）。
        internal const string HeadSet = "bvalueedit=?, ccodecontrol=?, bPCSedit=?, bCusSupInput=?, bvouchmoneyhold=0, iprice=0, "
            + "ctext1=null, ctext2=null";

        // 一行按受控系统的列（参数是 Role(cother) 的四个值）。
        internal const string RoleSet = "bvalueedit=?, ccodecontrol=?, bPCSedit=?, bCusSupInput=?";

        // 受控系统标记：cother 去空格转大写，空的为 '! AR AP #'。
        internal static string Control(string other)
        {
            string text = (other ?? "").Trim().ToUpperInvariant();
            return text.Length > 0 ? text : Uncontrolled;
        }

        // [bvalueedit, ccodecontrol, bPCSedit, bCusSupInput]：受控科目行不可改金额、往来单位（三列同值）。
        internal static object[] Role(string other)
        {
            string control = Control(other);
            int edit = control == Uncontrolled ? 1 : 0;
            return new object[] { edit, control, edit, edit };
        }
    }
}
