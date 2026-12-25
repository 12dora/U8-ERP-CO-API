using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生产订单新增：调用前在请求连接上查完能查的（存货、订单类别、部门、仓库、单号），调用后在新连接上回读。
    // 表名、列名都是固定的 U8 表；调用方的值只进 ADO 参数。
    internal static class MoCreateSql
    {
        const string InvSql = "select convert(varchar(10), isnull(bSelf,0)) as self, convert(varchar(10), dEDate, 23) as ended,"
            + " isnull(bFree1,0)+0 as f1, isnull(bFree2,0)+0 as f2, isnull(bFree3,0)+0 as f3, isnull(bFree4,0)+0 as f4, isnull(bFree5,0)+0 as f5,"
            + " isnull(bFree6,0)+0 as f6, isnull(bFree7,0)+0 as f7, isnull(bFree8,0)+0 as f8, isnull(bFree9,0)+0 as f9, isnull(bFree10,0)+0 as f10"
            + " from Inventory where cInvCode=?";
        const string MoTypeSql = "select count(*) as n from mom_motype where MotypeCode=?";
        const string UnitSql = "select convert(varchar(40), isnull(u.iChangRate,0)) as rate, convert(varchar(10), g.iGroupType) as kind"
            + " from ComputationUnit u join ComputationGroup g on g.cGroupCode=u.cGroupCode where u.cComunitCode=?";
        const string DeptSql = "select convert(varchar(10), isnull(bDepEnd,0)) as leaf from Department where cDepCode=?";
        const string WhSql = "select convert(varchar(10), dWhEndDate, 23) as ended from Warehouse where cWhCode=?";
        const string FactorySql = "select count(*) as n from Factory where cFactoryCode=?";
        const string CodeSql = "select count(*) as n from mom_order where MoCode=?";
        // 调用前的最大 MoId 和数据库时间在同一个查询里取，拿不到新 MoId 时 MoCreateLost 按两者找。
        const string MarkSql = "select convert(varchar(20), isnull(max(MoId),0)) as n, convert(varchar(23), getdate(), 121) as t"
            + " from mom_order";
        // U8 返回的新 MoId 要在新连接上确认：订单存在、制单人是本操作员。
        const string OwnSql = "select count(*) as n from mom_order where MoId=? and CreateUser=?";
        const string DigitsSql = "select cValue from AccInformation where cSysID='AA' and cName='iStrsQuanDecDgt'";
        // mom_orderdetail.Qty 是 6 位小数；账套设置读不到或超出时按 6。
        const int DigitsMax = 6;
        // 回读：每行的状态和 U8 展开的子件行数（没有有效标准 BOM 时为 0）。
        internal const string LinesSql = "select o.MoCode, convert(varchar(20), d.MoDId) as MoDId,"
            + " convert(varchar(10), d.SortSeq) as SortSeq, d.InvCode, convert(varchar(40), d.Qty) as Qty,"
            + " convert(varchar(10), d.Status) as Status, convert(varchar(10), d.MoClass) as MoClass,"
            + " convert(varchar(10), (select count(*) from mom_moallocate a where a.MoDId=d.MoDId)) as allocates"
            + " from mom_order o join mom_orderdetail d on d.MoId=o.MoId where o.MoId=? order by d.SortSeq, d.MoDId";
        public static void Validate(object conn, MoCreateAsk ask)
        {
            if (ask.Code.Length > 0 && Count(conn, CodeSql, ask.Code) > 0)
            {
                throw new BridgeException(409, "state_mismatch", "生产订单号已存在：" + ask.Code);
            }
            ask.QtyDigits = Digits(conn);
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                CheckLine(conn, ask.Lines[i], ask.QtyDigits);
            }
        }

        // 一行的全部检查（新增订单、修改时新增行共用）。
        internal static void CheckLine(object conn, MoLine line, int digits)
        {
            CheckQty(line, digits);
            CheckInv(conn, line);
            CheckRefs(conn, line);
            CheckAux(conn, line, digits);
            CheckWh(conn, line, line.Cells.Text("supply_wh_code"));
            CheckPlan(conn, line, digits);
            CheckComps(conn, line, digits);
        }

        // 行的辅计量：U8 按 aux_qty × 换算率重算数量，对不上时会悄悄改掉 qty，所以先核对。
        // 固定换算率的计量单位只能用档案里的换算率（U8 会接受别的值并改掉数量）；浮动换算率没给 change_rate 时由 U8 反算。
        static void CheckAux(object conn, MoLine line, int digits)
        {
            if (!line.Cells.Has("aux_unit_code"))
            {
                return;
            }
            string unit = line.Cells.Text("aux_unit_code");
            Dictionary<string, object> row = Rows.One(conn, UnitSql, new object[] { unit });
            if (row == null)
            {
                throw Bad(line, "计量单位不存在：" + unit);
            }
            AuxFits(line, CoRows.Col(row, "kind") == "2", MoCreateSql.Dec(CoRows.Col(row, "rate")), digits);
        }

        // 修改子件的自由项（清空的不查）。
        internal static void CheckFrees(object conn, MoLine line, string inv, MoCells cells)
        {
            Dictionary<string, object> row = Rows.One(conn, InvSql, new object[] { inv });
            if (row == null)
            {
                throw Bad(line, "子件存货不存在：" + inv);
            }
            Frees(line, row, inv, cells);
        }

        internal static void AuxFits(MoLine line, bool floating, decimal unitRate, int digits)
        {
            object given = line.Cells.Get("change_rate");
            if (given != null && !floating && (decimal)given != unitRate)
            {
                throw Bad(line, "固定换算率的计量单位不能另给 change_rate");
            }
            object aux = line.Cells.Get("aux_qty");
            if (aux == null || (floating && given == null))
            {
                return;
            }
            decimal rate = given == null ? unitRate : (decimal)given;
            if (Math.Round((decimal)aux * rate, digits, MidpointRounding.AwayFromZero) != line.Qty)
            {
                throw Bad(line, "qty 与 aux_qty × 换算率不相等");
            }
        }

        // 计划数量的小数位和工厂。
        static void CheckPlan(object conn, MoLine line, int digits)
        {
            object mrp = line.Cells.Get("mrp_qty");
            if (mrp != null && decimal.Round((decimal)mrp, digits) != (decimal)mrp)
            {
                throw Bad(line, "mrp_qty 最多 " + BomReq.Num(digits) + " 位小数（U8 存货数量小数位）");
            }
            CheckFactory(conn, line, line.Cells.Text("factory_code"));
        }

        // 账套没启用多工厂时 U8 不读工厂编码、也不报错，所以拒绝；编码须在工厂档案里。
        static void CheckFactory(object conn, MoLine line, string factory)
        {
            if (factory.Length == 0)
            {
                return;
            }
            if (!AccOption.Bool(conn, "AA", "MultiFactoryEnabled", false))
            {
                throw Bad(line, "账套没有启用多工厂，不能给 factory_code");
            }
            if (Count(conn, FactorySql, factory) == 0)
            {
                throw Bad(line, "工厂不存在：" + factory);
            }
        }

        // 子件存货是否能做子件、与母件相同、供应方式等由 U8 判断；这里只查编码存在、未停用和数量小数位。
        static void CheckComps(object conn, MoLine line, int digits)
        {
            foreach (MoCompLine comp in line.Comps)
            {
                if (decimal.Round(comp.Qty, digits) != comp.Qty)
                {
                    throw Bad(line, "子件 " + comp.InvCode + " 的 qty 最多 " + BomReq.Num(digits) + " 位小数（U8 存货数量小数位）");
                }
                Dictionary<string, object> row = Rows.One(conn, InvSql, new object[] { comp.InvCode });
                if (row == null)
                {
                    throw Bad(line, "子件存货不存在：" + comp.InvCode);
                }
                NotEnded(line, row, "存货 " + comp.InvCode);
                Frees(line, row, comp.InvCode, comp.Cells);
                CheckWh(conn, line, comp.Cells.Text("wh_code"));
                CheckFactory(conn, line, comp.Cells.Text("factory_code"));
            }
        }

        // 类别、部门、仓库（新增、修改共用）；空的不查（新增时类别、部门必填，修改时空表示清空或没改）。
        internal static void CheckRefs(object conn, MoLine line)
        {
            if (line.MoType.Length > 0 && Count(conn, MoTypeSql, line.MoType) == 0)
            {
                throw Bad(line, "生产订单类别不存在：" + line.MoType);
            }
            if (line.Dept.Length > 0)
            {
                CheckDept(conn, line);
            }
            CheckWh(conn, line, line.Wh);
        }

        // 存货数量小数位：U8 界面按它限制录入，多出的小数不送给 U8，400。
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

        internal static void CheckQty(MoLine line, int digits)
        {
            if (decimal.Round(line.Qty, digits) != line.Qty)
            {
                throw Bad(line, "qty 最多 " + digits.ToString(CultureInfo.InvariantCulture) + " 位小数（U8 存货数量小数位）");
            }
        }

        static void CheckInv(object conn, MoLine line)
        {
            Dictionary<string, object> row = Rows.One(conn, InvSql, new object[] { line.InvCode });
            if (row == null)
            {
                throw Bad(line, "存货不存在：" + line.InvCode);
            }
            // 非标准订单可以生产非自制件（U8 只要求存货「允许生产订单」）。
            if (line.MoClass == MoLine.Standard && CoRows.Col(row, "self") != "1")
            {
                throw Bad(line, "存货 " + line.InvCode + " 不是自制件");
            }
            NotEnded(line, row, "存货 " + line.InvCode);
            Frees(line, row, line.InvCode, line.Cells);
        }

        // 存货没启用的自由项 U8 也会存进订单，物料却是不带自由项的那个，两边对不上，所以拒绝。
        static void Frees(MoLine line, Dictionary<string, object> row, string inv, MoCells cells)
        {
            for (int i = 1; i <= 10; i++)
            {
                string n = BomReq.Num(i);
                if (cells.Text("free" + n).Length > 0 && CoRows.Col(row, "f" + n) != "1")
                {
                    throw Bad(line, "存货 " + inv + " 没有启用自由项 free" + n);
                }
            }
        }

        static void NotEnded(MoLine line, Dictionary<string, object> row, string what)
        {
            string ended = CoRows.Col(row, "ended");
            if (ended.Length > 0 && string.CompareOrdinal(ended, line.Start) <= 0)
            {
                throw Bad(line, what + " 已停用");
            }
        }

        static void CheckDept(object conn, MoLine line)
        {
            Dictionary<string, object> row = Rows.One(conn, DeptSql, new object[] { line.Dept });
            if (row == null)
            {
                throw Bad(line, "部门不存在：" + line.Dept);
            }
            if (CoRows.Col(row, "leaf") != "1")
            {
                throw Bad(line, "部门 " + line.Dept + " 不是末级部门");
            }
        }

        static void CheckWh(object conn, MoLine line, string wh)
        {
            if (wh.Length == 0)
            {
                return;
            }
            Dictionary<string, object> row = Rows.One(conn, WhSql, new object[] { wh });
            if (row == null)
            {
                throw Bad(line, "仓库不存在：" + wh);
            }
            NotEnded(line, row, "仓库 " + wh);
        }

        public static void Mark(object conn, MoCreateAsk ask)
        {
            Dictionary<string, object> row = Rows.One(conn, MarkSql, new object[0]);
            ask.MaxBefore = row == null ? 0 : CoRows.AsId(CoRows.Col(row, "n"));
            ask.Since = row == null ? "" : CoRows.Col(row, "t");
            if (ask.Since.Length == 0)
            {
                throw new BridgeException(500, "internal", "读不到数据库时间");
            }
        }

        public static bool Owned(object conn, int moId, string user)
        {
            if (moId <= 0)
            {
                return false;
            }
            string n = Rows.Scalar(conn, OwnSql, new object[] { moId, user });
            return n != null && n.Trim() == "1";
        }

        public static List<Dictionary<string, object>> Lines(object conn, int moId)
        {
            return Rows.Query(conn, LinesSql, new object[] { moId }, MoCreateReq.LinesMax + 1);
        }

        static int Count(object conn, string sql, string value)
        {
            string text = Rows.Scalar(conn, sql, new object[] { value });
            int n;
            if (text != null && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
            {
                return n;
            }
            return 0;
        }

        static BridgeException Bad(MoLine line, string text)
        {
            return new BridgeException(400, "bad_request",
                "第 " + line.Seq.ToString(CultureInfo.InvariantCulture) + " 行：" + text);
        }

        internal static decimal Dec(string text)
        {
            decimal value;
            if (decimal.TryParse((text ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            {
                // 去掉 Udt_QTY 的尾零，JSON 里写 2 而不是 2.000000。
                return decimal.Parse(value.ToString("0.######", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            }
            return 0m;
        }
    }
}
