using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 修改后的一行。Row 是 GetVouchData 载入的 z:row（新增行为 null）；Op 为 ""（不动）、update、delete、add。
    // Line 的金额、税率、iType 是修改后的值，Line.Fields 只含调用方这次送来、要写进 DOM 的字段。
    // AmountGiven：这次送了金额或税率，才重写金额与税额拆分；只改备注、部门等时保留 U8 行上的税额列。
    internal sealed class ArapEditRow
    {
        public object Row;
        public int Id;
        public string Op;
        public ArapLine Line;
        public string ExpectedDw;
        public bool TypeGiven;
        public bool AmountGiven;
        public Dictionary<string, string> Refs;
        // 修改前行上的币种和金额（新增行为空），表头原币按差额调整用（ArapLineFx.ForEdit）；At 是该行在请求 lines 里的下标，-1 为不动的行。
        public string OldCurrency;
        public decimal OldRate;
        public decimal OldAmt;
        public decimal OldAmtF;
        public int At = -1;
    }

    // Input.Head：修改后的表头（新增行的缺省和档案检查用）；Input.Lines：保留下来的行，Sum / SumF 是它们的合计。
    internal sealed class ArapEditPlan
    {
        public ArapInput Input;
        public Dictionary<string, string> HeadSet;
        public List<ArapEditRow> Rows;
        public string OldDate;
        public string OldDw;
        public bool DwChanged;
        public string OldCurrency;
        public decimal OldRate;
        public bool FxChanged;
        // 载入时的表头本币、原币合计（外币单据只改备注等时原样保留）。
        public decimal OldSum;
        public decimal OldSumF;
    }

    internal static class ArapEditBuild
    {
        const string HeadRefs = "cdwcode,cdeptcode,cperson,csscode,ccode,citem_class,citemcode,cdigest";
        const string CloseRefs = "ckm,cdepcode,cpersoncode,cxmclass,cxm";
        const string VouchRefs = "ccode,cdeptcode,cperson,citem_class,citemcode";

        // home：账套本位币（WorkContext.HomeCurrency）。
        public static ArapEditPlan Build(ArapSpec spec, VoucherKind kind, ArapEditReq req, object headRow, List<object> body, string home)
        {
            ArapEditPlan plan = new ArapEditPlan();
            plan.HeadSet = req.Head;
            plan.Input = HeadInput(req, headRow, plan, home);
            plan.Rows = new List<ArapEditRow>();
            Dictionary<int, ArapEditOp> byId = Targets(req, body, kind.LineIdColumn);
            for (int i = 0; i < body.Count; i++)
            {
                int lineId = LineId(body[i], kind.LineIdColumn);
                ArapEditOp op;
                byId.TryGetValue(lineId, out op);
                ArapEditRow r = Existing(spec, plan, body[i], lineId, op);
                r.At = op == null ? -1 : req.Ops.IndexOf(op);
                plan.Rows.Add(r);
            }
            for (int i = 0; i < req.Ops.Count; i++)
            {
                if (req.Ops[i].Op == "add")
                {
                    ArapEditRow r = Added(spec, plan.Input, req.Ops[i]);
                    r.At = i;
                    plan.Rows.Add(r);
                }
            }
            Totals(plan);
            LineCap.RequireMerged(plan.Input.Lines.Count, body.Count, LineCap.Max);
            return plan;
        }

        // 档案检查（ArapRefs.Check）的输入：修改后的表头和保留行的科目、部门、业务员、项目。
        public static ArapInput CheckInput(ArapEditPlan plan)
        {
            ArapInput check = new ArapInput();
            check.Head = plan.Input.Head;
            check.Date = plan.Input.Date;
            check.Currency = plan.Input.Currency;
            check.Rate = plan.Input.Rate;
            check.Lines = new List<ArapLine>();
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                if (plan.Rows[i].Op != "delete")
                {
                    ArapLine line = new ArapLine();
                    line.Fields = plan.Rows[i].Refs;
                    line.Currency = plan.Rows[i].Line.Currency;
                    check.Lines.Add(line);
                }
            }
            return check;
        }

        static ArapInput HeadInput(ArapEditReq req, object headRow, ArapEditPlan plan, string home)
        {
            ArapInput input = new ArapInput();
            input.Home = home;
            input.Head = Pick(headRow, HeadRefs);
            plan.OldDw = DomRows.Get(headRow, "cDwCode").Trim();
            foreach (KeyValuePair<string, string> pair in req.Head)
            {
                input.Head[pair.Key] = pair.Value;
            }
            plan.DwChanged = req.Head.ContainsKey("cdwcode")
                && !string.Equals(input.Head["cdwcode"], plan.OldDw, StringComparison.OrdinalIgnoreCase);
            plan.OldDate = Day(DomRows.Get(headRow, "dVouchDate"));
            string date;
            input.Date = req.Head.TryGetValue("dvouchdate", out date) ? date : plan.OldDate;
            plan.OldSum = Dec(DomRows.Get(headRow, "iAmount"));
            plan.OldSumF = Dec(DomRows.Get(headRow, "iAmount_f"));
            HeadFx(req, headRow, plan, input, home);
            input.Lines = new List<ArapLine>();
            return input;
        }

        static void HeadFx(ArapEditReq req, object headRow, ArapEditPlan plan, ArapInput input, string home)
        {
            string oldCur = DomRows.Get(headRow, "cexch_name").Trim();
            plan.OldCurrency = oldCur.Length == 0 ? home : oldCur;
            plan.OldRate = Rate(DomRows.Get(headRow, "iExchRate"));
            if (plan.OldRate <= 0m && plan.OldCurrency == home)
            {
                plan.OldRate = 1m;
            }
            string newCur;
            input.Currency = req.Head.TryGetValue("cexch_name", out newCur) ? newCur : plan.OldCurrency;
            bool curChanged = !string.Equals(input.Currency, plan.OldCurrency, StringComparison.Ordinal);
            input.Rate = PickHeadRate(req, plan, input, curChanged);
            plan.FxChanged = curChanged || input.Rate != plan.OldRate;
        }

        static decimal PickHeadRate(ArapEditReq req, ArapEditPlan plan, ArapInput input, bool curChanged)
        {
            string newRate;
            decimal rate;
            if (req.Head.TryGetValue("iexchrate", out newRate))
            {
                rate = ArapReq.RateValue(newRate, ArapReq.IsForeign(input), ArapReq.IsHome(input), input.Currency);
            }
            else if (curChanged && ArapReq.IsHome(input))
            {
                plan.HeadSet["iexchrate"] = "1";
                return 1m;
            }
            else if (curChanged && ArapReq.IsForeign(input))
            {
                throw BridgeException.BadField("head.iexchrate", "外币必须给汇率");
            }
            else
            {
                rate = plan.OldRate;
            }
            if (rate <= 0m && ArapReq.IsForeign(input))
            {
                throw new BridgeException(409, "state_mismatch", "单据汇率无效，不能修改");
            }
            return rate <= 0m ? 1m : rate;
        }

        static Dictionary<int, ArapEditOp> Targets(ArapEditReq req, List<object> body, string lineCol)
        {
            HashSet<int> have = new HashSet<int>();
            for (int i = 0; i < body.Count; i++)
            {
                have.Add(LineId(body[i], lineCol));
            }
            Dictionary<int, ArapEditOp> byId = new Dictionary<int, ArapEditOp>();
            for (int i = 0; i < req.Ops.Count; i++)
            {
                ArapEditOp op = req.Ops[i];
                if (op.Op == "add")
                {
                    continue;
                }
                if (!have.Contains(op.LineId))
                {
                    throw new BridgeException(400, "bad_request", "明细行不存在");
                }
                byId[op.LineId] = op;
            }
            return byId;
        }

        static ArapEditRow Existing(ArapSpec spec, ArapEditPlan plan, object row, int lineId, ArapEditOp op)
        {
            ArapInput input = plan.Input;
            ArapEditRow r = new ArapEditRow();
            r.Row = row;
            r.Id = lineId;
            r.Op = op == null ? "" : op.Op;
            ArapLine line = Loaded(spec, row, r.Op == "update" ? op.Fields : null);
            r.Line = line;
            r.OldCurrency = line.Currency;
            r.OldRate = spec.Close ? 0m : Rate(DomRows.Get(row, "iExchRate"));
            r.OldAmt = line.Amt;
            r.OldAmtF = line.AmtF;
            if (r.Op == "update")
            {
                Revise(spec, input, r);
            }
            SyncDw(spec, plan, row, r);
            SyncFx(spec, plan, r);
            r.Refs = Pick(row, spec.Close ? CloseRefs : VouchRefs);
            foreach (KeyValuePair<string, string> pair in line.Fields)
            {
                r.Refs[pair.Key] = pair.Value;
            }
            return r;
        }

        // 改表头 cDwCode 时 SaveVouch 不会自动同步未改动的表体行（实测），桥同步更新全部未删除行的往来单位：
        // 收付款单同步 cCusVen，应收单 / 应付单同步 cDwCode。
        static void SyncDw(ArapSpec spec, ArapEditPlan plan, object row, ArapEditRow r)
        {
            if (!plan.DwChanged || r.Op == "delete")
            {
                return;
            }
            string next = plan.Input.Head["cdwcode"];
            if (spec.Close)
            {
                string cur = DomRows.Get(row, "cCusVen").Trim();
                string explicitVal;
                if (r.Line.Fields.TryGetValue("ccusven", out explicitVal) && explicitVal.Trim().Length > 0)
                {
                    r.ExpectedDw = explicitVal.Trim();
                }
                else if (cur.Length == 0 || string.Equals(cur, plan.OldDw, StringComparison.OrdinalIgnoreCase))
                {
                    r.Line.Fields["ccusven"] = next;
                    r.Op = "update";
                    r.ExpectedDw = next;
                }
                else
                {
                    r.ExpectedDw = cur;
                }
                return;
            }
            if (!r.Line.Fields.ContainsKey("cdwcode"))
            {
                r.Line.Fields["cdwcode"] = next;
                if (r.Op == "")
                {
                    r.Op = "update";
                }
            }
            r.ExpectedDw = r.Line.Fields["cdwcode"].Trim();
        }

        // 表头换币种或汇率时，本次没重给金额 / 行币种的保留行按新币种汇率重算。
        static void SyncFx(ArapSpec spec, ArapEditPlan plan, ArapEditRow r)
        {
            if (!plan.FxChanged || r.Op == "delete" || r.AmountGiven || r.Line.ExplicitFx)
            {
                return;
            }
            ArapInput input = plan.Input;
            if (spec.Close)
            {
                if (ArapReq.IsHome(input))
                {
                    r.Line.AmtF = r.Line.Amt;
                }
                else
                {
                    r.Line.Amt = decimal.Round(r.Line.AmtF * input.Rate, 2, MidpointRounding.AwayFromZero);
                }
            }
            else if (ArapReq.IsHome(input))
            {
                r.Line.Currency = input.Home;
                r.Line.Rate = 1m;
                r.Line.AmtF = r.Line.Amt;
            }
            else
            {
                ArapInput was = new ArapInput();
                was.Home = input.Home;
                was.Currency = plan.OldCurrency;
                was.Rate = plan.OldRate > 0m ? plan.OldRate : 1m;
                decimal orig = ArapLineFx.StoredOrig(r.OldCurrency, r.OldAmt, r.OldAmtF, was);
                r.Line.AmtF = orig;
                r.Line.Amt = decimal.Round(orig * input.Rate, 2, MidpointRounding.AwayFromZero);
                r.Line.Derived = true;
                r.Line.Currency = null;
            }
            r.AmountGiven = true;
            if (r.Op == "")
            {
                r.Op = "update";
            }
        }

        // 载入行上现有的金额、税率、iType；Fields 是这次要改的字段（不改为空）。
        static ArapLine Loaded(ArapSpec spec, object row, Dictionary<string, string> fields)
        {
            ArapLine line = new ArapLine();
            line.Fields = fields == null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(fields, StringComparer.OrdinalIgnoreCase);
            line.Amt = Dec(DomRows.Get(row, spec.Close ? "iAmt" : "iAmount"));
            line.AmtF = Dec(DomRows.Get(row, spec.Close ? "iAmt_f" : "iAmount_f"));
            line.TaxRate = spec.Close ? 0m : Dec(DomRows.Get(row, "iTaxRate"));
            line.Type = spec.Close && DomRows.Get(row, "iType").Trim() == "1" ? 1 : 0;
            // 载入形态的标记：外币单据里行币种不同于表头时 AmtF 是本币（ArapLineFx.LoadedOrig 折回原币）。
            line.Currency = spec.Close ? null : DomRows.Get(row, "cexch_name").Trim();
            return line;
        }

        // 修改行：给了金额或行币种/汇率才重算；税率、iType 给了才换。
        static void Revise(ArapSpec spec, ArapInput input, ArapEditRow r)
        {
            ArapLine line = r.Line;
            Dictionary<string, string> f = line.Fields;
            ArapInput scope = spec.Close ? input : LineScopeFor(input, line, f);
            ReviseAmounts(spec, scope, r, f);
            string rate = ArapReq.Take(f, "itaxrate");
            if (rate.Length > 0)
            {
                line.TaxRate = ArapReq.TaxRate(rate);
                r.AmountGiven = true;
            }
            string type = ArapReq.Take(f, "itype");
            if (type.Length > 0)
            {
                line.Type = ArapReq.LineType(type);
                r.TypeGiven = true;
            }
        }

        static ArapInput LineScopeFor(ArapInput input, ArapLine line, Dictionary<string, string> f)
        {
            string lcur = ArapReq.Take(f, "cexch_name");
            string lrate = ArapReq.Take(f, "iexchrate");
            if (lcur.Length == 0 && lrate.Length > 0 && !string.IsNullOrEmpty(line.Currency))
            {
                lcur = line.Currency;
            }
            return ArapLineFx.LineScope(input, line, lcur, lrate);
        }

        static void ReviseAmounts(ArapSpec spec, ArapInput scope, ArapEditRow r, Dictionary<string, string> f)
        {
            ArapLine line = r.Line;
            string local = spec.Close ? ArapReq.Take(f, "iamt") : ArapReq.OneOf(f, "iamount", "iamt");
            string foreign = spec.Close ? ArapReq.Take(f, "iamt_f") : ArapReq.OneOf(f, "iamount_f", "iamt_f");
            if (local.Length > 0 || foreign.Length > 0)
            {
                ArapReq.Amounts(scope, line, local, foreign, spec.Close ? "iAmt" : "iAmount");
                if (!line.ExplicitFx)
                {
                    line.Currency = null;
                }
                r.AmountGiven = true;
                return;
            }
            if (!line.ExplicitFx)
            {
                return;
            }
            if (ArapReq.IsHome(scope))
            {
                line.AmtF = line.Amt;
            }
            else
            {
                line.Amt = decimal.Round(line.AmtF * line.Rate, 2, MidpointRounding.AwayFromZero);
            }
            r.AmountGiven = true;
        }

        // 新旧单据日期是否跨月（按 yyyy-MM 比）。
        public static bool CrossMonth(ArapEditPlan plan)
        {
            return string.CompareOrdinal(plan.OldDate, 0, plan.Input.Date, 0, 7) != 0;
        }

        // 修改后单据日期的月份（Ap_CloseBill.iPeriod 的值）。
        public static int NewMonth(ArapEditPlan plan)
        {
            return int.Parse(plan.Input.Date.Substring(5, 2), CultureInfo.InvariantCulture);
        }

        static ArapEditRow Added(ArapSpec spec, ArapInput input, ArapEditOp op)
        {
            ArapEditRow r = new ArapEditRow();
            r.Op = "add";
            r.Line = ArapReq.LineFor(spec, input, op.Raw);
            r.Refs = new Dictionary<string, string>(r.Line.Fields, StringComparer.OrdinalIgnoreCase);
            return r;
        }

        static void Totals(ArapEditPlan plan)
        {
            ArapInput input = plan.Input;
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                ArapEditRow r = plan.Rows[i];
                if (r.Op == "delete")
                {
                    continue;
                }
                input.Sum += r.Line.Amt;
                input.SumF += r.Line.AmtF;
                input.Lines.Add(r.Line);
            }
            if (input.Lines.Count == 0)
            {
                throw new BridgeException(400, "bad_request", "不能删除全部明细");
            }
        }

        static Dictionary<string, string> Pick(object row, string csv)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] keys = csv.Split(',');
            for (int i = 0; i < keys.Length; i++)
            {
                string value = DomRows.Get(row, keys[i]).Trim();
                if (value.Length > 0)
                {
                    map[keys[i]] = value;
                }
            }
            return map;
        }

        static int LineId(object row, string lineCol)
        {
            int id = CoRows.AsId(DomRows.Get(row, lineCol).Trim());
            if (id <= 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 返回的明细行缺少主键");
            }
            return id;
        }

        // DOM 里的日期可能带时间（yyyy-MM-ddTHH:mm:ss），取前 10 位。
        static string Day(string text)
        {
            string day = text == null ? "" : text.Trim();
            if (day.Length < 10)
            {
                throw new BridgeException(409, "u8_rejected", "U8 返回的单据日期无法识别");
            }
            day = day.Substring(0, 10);
            ArapReq.CheckDate(day);
            return day;
        }

        // iExchRate 是 float 列，读出来是 7.0999999999999996 这类二进制近似值；按 double 的 15 位有效数字还原成 7.1，
        // 与 U8 自己算 round(原币 × 汇率, 2) 时用的值一致（按浮点近似值算，2.15 × 汇率得 15.26，U8 要 15.27，报「借贷不平」）。
        internal static decimal Rate(string text)
        {
            decimal value = Dec(text);
            return value == 0m ? 0m : (decimal)(double)value;
        }

        internal static decimal Dec(string text)
        {
            string raw = text == null ? "" : text.Trim();
            if (raw.Length == 0)
            {
                return 0m;
            }
            decimal value;
            if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                throw new BridgeException(409, "u8_rejected", "U8 返回的金额无法识别 " + raw);
            }
            return value;
        }
    }
}
