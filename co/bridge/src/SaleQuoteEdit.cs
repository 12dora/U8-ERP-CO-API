using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售报价单修改（SaleQuoteCo.Update）：在 GetVoucherData 读出的 DOM 上改表头、按 op 增删改行，之后 Save 状态 1。
    // 行：{"op":"update","line_id":AutoID,…字段} 改已有行（改了数量、件数、换算率、价格或税率时单行 BodyCheck 重算；
    // 只给件数按件数算，回写数量）；已有行不能换存货、计量单位或单位组（400，请删行后加行）；
    // {"op":"delete","line_id":AutoID} 删行（不能删光）；{"op":"add",…字段} 加行（必填 cinvcode、iquantity，
    // bsaleprice 按账套选项，计量单位按存货档案，单行 BodyCheck）。字段名单同新增（SaleQuoteFields），须在模板里。
    // 表头改了币种或汇率：所有未删的行按行上的数量和价格重算（同销售订单修改），没改的行也标 M 一起保存。
    internal static class SaleQuoteEdit
    {
        internal static void Apply(WorkContext ctx, object co, object[] doms, int id, Dictionary<string, object> head,
            object[] lines)
        {
            List<object> heads = DomRows.RowsOf(doms[0]);
            if (heads.Count != 1)
            {
                throw new BridgeException(409, "state_mismatch", "U8 返回的表头行数不是 1");
            }
            object headRow = heads[0];
            bool rate = Has(head, "iexchrate") || Has(head, "cexch_name");
            Write(doms[0], headRow, SaleQuoteFields.Map(head, Names(doms[0]), true));
            ClearBody(doms[1]);
            EditRun run = new EditRun();
            run.Ctx = ctx;
            run.Co = co;
            run.Doms = doms;
            run.Id = id;
            run.Kept = DomRows.RowsOf(doms[1]).Count;
            run.RowNo = MaxRowNo(doms[1]);
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    One(run, lines[i]);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
            if (run.Kept < 1)
            {
                throw new BridgeException(400, "bad_request", "不能删除全部明细");
            }
            if (rate)
            {
                RecalcOpen(co, doms);
            }
            DomRows.Set(doms[0], headRow, "editprop", "M");
            DomRows.Set(doms[0], headRow, "cmodifier", ctx.OperatorName ?? "");
            DomRows.Set(doms[0], headRow, "dmoddate", SaleQuoteCo.LoginDate(ctx));
            SaStamp.Modified(ctx, doms[0], headRow, DomRows.Schema(doms[0]), true);
        }

        static void One(EditRun run, object raw)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw new BridgeException(400, "bad_request", "表体行必须是对象");
            }
            string op = Values.Text(Take(map, "op")).Trim().ToLowerInvariant();
            Dictionary<string, object> fields = Strip(map);
            if (op == "add")
            {
                if (Take(map, "line_id") != null)
                {
                    throw BridgeException.BadField("line_id", "新增行不能带 line_id");
                }
                SaleQuoteFields.RequireLine(fields, "");
                run.RowNo = run.RowNo + 1;
                Add(run, fields);
                run.Kept = run.Kept + 1;
                return;
            }
            if (op != "update" && op != "delete")
            {
                throw BridgeException.BadField("op", "op 必须是 add、update 或 delete");
            }
            Existing(run, op, CoRows.AsId(Take(map, "line_id")), fields);
        }

        static void Existing(EditRun run, string op, int lineId, Dictionary<string, object> fields)
        {
            object body = run.Doms[1];
            object row = Find(body, lineId);
            if (row == null || run.Used.ContainsKey(lineId))
            {
                throw BridgeException.BadField("line_id", row == null ? "明细行不存在" : "明细行重复");
            }
            run.Used[lineId] = true;
            if (op == "delete")
            {
                if (fields.Count > 0)
                {
                    throw new BridgeException(400, "bad_request", "删除行只能带 line_id");
                }
                DomRows.Set(body, row, "editprop", "D");
                run.Kept = run.Kept - 1;
                return;
            }
            if (fields.Count == 0)
            {
                throw new BridgeException(400, "bad_request", "没有要修改的内容");
            }
            Dictionary<string, string> clean = SaleQuoteFields.Map(fields, Names(body), false);
            KeepUnits(clean, row);
            Write(body, row, clean);
            Calc(run.Co, run.Doms, row, fields);
            DomRows.Set(body, row, "editprop", "M");
        }

        static void Add(EditRun run, Dictionary<string, object> fields)
        {
            object[] doms = run.Doms;
            Dictionary<string, string> bodyFields = Names(doms[1]);
            Dictionary<string, string> clean = SaleQuoteFields.Map(fields, bodyFields, false);
            List<Dictionary<string, string>> one = new List<Dictionary<string, string>>();
            one.Add(clean);
            SoUnits.Fill(run.Ctx.Conn, bodyFields, one, HeadVals(doms[0]));
            object row = DomRows.AddRow(doms[1]);
            try
            {
                Write(doms[1], row, clean);
                DomRows.Set(doms[1], row, "id", Id(run.Id));
                DomRows.Set(doms[1], row, "irowno", Id(run.RowNo));
                DomRows.Set(doms[1], row, "editprop", "A");
                SaleTaxFlag.Fresh(run.Ctx, doms[1], row);
                Calc(run.Co, doms, row, fields);
                DomRows.Set(doms[1], row, "editprop", "A");
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        // 数量、件数、换算率、价格、税率任一改了就单行 BodyCheck（数量键在前，再按调用方给的价格键）。
        // 只给件数、没给数量时以件数为数量键（U8 回写数量），同销售订单修改。
        static void Calc(object co, object[] doms, object row, Dictionary<string, object> fields)
        {
            bool taxPrice = Has(fields, "itaxunitprice");
            bool unitPrice = Has(fields, "iunitprice");
            bool taxRate = Has(fields, "itaxrate");
            bool qty = Has(fields, "iquantity");
            bool num = Has(fields, "inum");
            bool unit = Has(fields, "iinvexchrate") || Has(fields, "cinvcode");
            if (!qty && !num && !unit && !taxPrice && !unitPrice && !taxRate)
            {
                return;
            }
            SalePrices flags = SaleCalc.Flags(taxPrice, unitPrice, taxRate);
            if (num && !qty)
            {
                SaleCalc.RecalcNum(co, doms[0], doms[1], row, flags);
                return;
            }
            SaleCalc.Recalc(co, doms[0], doms[1], row, flags);
        }

        // 已有行的存货、计量单位、单位组与原行不同时 400：U8 组件按存货重填单位属性的路径这里不走，换存货请删行后加行。
        static void KeepUnits(Dictionary<string, string> clean, object row)
        {
            string[] keys = UnitKeys;
            for (int i = 0; i < keys.Length; i++)
            {
                string sent;
                if (!clean.TryGetValue(keys[i], out sent) || sent == null)
                {
                    continue;
                }
                if (!string.Equals(sent.Trim(), DomRows.Get(row, keys[i]).Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw BridgeException.BadField(keys[i], "已有行不能改存货或计量单位，请删除该行后新增");
                }
            }
        }

        static readonly string[] UnitKeys = new string[] { "cinvcode", "cunitid", "cgroupcode", "igrouptype", "ccomunitcode" };

        // 表头汇率或币种变了：未删的行按行上数量和价格重算（SaleCalc.RecalcExisting）；没改的行标 M，新增行保持 A。
        static void RecalcOpen(object co, object[] doms)
        {
            List<object> rows = DomRows.RowsOf(doms[1]);
            for (int i = 0; i < rows.Count; i++)
            {
                string prop = DomRows.Get(rows[i], "editprop");
                if (prop == "D")
                {
                    continue;
                }
                SaleCalc.RecalcExisting(co, doms[0], doms[1], rows[i]);
                DomRows.Set(doms[1], rows[i], "editprop", prop == "A" ? "A" : "M");
            }
        }

        // 读出来的行 editprop 先清空：没改的行不随 Save 重写。
        static void ClearBody(object body)
        {
            List<object> rows = DomRows.RowsOf(body);
            for (int i = 0; i < rows.Count; i++)
            {
                DomRows.Set(body, rows[i], "editprop", "");
            }
        }

        static object Find(object body, int lineId)
        {
            if (lineId <= 0)
            {
                return null;
            }
            List<object> rows = DomRows.RowsOf(body);
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.AsId(DomRows.Get(rows[i], "autoid")) == lineId)
                {
                    return rows[i];
                }
            }
            return null;
        }

        static int MaxRowNo(object body)
        {
            int max = 0;
            List<object> rows = DomRows.RowsOf(body);
            for (int i = 0; i < rows.Count; i++)
            {
                int n;
                if (int.TryParse(DomRows.Get(rows[i], "irowno").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)
                    && n > max)
                {
                    max = n;
                }
            }
            return max < rows.Count ? rows.Count : max;
        }

        static void Write(object dom, object row, Dictionary<string, string> clean)
        {
            List<string> schema = DomRows.Schema(dom);
            foreach (KeyValuePair<string, string> pair in clean)
            {
                DomRows.Set(dom, row, pair.Key, pair.Value, schema);
            }
        }

        // 模板列名（行集 schema），不分大小写 → 原写法。
        static Dictionary<string, string> Names(object dom)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<string> schema = DomRows.Schema(dom);
            for (int i = 0; i < schema.Count; i++)
            {
                if (!map.ContainsKey(schema[i]))
                {
                    map[schema[i]] = schema[i];
                }
            }
            return map;
        }

        // 表头当前值（SoUnits.Fill 取单据日期等缺省用）。
        static Dictionary<string, string> HeadVals(object head)
        {
            Dictionary<string, string> vals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<object> rows = DomRows.RowsOf(head);
            if (rows.Count > 0)
            {
                vals["dDate"] = DomRows.Get(rows[0], "ddate");
            }
            return vals;
        }

        static object Take(Dictionary<string, object> map, string key)
        {
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
            return null;
        }

        static Dictionary<string, object> Strip(Dictionary<string, object> map)
        {
            Dictionary<string, object> copy = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, object> pair in map)
            {
                string low = pair.Key == null ? "" : pair.Key.ToLowerInvariant();
                if (low != "op" && low != "line_id")
                {
                    copy[pair.Key] = pair.Value;
                }
            }
            return copy;
        }

        static bool Has(Dictionary<string, object> map, string key)
        {
            object value = Take(map, key);
            return value != null && !(value is DBNull);
        }

        static string Id(int n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        sealed class EditRun
        {
            internal WorkContext Ctx;
            internal object Co;
            internal object[] Doms;
            internal int Id;
            internal int Kept;
            internal int RowNo;
            internal Dictionary<int, bool> Used = new Dictionary<int, bool>();
        }
    }
}
