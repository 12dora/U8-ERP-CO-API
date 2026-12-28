using System;
using System.Collections.Generic;

namespace U8Co
{
    // 复制凭证的源凭证分录：读法同红字冲销（GlReverseSrc.ReadLines / ReadCash，金额、原币按字符串取，数量与汇率定点小数），
    // 抄成新凭证的草稿：科目、摘要、借贷金额、数量、币种、汇率、原币、辅助核算（部门、人员、客户、供应商、项目）、结算方式、票号、
    // 票据日期、现金流量项目与金额原样复制，金额不取负。
    // 不复制来源与关联：coutsysname、coutno_id、cblueoutno_id、coutbillsign、coutid、coutsign、业务员、备注，
    // 也不复制自定义项（凭证导入的报文不带自定义项，同新增）；这些在新凭证上都是空的，新凭证是总账手工凭证。
    internal static class GlCopySrc
    {
        // 源凭证带着桥写不进新凭证的内容时 409：数量不在金额同一边、有原币却没有汇率。
        public static void Gate(List<Dictionary<string, object>> rows)
        {
            foreach (Dictionary<string, object> row in rows)
            {
                string at = "源凭证第 " + GlSql.Col(row, "inid") + " 行";
                bool debit = GlSql.Money(row, "md") != 0;
                if (GlReverseSrc.Dec(row, debit ? "nc" : "nd") != 0)
                {
                    throw GlState.Refuse(at + "的数量与金额不在同一方向，不能复制，请在 U8 客户端复制");
                }
                if (FcWithoutRate(row))
                {
                    throw GlState.Refuse(at + "有原币金额但汇率为 0，不能复制，请在 U8 客户端复制");
                }
            }
        }

        // 有币种、原币不为 0 而汇率为 0：保存后回读必然对不上（报文只在汇率大于 0 时写原币）。
        static bool FcWithoutRate(Dictionary<string, object> row)
        {
            if (GlSql.Col(row, "exch").Length == 0 || GlReverseSrc.Dec(row, "rate") > 0)
            {
                return false;
            }
            return GlSql.Money(row, "md_f") != 0 || GlSql.Money(row, "mc_f") != 0;
        }

        // sign：新凭证的类别；date：新凭证日期（已定）。
        public static GlDraft Draft(string sign, string date, List<Dictionary<string, object>> rows,
            List<Dictionary<string, object>> cash)
        {
            GlDraft draft = new GlDraft();
            draft.Sign = sign;
            draft.Date = date;
            draft.Attachments = Math.Max(0, GlSql.Int(rows[0], "idoc"));
            foreach (Dictionary<string, object> row in rows)
            {
                draft.Lines.Add(Line(row, cash));
            }
            return draft;
        }

        static GlLine Line(Dictionary<string, object> row, List<Dictionary<string, object>> cash)
        {
            GlLine line = new GlLine();
            line.Account = GlSql.Col(row, "ccode");
            line.Digest = GlSql.Col(row, "dg");
            line.Debit = GlSql.Money(row, "md");
            line.Credit = GlSql.Money(row, "mc");
            bool debit = line.Debit != 0;
            line.Dept = GlSql.Col(row, "dept");
            line.Person = GlSql.Col(row, "person");
            line.Customer = GlSql.Col(row, "cus");
            line.Supplier = GlSql.Col(row, "sup");
            line.ItemClass = GlSql.Col(row, "icls");
            line.Item = GlSql.Col(row, "item");
            line.Settle = GlSql.Col(row, "settle");
            line.DocNo = GlSql.Col(row, "docno");
            line.DocDate = GlSql.Col(row, "docdate");
            line.Currency = GlSql.Col(row, "exch");
            line.Rate = line.Currency.Length > 0 ? GlReverseSrc.Dec(row, "rate") : 0;
            line.HasFc = line.Currency.Length > 0;
            line.Fc = line.Rate > 0 ? GlSql.Money(row, debit ? "md_f" : "mc_f") : 0;
            line.Qty = GlReverseSrc.Dec(row, debit ? "nd" : "nc");
            line.Flows = Flows(GlSql.Col(row, "inid"), cash);
            return line;
        }

        static List<GlFlow> Flows(string entry, List<Dictionary<string, object>> cash)
        {
            List<GlFlow> list = new List<GlFlow>();
            foreach (Dictionary<string, object> c in cash)
            {
                if (GlSql.Col(c, "inid") != entry)
                {
                    continue;
                }
                GlFlow flow = new GlFlow();
                flow.Item = GlSql.Col(c, "item");
                flow.Debit = GlSql.Money(c, "md");
                flow.Credit = GlSql.Money(c, "mc");
                list.Add(flow);
            }
            return list;
        }
    }
}
