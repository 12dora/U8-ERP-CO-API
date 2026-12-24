using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的总账新增 / 修改请求部分：红字金额、借贷平衡、数量同号，以及红字分录的导入报文。不连库、不建 COM。
    internal static class GlReqSelfTest
    {
        public static void Run()
        {
            CheckRed();
            CheckRefuse();
            CheckXml();
        }

        static void CheckRed()
        {
            GlDraft negative = Parse(Line("debit", -5), Line("credit", -5));
            True("gl red total", negative.Lines[0].Debit == -5m && negative.Lines[1].Credit == -5m);
            GlDraft zero = Parse(Line("debit", 3), Line("debit", -3));
            True("gl zero total", zero.Lines[0].Debit == 3m && zero.Lines[1].Debit == -3m && zero.Lines[1].Credit == 0m);
            // 另一方填 0 与省略相同（API co_models_gl._one_side 同口径）。
            GlDraft other = Parse(With(Line("debit", -5), "credit", 0), Line("credit", -5));
            True("gl zero other side", other.Lines[0].Debit == -5m && other.Lines[0].Credit == 0m);
        }

        static void CheckRefuse()
        {
            Field("gl unbalanced", "lines", Line("debit", -5), Line("credit", 5));
            Field("gl zero amount", "lines.0.debit", Line("debit", 0), Line("credit", 0));
            Dictionary<string, object> both = Line("debit", -1);
            both["credit"] = -1;
            Field("gl both sides", "lines.0.debit", both, Line("credit", -1));
            Field("gl qty sign", "lines.0.qty", With(Line("debit", -5), "qty", 2), Line("credit", -5));
            Field("gl qty zero", "lines.0.qty", With(Line("debit", 5), "qty", 0), Line("credit", 5));
        }

        static void CheckXml()
        {
            Dictionary<string, object> red = With(Line("debit", -5), "qty", -2);
            red["currency"] = "外币A";
            red["rate"] = 2;
            GlKey key = new GlKey();
            key.Year = 2026;
            key.Period = 1;
            key.Sign = "转";
            string xml = GlXml.Envelope(true, key, Parse(red, Line("credit", -5)), "2026-01-31", "张三", null);
            True("gl red xml amount", xml.Contains("<natural_debit_currency>-5.00</natural_debit_currency>")
                && xml.Contains("<natural_credit_currency>-5.00</natural_credit_currency>"));
            True("gl red xml qty", xml.Contains("<debit_quantity>-2</debit_quantity>") && xml.Contains("<unit_price>2.5</unit_price>"));
            True("gl red xml fc", xml.Contains("<primary_debit_amount>-2.50</primary_debit_amount>"));
        }

        static GlDraft Parse(Dictionary<string, object> first, Dictionary<string, object> second)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["sign"] = "转";
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["head"] = head;
            body["lines"] = new object[] { first, second };
            return GlReq.Draft(body);
        }

        static Dictionary<string, object> Line(string side, int amount)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["account"] = "6602";
            line["digest"] = "摘要";
            line[side] = amount;
            return line;
        }

        static Dictionary<string, object> With(Dictionary<string, object> line, string name, object value)
        {
            line[name] = value;
            return line;
        }

        static void Field(string name, string field, Dictionary<string, object> first, Dictionary<string, object> second)
        {
            try
            {
                Parse(first, second);
            }
            catch (BridgeException ex)
            {
                if (ex.Status == 400 && ex.Field == field)
                {
                    return;
                }
            }
            throw new InvalidOperationException(name);
        }

        static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
