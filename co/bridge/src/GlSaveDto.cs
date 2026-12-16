using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 经 U8 应用服务保存的一张总账凭证（gl/vouchers/create、update、copy；GlSaveSvc）：键（No 为 0 表示自动编号，U8 保存时取号）、
    // 类别序号 isignseq、草稿、[制单日期, 制单人]、修改时从原凭证带过来的字段（新增为 null）和原凭证的外部业务号。
    internal sealed class GlSaveAsk
    {
        public GlKey Key;
        public int Seq;
        public GlDraft Draft;
        public string Date = "";
        public string Maker = "";
        public GlCarry Carry;
        public string OutNo = "";
        // 每条分录对应科目的受控系统（code.cother，与 Draft.Lines 同长；修改 AR / AP 凭证时给新增或换科目的行定受控标志）。
        public List<string> Roles;
        // 保存前凭证号已知（修改、手工编号的新增）：回读按键找；否则（自动编号的新增）按内容在本期本类别里找。
        public bool Known;

        public bool Update
        {
            get { return Carry != null; }
        }

        internal static GlSaveAsk Of(GlKey key, int seq, GlDraft draft, string[] when, GlCarry carry)
        {
            GlSaveAsk ask = new GlSaveAsk();
            ask.Key = key;
            ask.Seq = seq;
            ask.Draft = draft;
            ask.Date = when[0];
            ask.Maker = when[1];
            ask.Carry = carry;
            ask.Known = carry != null;
            return ask;
        }
    }

    // voucher/SaveVoucher 的 VoucherDto JSON（照 U8 客户端，不在进程内加载 U8 程序集）。字段与凭证导入报文（GlXml.Envelope）一一对应，
    // 并补上 EAI 会写、U8 应用服务不会自己填的列（测试账套逐列核对）：ioutperiod = 期间，bvouchAddordele、bvouchmoneyhold 为 1。
    // 表头的这些字段 U8 保存时抄到每条分录上。空值一律不送。仍与 EAI 不同的（实测）：空备注 ctext1 / ctext2 存 NULL（同 U8 客户端，
    // EAI 存空串；修改时非空的原备注照送）；GL_CashTable 的 md_f / mc_f / nd_s / nc_s 存 0（EAI 为 NULL）。
    internal static class GlSaveDto
    {
        public static string Json(GlSaveAsk ask)
        {
            Dictionary<string, object> head = Head(ask);
            List<object> details = new List<object>();
            List<object> flows = new List<object>();
            string status = ask.Update ? "Update" : "Insert";
            for (int i = 0; i < ask.Draft.Lines.Count; i++)
            {
                GlLine line = ask.Draft.Lines[i];
                string role = ask.Roles != null && i < ask.Roles.Count ? ask.Roles[i] : "";
                GlCarryLine det = ask.Carry == null ? null : ask.Carry.DetailAt(i + 1, line.Account, role);
                string[] old = ask.Carry == null ? GlCarry.Empty : ask.Carry.At(i + 1);
                details.Add(Line(line, i + 1, old, det, status));
                Flows(flows, line, i + 1);
            }
            head["details"] = details;
            head["cashflows"] = flows;
            return new JavaScriptSerializer().Serialize(head);
        }

        static Dictionary<string, object> Head(GlSaveAsk ask)
        {
            GlKey key = ask.Key;
            int yp = YPeriod(key);
            Dictionary<string, object> h = new Dictionary<string, object>();
            h["_status"] = ask.Update ? "Update" : "Insert";
            if (ask.Update)
            {
                h["id"] = Id(yp, ask.Seq, key.No);
            }
            h["iyear"] = key.Year;
            h["iperiod"] = key.Period;
            h["iYPeriod"] = yp;
            h["csign"] = key.Sign;
            h["isignseq"] = ask.Seq;
            if (key.No > 0)
            {
                h["ino_id"] = key.No;
            }
            h["cbill"] = ask.Maker;
            h["dbill_date"] = Day(ask.Date);
            h["idoc"] = ask.Draft.Attachments;
            Put(h, "ctext1", ask.Carry == null ? "" : ask.Carry.Memo1);
            Put(h, "ctext2", ask.Carry == null ? "" : ask.Carry.Memo2);
            Put(h, "coutsign", ask.Carry == null ? "" : ask.Carry.OutSign);
            ArapHead(h, ask);
            Put(h, "coutno_id", OutNoOf(ask));
            return h;
        }

        // 应收 / 应付凭证修改时保留原来源表头列；普通总账凭证沿用缺省（ioutperiod = 期间，两个标志为 true）。
        static void ArapHead(Dictionary<string, object> h, GlSaveAsk ask)
        {
            GlCarry c = ask.Carry;
            if (c != null && c.IsArap)
            {
                Put(h, "coutsysname", c.OutSys);
                Put(h, "coutaccset", c.OutAccSet);
                if (c.OutYear > 0)
                {
                    h["ioutyear"] = c.OutYear;
                }
                h["ioutperiod"] = c.OutPeriod > 0 ? c.OutPeriod : ask.Key.Period;
                h["bvouchAddordele"] = c.AddOrDele;
                h["bvouchmoneyhold"] = c.MoneyHold;
                return;
            }
            h["ioutperiod"] = ask.Key.Period;
            h["bvouchAddordele"] = true;
            h["bvouchmoneyhold"] = true;
        }

        // 修改时送原凭证的外部业务号，保留原号（不送则 U8 写 NULL；EAI 修改每次换新号）。新增不送，U8 自己取号。
        // 沿用原号（所有者 11-29 定，同 U8 客户端修改凭证）。
        internal static string OutNoOf(GlSaveAsk ask)
        {
            return ask.Update ? (ask.OutNo ?? "") : "";
        }

        // old：原凭证同一分录号上的 [原始单据类型, 原始单据号, 业务员]（→ coutbillsign / coutid / cname）；
        // det：应收 / 应付凭证的分录来源与编辑标志（普通总账凭证为 null）。
        static Dictionary<string, object> Line(GlLine line, int inid, string[] old, GlCarryLine det, string status)
        {
            bool debit = line.Debit != 0;
            decimal[] sides = Sides(line);
            decimal amount = debit ? sides[0] : sides[1];
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["_status"] = status;
            d["inid"] = inid;
            d["ccode"] = line.Account;
            d["cdigest"] = line.Digest;
            d["md"] = sides[0];
            d["mc"] = sides[1];
            Foreign(d, line, debit, amount);
            Quantity(d, line, debit, amount);
            Put(d, "csettle", line.Settle);
            Put(d, "cn_id", line.DocNo);
            Put(d, "dt_date", string.IsNullOrEmpty(line.DocDate) ? "" : Day(line.DocDate));
            Put(d, "cdept_id", line.Dept);
            Put(d, "cperson_id", line.Person);
            Put(d, "ccus_id", line.Customer);
            Put(d, "csup_id", line.Supplier);
            Put(d, "citem_class", line.ItemClass);
            Put(d, "citem_id", line.Item);
            if (det != null)
            {
                ArapDetail(d, det);
            }
            else
            {
                Put(d, "cname", old[2]);
                Put(d, "coutbillsign", old[0]);
                Put(d, "coutid", old[1]);
            }
            return d;
        }

        static void ArapDetail(Dictionary<string, object> d, GlCarryLine det)
        {
            Put(d, "cname", det.Op);
            Put(d, "coutbillsign", det.BillType);
            Put(d, "coutid", det.BillId);
            Put(d, "doutbilldate", string.IsNullOrEmpty(det.OutBillDate) ? "" : Day(det.OutBillDate));
            Put(d, "doutdate", string.IsNullOrEmpty(det.OutDate) ? "" : Day(det.OutDate));
            d["bvalueedit"] = det.ValueEdit;
            d["bcodeedit"] = det.CodeEdit;
            d["bvouchedit"] = det.VouchEdit;
            d["bPCSedit"] = det.PcsEdit;
            d["bCusSupInput"] = det.CusSupInput;
            Put(d, "ccodecontrol", det.CodeControl);
        }

        // [md, mc]：借方有数（含红字负数）就记借方，否则记贷方（同 GlXml.Entry），两位小数。回读核对（GlSaveCheck）用同一口径。
        internal static decimal[] Sides(GlLine line)
        {
            bool debit = line.Debit != 0;
            decimal amount = Money(debit ? line.Debit : line.Credit);
            return debit ? new decimal[] { amount, 0m } : new decimal[] { 0m, amount };
        }

        // 币种、汇率、原币：有汇率时本方向写原币（调用方给了原币就用它，否则本币 / 汇率，两位小数），另一方向不写。
        static void Foreign(Dictionary<string, object> d, GlLine line, bool debit, decimal amount)
        {
            Put(d, "cexch_name", line.Currency);
            if (line.Rate <= 0)
            {
                return;
            }
            d["nfrat"] = line.Rate;
            d[debit ? "md_f" : "mc_f"] = Money(line.Fc != 0 ? line.Fc : amount / line.Rate);
        }

        // 数量写在本方向，单价 = 本币 / 数量（六位小数，同 GlXml 的 unit_price）。
        static void Quantity(Dictionary<string, object> d, GlLine line, bool debit, decimal amount)
        {
            if (line.Qty == 0)
            {
                return;
            }
            d[debit ? "nd_s" : "nc_s"] = line.Qty;
            d["iprice"] = decimal.Round(amount / line.Qty, 6, MidpointRounding.AwayFromZero);
        }

        // 现金流量：分录号、项目、本币借贷、该分录的科目（类别、辅助项、原币由 U8 保存时按分录补）。
        static void Flows(List<object> list, GlLine line, int inid)
        {
            foreach (GlFlow flow in line.Flows)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["inid"] = inid;
                one["ccashitem"] = flow.Item;
                one["md"] = Money(flow.Debit);
                one["mc"] = Money(flow.Credit);
                one["ccode"] = line.Account;
                list.Add(one);
            }
        }

        // U8 保存成功的回应 {"id":"<iYPeriod>-<isignseq>-<ino_id>"}：返回凭证号；没有 id（或为空串）返回 0；
        // id 不是这个格式、或年度期间、类别序号与请求不符返回 -1。
        internal static int NoOf(string body, int yp, int seq)
        {
            object raw;
            Dictionary<string, object> map = Map(body);
            if (map == null || !map.TryGetValue("id", out raw) || raw == null)
            {
                return 0;
            }
            string text = Convert.ToString(raw, CultureInfo.InvariantCulture).Trim();
            if (text.Length == 0)
            {
                return 0;
            }
            string[] parts = text.Split('-');
            if (parts.Length != 3 || parts[0] != Int(yp) || parts[1] != Int(seq))
            {
                return -1;
            }
            int no;
            return int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out no) && no > 0 ? no : -1;
        }

        static Dictionary<string, object> Map(string body)
        {
            try
            {
                return new JavaScriptSerializer().DeserializeObject(body ?? "") as Dictionary<string, object>;
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        internal static int YPeriod(GlKey key)
        {
            return key.Year * 100 + key.Period;
        }

        internal static string Id(int yp, int seq, int no)
        {
            return Int(yp) + "-" + Int(seq) + "-" + Int(no);
        }

        static string Day(string date)
        {
            return date + "T00:00:00";
        }

        static decimal Money(decimal value)
        {
            return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        static void Put(Dictionary<string, object> map, string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                map[name] = value;
            }
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
