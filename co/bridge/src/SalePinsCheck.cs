using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 核对字段保存前的校验（只读 SQL，请求连接上、事务之外）：列存在、类型与长度按 INFORMATION_SCHEMA，
    // 编码按档案——收付款协议 AA_Agreement（停用日期不晚于登录日期为停用）、收货地址 CusDeliverAdd（须属于单据客户）、
    // 仓库 Warehouse、计量单位 ComputationUnit（须属于存货的计量单位组，单计量存货不收 cunitid / inum）。不符一律 400。
    internal sealed partial class SalePins
    {
        const string CatalogSql = "SELECT LOWER(TABLE_NAME) AS t, LOWER(COLUMN_NAME) AS c, DATA_TYPE AS ty,"
            + " CHARACTER_MAXIMUM_LENGTH AS len, NUMERIC_PRECISION AS prec, NUMERIC_SCALE AS sc"
            + " FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA='dbo' AND TABLE_NAME IN ({0})";
        const string AgreementSql = "SELECT LTRIM(RTRIM(cCode)) AS code,"
            + " ISNULL(CONVERT(varchar(10), dEDate, 23),'') AS ended FROM AA_Agreement WHERE cCode=?";
        const string AddrSql = "SELECT TOP 1 LTRIM(RTRIM(cAddCode)) AS code FROM CusDeliverAdd WHERE cCusCode=? AND cAddCode=?";
        const string WhSql = "SELECT TOP 1 LTRIM(RTRIM(cWhCode)) AS code FROM Warehouse WHERE cWhCode=?";
        const string UnitSql = "SELECT LTRIM(RTRIM(ISNULL(cGroupCode,''))) AS grp FROM ComputationUnit WHERE cComunitCode=?";
        const string InvSql = "SELECT LTRIM(RTRIM(ISNULL(cGroupCode,''))) AS grp, ISNULL(iGroupType,0) AS gt FROM Inventory WHERE cInvCode=?";
        const string OrderCusSql = "SELECT LTRIM(RTRIM(ISNULL(cCusCode,''))) AS cus FROM SO_SOMain WHERE ID=?";
        const string LineInvSql = "SELECT LTRIM(RTRIM(ISNULL(cInvCode,''))) AS inv FROM SO_SODetails WHERE ID=? AND iSOsID=?";
        const string LineIdsSql = "SELECT iSOsID FROM SO_SODetails WHERE ID=?";

        // 销售订单新增。
        internal static SalePins ForOrder(object conn, string date, Dictionary<string, object> head, object[] lines)
        {
            SalePins pins = Collect(Order, head, lines, false);
            pins.Date = date;
            pins.Check(conn);
            return pins;
        }

        // 销售订单修改：客户取请求表头（改客户时）或订单；op=update 行的存货取请求或订单行。
        internal static SalePins ForOrderEdit(object conn, string date, int id, Dictionary<string, object> head, object[] lines)
        {
            SalePins pins = Collect(Order, head, lines, true);
            pins.Date = date;
            pins.HeadId = id;
            if (pins.Customer.Length == 0)
            {
                pins.Customer = Rows.Scalar(conn, OrderCusSql, new object[] { id }) ?? "";
            }
            for (int i = 0; i < pins.Items.Count; i++)
            {
                SalePin pin = pins.Items[i];
                if (pin.Inv.Length == 0 && pin.Key > 0)
                {
                    pin.Inv = Rows.Scalar(conn, LineInvSql, new object[] { id, pin.Key }) ?? "";
                }
            }
            if (pins.Adds > 0)
            {
                List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, LineIdsSql, new object[] { id });
                for (int i = 0; i < rows.Count; i++)
                {
                    pins.OldLines.Add(CoRows.AsId(CoRows.Col(rows[i], "iSOsID")));
                }
            }
            pins.Check(conn);
            return pins;
        }

        // 发货单参照销售订单：收货地址须属于订单客户；表体扩展自定义项按来源订单行记下；always 见 TakeDispatchLines。
        internal static SalePins ForDispatch(object conn, string date, int sourceId, Dictionary<string, object> head,
            List<InvPinLine> lines, bool always)
        {
            SalePins pins = Collect(Dispatch, head, null, false);
            TakeDispatchLines(pins, lines, always);
            pins.Date = date;
            pins.Customer = Rows.Scalar(conn, OrderCusSql, new object[] { sourceId }) ?? "";
            pins.Check(conn);
            return pins;
        }

        // 修改（vouchers/update，未审核）的表头扩展自定义项 chdefineN：发货单（DispatchList_extradefine）、来源发货单的
        // 销售出库单（rdrecord32_extradefine）。head 只含这些键；空值同生单，等于没给（不写、不清空）。主键是原单。
        internal static SalePins ForHeadEdit(object conn, string kind, int id, Dictionary<string, object> head)
        {
            SalePins pins = Collect(kind, head, null, false);
            pins.HeadId = id;
            pins.Check(conn);
            return pins;
        }

        // 修改的表头扩展自定义项（ForHeadEdit）：全是空值、请求里又没有别的修改（other 为 false）时 400「没有要修改的内容」；
        // 没有要写的项返回 null。
        internal static SalePins ForHeadEdit(object conn, string kind, int id, Dictionary<string, object> extra, bool other)
        {
            SalePins pins = extra.Count == 0 ? null : ForHeadEdit(conn, kind, id, extra);
            bool none = pins == null || pins.Items.Count == 0;
            if (none && !other)
            {
                throw new BridgeException(400, "bad_request", "没有要修改的内容");
            }
            return none ? null : pins;
        }

        // 来源为发货单的销售出库单修改，同时收表头 chdefineN 与表体 cbdefineN（均按 INFORMATION_SCHEMA 校验）。
        internal static SalePins ForSaleOutEdit(object conn, int id, Dictionary<string, object> headExtra,
            List<OutLineExtra> lineExtras, bool other)
        {
            SalePins pins = Collect(SaleOut, headExtra, null, false);
            pins.HeadId = id;
            TakeOutLineExtras(pins, lineExtras);
            pins.Check(conn);
            bool none = pins.Items.Count == 0;
            if (none && !other)
            {
                throw new BridgeException(400, "bad_request", "没有要修改的内容");
            }
            return none ? null : pins;
        }

        // 销售出库参照发货单生单时，表体显式给出的 cbdefineN 在调用 U8 之前按 INFORMATION_SCHEMA 校验。
        internal static void CheckSaleOutGenExtras(object conn, List<OutLineExtra> lineExtras)
        {
            if (lineExtras == null || lineExtras.Count == 0)
            {
                return;
            }
            SalePins pins = new SalePins();
            pins.Kind = SaleOut;
            TakeOutLineExtras(pins, lineExtras);
            pins.Check(conn);
        }

        static void TakeOutLineExtras(SalePins pins, List<OutLineExtra> lineExtras)
        {
            for (int i = 0; lineExtras != null && i < lineExtras.Count; i++)
            {
                OutLineExtra one = lineExtras[i];
                int before = pins.Items.Count;
                Take(pins, one.Fields, false, FieldPath.Item("lines", one.At), false);
                for (int k = before; k < pins.Items.Count; k++)
                {
                    pins.Items[k].Key = one.LineId;
                    pins.Items[k].Line = -1;
                }
            }
        }

        // 发货单修改（未审核）表体 cunitid：复用本类校验（列目录、单计量拒绝、单位存在、属于存货计量组、有固定换算率）；
        // 并入已有表头扩展自定义项 pins（可为 null），无表体核对项时原样返回。
        internal static SalePins WithDispatchLines(object conn, int id, SalePins pins, List<SaleEditRow> rows)
        {
            SalePins extra = CollectDispatchEditLines(id, rows);
            if (extra.Items.Count == 0)
            {
                return pins;
            }
            extra.Check(conn);
            if (pins == null)
            {
                return extra;
            }
            pins.Items.AddRange(extra.Items);
            return pins;
        }

        // 纯收集（--selftest 用）：发货单修改 op=update / op=add 行里非空的 cunitid。
        internal static SalePins CollectDispatchEditLines(int id, List<SaleEditRow> rows)
        {
            SalePins pins = new SalePins();
            pins.Kind = Dispatch;
            pins.HeadId = id;
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                SaleEditRow row = rows[i];
                string unit;
                if (row.Deleted || row.Fields == null || !row.Fields.TryGetValue("cunitid", out unit) || unit.Trim().Length == 0)
                {
                    continue;
                }
                int before = pins.Items.Count;
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["cunitid"] = unit;
                Take(pins, one, false, FieldPath.Item("lines", row.At), false);
                for (int k = before; k < pins.Items.Count; k++)
                {
                    pins.Items[k].Inv = row.Inv ?? "";
                    pins.Items[k].Key = row.Added ? 0 : row.LineId;
                    pins.Items[k].Line = -1;
                }
            }
            return pins;
        }

        // 发货单修改 op=add 行保存后拿到新 iDLsID，按请求字段路径回填 pin.Key。
        internal void BindKeysByPath(Dictionary<string, int> keyByPath)
        {
            if (keyByPath == null || keyByPath.Count == 0)
            {
                return;
            }
            for (int i = 0; i < Items.Count; i++)
            {
                int key;
                if (Items[i].Key <= 0 && keyByPath.TryGetValue(Items[i].Path, out key))
                {
                    Items[i].Key = key;
                }
            }
        }

        void Check(object conn)
        {
            CheckSupplied(conn);
            if (Items.Count == 0)
            {
                return;
            }
            Dictionary<string, SaleCol> cat = Catalog(conn, Items);
            for (int i = 0; i < Items.Count; i++)
            {
                SalePin pin = Items[i];
                SaleCol col;
                if (!cat.TryGetValue(pin.Table.ToLowerInvariant() + "." + pin.Column.ToLowerInvariant(), out col))
                {
                    throw BridgeException.BadField(pin.Path, Missing(pin));
                }
                pin.Col = col;
                CheckValue(pin);
                CheckCode(conn, pin);
            }
        }

        static string Missing(SalePin pin)
        {
            if (pin.Extra)
            {
                return "账套没有扩展自定义项 " + pin.Column + "（表 " + pin.Table + "）";
            }
            return "账套的 " + pin.Table + " 没有列 " + pin.Column;
        }

        static Dictionary<string, SaleCol> Catalog(object conn, List<SalePin> items)
        {
            List<object> args = new List<object>();
            List<string> marks = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                if (!args.Contains(items[i].Table))
                {
                    args.Add(items[i].Table);
                    marks.Add("?");
                }
            }
            string sql = string.Format(CultureInfo.InvariantCulture, CatalogSql, string.Join(",", marks.ToArray()));
            Dictionary<string, SaleCol> cat = new Dictionary<string, SaleCol>(StringComparer.Ordinal);
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, args.ToArray(), 2000);
            for (int i = 0; i < rows.Count; i++)
            {
                cat[CoRows.Col(rows[i], "t") + "." + CoRows.Col(rows[i], "c")] = ColOf(rows[i]);
            }
            return cat;
        }

        // 列目录的一行：类型、字符长度、数值精度与小数位（非数值列为 0）。
        internal static SaleCol ColOf(Dictionary<string, object> row)
        {
            SaleCol col = new SaleCol();
            col.Type = CoRows.Col(row, "ty").ToLowerInvariant();
            col.Kind = KindOf(col.Type);
            col.Len = IntOf(CoRows.Col(row, "len"));
            col.Prec = IntOf(CoRows.Col(row, "prec"));
            col.Scale = IntOf(CoRows.Col(row, "sc"));
            return col;
        }

        static int IntOf(string text)
        {
            int n;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        internal static string KindOf(string type)
        {
            string t = "," + (type ?? "").Trim().ToLowerInvariant() + ",";
            if (",char,varchar,nchar,nvarchar,text,ntext,".IndexOf(t, StringComparison.Ordinal) >= 0)
            {
                return "text";
            }
            if (",int,smallint,tinyint,bigint,decimal,numeric,float,real,money,smallmoney,".IndexOf(t, StringComparison.Ordinal) >= 0)
            {
                return "number";
            }
            if (",datetime,smalldatetime,date,datetime2,".IndexOf(t, StringComparison.Ordinal) >= 0)
            {
                return "date";
            }
            return "";
        }

        // 类型与长度（文本按字符；-1 / 0 不限）。空值是清空，不查。
        internal static void CheckValue(SalePin pin)
        {
            string v = pin.Value;
            if (v.Length == 0)
            {
                return;
            }
            if (pin.Col.Kind == "text")
            {
                if (pin.Col.Len > 0 && v.Length > pin.Col.Len)
                {
                    throw BridgeException.BadField(pin.Path,
                        pin.Field + " 超长：最多 " + pin.Col.Len.ToString(CultureInfo.InvariantCulture) + " 个字符");
                }
                return;
            }
            if (pin.Col.Kind == "number")
            {
                CheckNumber(pin);
                return;
            }
            if (pin.Col.Kind == "date")
            {
                CheckDate(pin);
                return;
            }
            throw BridgeException.BadField(pin.Path, pin.Field + " 的列类型不支持");
        }

        // 写入用 CONVERT(date, ?, 23) 再按列类型转换（ValueExpr），只收 yyyy-MM-dd（不带时间），且须在列类型的日期范围内。
        static void CheckDate(SalePin pin)
        {
            DateTime d;
            if (!DateTime.TryParseExact(pin.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            {
                throw BridgeException.BadField(pin.Path, pin.Field + " 必须是 yyyy-MM-dd 日期");
            }
            DateTime min = DateTime.MinValue;
            DateTime max = DateTime.MaxValue;
            if (pin.Col.Type == "datetime")
            {
                min = new DateTime(1753, 1, 1);
            }
            else if (pin.Col.Type == "smalldatetime")
            {
                min = new DateTime(1900, 1, 1);
                max = new DateTime(2079, 6, 6);
            }
            if (d < min || d > max)
            {
                throw BridgeException.BadField(pin.Path, pin.Field + " 超出 " + pin.Col.Type + " 列的日期范围");
            }
        }

        internal static bool ParseDate(string text, out DateTime value)
        {
            return DateTime.TryParseExact(text.Trim(), new string[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        }

        void CheckCode(object conn, SalePin pin)
        {
            if (pin.Value.Length == 0)
            {
                return;
            }
            if (pin.Field == "cgatheringplan")
            {
                Agreement(conn, pin);
            }
            else if (pin.Field == "caddcode")
            {
                Address(conn, pin);
            }
            else if (pin.Field == "cwhcode" && Rows.Scalar(conn, WhSql, new object[] { pin.Value }) == null)
            {
                throw BridgeException.BadField(pin.Path, "仓库不存在：" + pin.Value);
            }
            else if (pin.Field == "cunitid" || pin.Field == "inum")
            {
                Unit(conn, pin);
            }
        }

        void Agreement(object conn, SalePin pin)
        {
            Dictionary<string, object> row = Rows.One(conn, AgreementSql, new object[] { pin.Value });
            if (row == null)
            {
                throw BridgeException.BadField(pin.Path, "收付款协议不存在：" + pin.Value);
            }
            string ended = CoRows.Col(row, "ended");
            if (ended.Length > 0 && Date.Length > 0 && string.CompareOrdinal(ended, Date) <= 0)
            {
                throw BridgeException.BadField(pin.Path, "收付款协议已停用：" + pin.Value);
            }
        }

        void Address(object conn, SalePin pin)
        {
            if (Customer.Length == 0)
            {
                throw BridgeException.BadField(pin.Path, "设置收货地址编码需要同时给客户 ccuscode");
            }
            if (Rows.Scalar(conn, AddrSql, new object[] { Customer, pin.Value }) == null)
            {
                throw BridgeException.BadField(pin.Path, "收货地址编码 " + pin.Value + " 不是客户 " + Customer + " 的收货地址");
            }
        }

        static void Unit(object conn, SalePin pin)
        {
            Dictionary<string, object> inv = pin.Inv.Length == 0 ? null : Rows.One(conn, InvSql, new object[] { pin.Inv });
            if (inv != null && CoRows.Col(inv, "gt") == "0")
            {
                throw BridgeException.BadField(pin.Path, "存货 " + pin.Inv + " 是单计量，不能设置 " + pin.Field);
            }
            if (pin.Field != "cunitid")
            {
                return;
            }
            CheckUnitArchive(conn, pin, inv);
        }

        static void CheckUnitArchive(object conn, SalePin pin, Dictionary<string, object> inv)
        {
            Dictionary<string, object> unit = Rows.One(conn, UnitSql, new object[] { pin.Value });
            CheckUnitGroup(pin, unit, inv);
        }

        // 纯核对（--selftest 用）：单位存在、属于存货计量组；发货单存货查不到时拒绝，避免绕过计量组检查。换算率由 SoUnits 唯一属主按实际变更判定。
        internal static void CheckUnitGroup(SalePin pin, Dictionary<string, object> unit, Dictionary<string, object> inv)
        {
            if (unit == null)
            {
                throw BridgeException.BadField(pin.Path, "计量单位不存在：" + pin.Value);
            }
            if (inv == null)
            {
                if (pin.Table == "DispatchLists")
                {
                    throw BridgeException.BadField(pin.Path, "存货不存在，无法校验计量单位：" + pin.Inv);
                }
                return;
            }
            if (!string.Equals(CoRows.Col(unit, "grp"), CoRows.Col(inv, "grp"), StringComparison.OrdinalIgnoreCase))
            {
                throw BridgeException.BadField(pin.Path, "计量单位 " + pin.Value + " 不属于存货 " + pin.Inv + " 的计量单位组");
            }
        }
    }
}
