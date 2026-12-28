using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 应收 / 应付制单的凭证行、往来明细与 U8 自己制单逐列一致的列值（按账套里 U8 制的应收 / 应付凭证实测核对，
    // 发票、收付款单、应收应付单两侧相同），由保存时的 GlCarry 与回写事务（ArapVoucherBack.PatchGl / Mark）共同保证：
    // - 每行按受控系统（Role）：科目 code.cother 非空（AR / AP，受控科目）的行 bvalueedit、bPCSedit、bCusSupInput 都是 0、
    //   ccodecontrol = cother；其余行这三列 1、ccodecontrol = '! AR AP #'。
    // - 整张：bvouchmoneyhold=0；iprice=0（U8 制单带数量也不写单价，U8 客户端修改凭证后才按总账单价小数位写）；
    //   ctext1、ctext2 为 NULL。
    // - 每行 doutdate = 该行来源单据的单据日期（往来明细 dVouchDate；doutbilldate 是制单日期）；GL_CodeRemark 每个分录一行
    //   （U8 制的凭证大多如此，少数没有；桥一律每个分录写一行）。这两项在 ArapVoucherBack.PatchGl。
    // - 往来明细 isignseq = 凭证的会计期间（制单时写，不是审核时；取消制单时桥清空——账套里没有凭证的行都是空，U8 自己取消制单是否清空未观察到）。
    // - U8 应用服务对不带对应属性的科目会清空 csettle / cn_id / dt_date，对无客户 / 供应商辅助的科目会清空 cname；
    //   RestoreLineMeta 在回写事务内为计划有值的分录补回这四列（不动计划为空的列）。
    // 凭证重做（arap/voucher/redo）同用这里的值，往来明细 isignseq 另由 ArapVoucherRedoNorm 写成凭证期间。
    internal static class ArapVoucherParity
    {
        internal const string Uncontrolled = "! AR AP #";

        // 整张凭证一条 update 的列（参数是 Role("") 的四个值，先按非受控行写，受控行再按 RoleSet 改）。
        internal const string HeadSet = "bvalueedit=?, ccodecontrol=?, bPCSedit=?, bCusSupInput=?, bvouchmoneyhold=0, iprice=0, "
            + "ctext1=null, ctext2=null";

        // 一行按受控系统的列（参数是 Role(cother) 的四个值）。
        internal const string RoleSet = "bvalueedit=?, ccodecontrol=?, bPCSedit=?, bCusSupInput=?";

        // 补回 U8 应用服务按科目属性清空的四列（仅在行上原列为空时补入，cname 为 '-' 时同样补入，不覆盖已有值）。
        internal const string RestoreLineMetaSql = "update GL_accvouch set "
            + "csettle=case when ltrim(rtrim(isnull(csettle,N'')))=N'' then coalesce(nullif(?,N''),csettle) else csettle end, "
            + "cn_id=case when ltrim(rtrim(isnull(cn_id,N'')))=N'' then coalesce(nullif(?,N''),cn_id) else cn_id end, "
            + "dt_date=coalesce(dt_date, cast(convert(date, nullif(?,N''), 23) as datetime)), "
            + "cname=case when ltrim(rtrim(isnull(cname,N''))) in (N'',N'-') then coalesce(nullif(?,N''),cname) else cname end"
            + GlState.KeyWhere + " and inid=? and isnull(ibook,0)=0";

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

        // 抽出计划中四列至少有一列非空的分录：[entry, settle, docNo, docDate, op]（纯函数，--selftest 直接覆盖）。
        internal static List<object[]> LineMetaUpdates(GlDraft draft, Dictionary<int, string> operators)
        {
            List<object[]> list = new List<object[]>();
            if (draft == null || draft.Lines == null)
            {
                return list;
            }
            for (int i = 0; i < draft.Lines.Count; i++)
            {
                GlLine line = draft.Lines[i];
                int entry = i + 1;
                string settle = Clean(line.Settle);
                string docNo = Clean(line.DocNo);
                string docDate = Clean(line.DocDate);
                string op = OperatorOf(operators, entry);
                if (settle.Length > 0 || docNo.Length > 0 || docDate.Length > 0 || op.Length > 0)
                {
                    list.Add(new object[] { entry, settle, docNo, docDate, op });
                }
            }
            return list;
        }

        // 回写事务内补回 csettle / cn_id / dt_date / cname（应收应付制单、处理制单、引擎制单、重做、存货核算制单共用）。
        public static void RestoreLineMeta(object conn, GlKey key, GlDraft draft, Dictionary<int, string> operators)
        {
            List<object[]> updates = LineMetaUpdates(draft, operators);
            for (int i = 0; i < updates.Count; i++)
            {
                object[] item = updates[i];
                object[] head = new object[] { item[1], item[2], item[3], item[4] };
                GlSql.Exec(conn, RestoreLineMetaSql, GlSql.With(GlSql.With(head, GlSql.KeyArgs(key)), new object[] { item[0] }));
            }
        }

        // 提交后回读核对计划中有值的 csettle / cn_id / dt_date / cname（不符返回原因，相符返回 null）。
        internal static string LineMetaMismatch(VoucherPlan plan, List<Dictionary<string, object>> rows)
        {
            List<GlLine> lines = plan.Draft.Lines;
            if (rows.Count != lines.Count)
            {
                return "回读分录行数不符";
            }
            for (int i = 0; i < rows.Count; i++)
            {
                string problem = EntryMetaMismatch(lines[i], OperatorOf(plan.Operators, i + 1), rows[i]);
                if (problem != null)
                {
                    return "第 " + (i + 1).ToString(CultureInfo.InvariantCulture) + " 行分录" + problem;
                }
            }
            return null;
        }

        static string EntryMetaMismatch(GlLine line, string op, Dictionary<string, object> row)
        {
            string settle = Clean(line.Settle);
            if (settle.Length > 0 && !Same(CoRows.Col(row, "csettle"), settle))
            {
                return "的结算方式回读不符";
            }
            string docNo = Clean(line.DocNo);
            if (docNo.Length > 0 && !Same(CoRows.Col(row, "cn_id"), docNo))
            {
                return "的票号回读不符";
            }
            string docDate = Clean(line.DocDate);
            if (docDate.Length > 0 && Clean(CoRows.Col(row, "dt_date")) != docDate)
            {
                return "的票据日期回读不符";
            }
            if (op.Length > 0 && !Same(CoRows.Col(row, "cname"), op))
            {
                return "的业务员回读不符";
            }
            return null;
        }

        static string OperatorOf(Dictionary<int, string> operators, int entry)
        {
            string op;
            return operators != null && operators.TryGetValue(entry, out op) ? Clean(op) : "";
        }

        static string Clean(string value)
        {
            return (value ?? "").Trim();
        }

        static bool Same(string a, string b)
        {
            return string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);
        }
    }
}
