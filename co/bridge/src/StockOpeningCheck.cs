using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 期初结存 EAI 导入之前的查库校验（StockOpeningAdd 调用，全部在 DryRun.Stop 之前）：数量小数位（AA 的 iStrsQuanDecDgt，
    // 同生产订单 MoCreateSql）、存货存在与批次管理、仓库存在与货位管理（货位核对复用 StockPurInPos）。
    // 一律 400 带 field，免得 U8 只导入一部分行。
    internal static class StockOpeningCheck
    {
        const string DigitsSql = "select cValue from AccInformation where cSysID='AA' and cName='iStrsQuanDecDgt'";
        const string InvSql = "select convert(varchar(5), isnull(bInvBatch,0)) as batch from Inventory where cInvCode=?";
        const string DocWhSql = "select cWhCode from rdrecord34 where ID=?";
        // rdrecords34.iQuantity 存 6 位小数；账套设置读不到或超出时按 6。
        const int DigitsMax = 6;

        // 修改（StockOpening.Run）：拒绝换仓库（实测 U8 Update 换期初结存单仓库会抛 ADO BOF/EOF 错误），
        // 对 op=add 的行跑与新增同一套查库校验（数量小数位、存货与批次管理、仓库与货位），
        // 对 op=update 送了数量的行同样校验小数位。
        internal static void CheckUpdate(object conn, int id, Dictionary<string, object> head, object[] lines)
        {
            string wh = ResolveUpdateWh(conn, id, head);
            if (lines == null || lines.Length == 0)
            {
                return;
            }
            int digits = Digits(conn);
            Dictionary<string, bool> batch = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Length; i++)
            {
                CheckUpdateLine(conn, batch, wh, digits, lines[i] as Dictionary<string, object>, FieldPath.Item("lines", i));
            }
        }

        static string ResolveUpdateWh(object conn, int id, Dictionary<string, object> head)
        {
            string docWh = Values.Text(Rows.Scalar(conn, DocWhSql, new object[] { id })).Trim();
            string sentWh = CoRows.Col(head, "cwhcode");
            if (sentWh.Length > 0 && docWh.Length > 0 && !string.Equals(sentWh, docWh, StringComparison.OrdinalIgnoreCase))
            {
                throw new BridgeException(409, "state_mismatch", "期初结存单修改不能更换仓库，请删除后按新仓库重新录入");
            }
            return docWh.Length > 0 ? docWh : sentWh;
        }

        static void CheckUpdateLine(object conn, Dictionary<string, bool> batch, string wh, int digits,
            Dictionary<string, object> line, string at)
        {
            if (line == null)
            {
                return;
            }
            string op = CoRows.Col(line, "op");
            if (op == "add")
            {
                CheckUpdateAdd(conn, batch, wh, digits, line, at);
            }
            else if (op == "update" && StockPurIn.Sent(line, "iquantity"))
            {
                CheckUpdateQty(line, digits, at);
            }
        }

        static void CheckUpdateAdd(object conn, Dictionary<string, bool> batch, string wh, int digits,
            Dictionary<string, object> line, string at)
        {
            OpeningEntry e = new OpeningEntry();
            e.Wh = CoRows.Col(line, "cwhcode");
            if (e.Wh.Length == 0)
            {
                e.Wh = wh;
            }
            e.Inv = CoRows.Col(line, "cinvcode");
            if (e.Inv.Length == 0)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "cinvcode"), "表体行缺少存货");
            }
            decimal qty;
            if (!StockUnits.Dec(CoRows.Col(line, "iquantity"), out qty) || qty <= 0m)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "iquantity"), "数量必须大于 0");
            }
            e.Qty = qty;
            string lot = CoRows.Col(line, "cbatch");
            if (lot.Length > 0)
            {
                e.Tags["cbatch"] = lot;
            }
            string pos = CoRows.Col(line, "cposition");
            if (pos.Length > 0)
            {
                e.Tags["cposition"] = pos;
            }
            CheckDigits(e, digits, at);
            CheckBatch(conn, batch, e, at);
            CheckPosition(conn, e, at);
        }

        static void CheckUpdateQty(Dictionary<string, object> line, int digits, string at)
        {
            decimal qty;
            if (!StockUnits.Dec(CoRows.Col(line, "iquantity"), out qty) || qty <= 0m)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "iquantity"), "数量必须大于 0");
            }
            OpeningEntry e = new OpeningEntry();
            e.Qty = qty;
            CheckDigits(e, digits, at);
        }

        // 返回数量小数位（回读核对时按它舍入比较）。
        internal static int Run(object conn, List<OpeningEntry> entries)
        {
            int digits = Digits(conn);
            Dictionary<string, bool> batch = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                OpeningEntry e = entries[i];
                string at = FieldPath.Item("lines", e.Line);
                CheckDigits(e, digits, at);
                CheckBatch(conn, batch, e, at);
                CheckPosition(conn, e, at);
                StockOpeningEai.ShelfDefaults(e, StockPurIn.InvOf(conn, e.Inv));
            }
            return digits;
        }

        static int Digits(object conn)
        {
            string text = Rows.Scalar(conn, DigitsSql, new object[0]);
            int n;
            if (text != null && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)
                && n >= 0 && n <= DigitsMax)
            {
                return n;
            }
            return DigitsMax;
        }

        // U8 界面按存货数量小数位限制录入，多出的小数不送给 U8。
        internal static void CheckDigits(OpeningEntry e, int digits, string at)
        {
            if (decimal.Round(e.Qty, digits) != e.Qty)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "iquantity"),
                    "iquantity 最多 " + digits.ToString(CultureInfo.InvariantCulture) + " 位小数（U8 存货数量小数位）");
            }
        }

        // 存货存在；启用批次管理的必须填批号，未启用的不能填（用语同无来源其他出入库 SrcLessSt）。
        static void CheckBatch(object conn, Dictionary<string, bool> cache, OpeningEntry e, string at)
        {
            bool batch;
            if (!cache.TryGetValue(e.Inv, out batch))
            {
                Dictionary<string, object> row = Rows.One(conn, InvSql, new object[] { e.Inv });
                if (row == null)
                {
                    throw BridgeException.BadField(FieldPath.Join(at, "cinvcode"), "存货 " + e.Inv + " 不存在");
                }
                batch = CoRows.FlagOf(row, "batch");
                cache[e.Inv] = batch;
            }
            bool sent = e.Tags.ContainsKey("cbatch");
            if (batch && !sent)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "cbatch"), "存货 " + e.Inv + " 启用批次管理，必须填批号 cbatch");
            }
            if (!batch && sent)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "cbatch"), "存货 " + e.Inv + " 未启用批次管理，不能填批号");
            }
        }

        // 仓库存在；货位管理的仓库必须填末级货位，未启用的不能填（StockPurInPos 的规则和用语），错误补上 field。
        static void CheckPosition(object conn, OpeningEntry e, string at)
        {
            string wh = (e.Wh ?? "").Trim();
            if (wh.Length == 0)
            {
                return;
            }
            bool managed = CheckWh(conn, wh, at);
            Dictionary<string, object> line = new Dictionary<string, object>();
            string pos;
            if (e.Tags.TryGetValue("cposition", out pos))
            {
                line["cposition"] = pos;
            }
            try
            {
                StockPurInPos.CheckLine(conn, wh, managed, line, true);
            }
            catch (BridgeException ex)
            {
                throw AtField(ex, at, "cposition");
            }
        }

        static bool CheckWh(object conn, string wh, string at)
        {
            try
            {
                return StockPurInPos.WhPos(conn, wh);
            }
            catch (BridgeException ex)
            {
                throw AtField(ex, at, "cwhcode");
            }
        }

        static BridgeException AtField(BridgeException ex, string at, string field)
        {
            if (ex.Status == 400 && string.IsNullOrEmpty(ex.Field))
            {
                ex.WithField(FieldPath.Join(at, field));
            }
            return ex;
        }
    }
}
