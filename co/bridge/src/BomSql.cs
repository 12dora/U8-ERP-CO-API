using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 物料清单的 SQL：调用 U8 之前在请求连接上查完能查的（母件、子件、仓库、版本、生效日期），调用后在新连接上回读。
    // 表名、列名都是固定的 U8 表；调用方的值只进 ADO 参数。
    // 标准 BOM（BomType=1）按版本号区分，替代 BOM（BomType=2）按替代标识区分。
    internal static class BomSql
    {
        // 存货：能否做母件 / 子件、是否模型 / 选项类、停用日期，以及所给自由项（BomFree.Where，没给即不带自由项）的物料 PartId。
        static readonly string InvSql = "select convert(varchar(10), isnull(i.bBomMain,0)) as main, convert(varchar(10), isnull(i.bBomSub,0)) as sub,"
            + " convert(varchar(10), isnull(i.bInvModel,0)) as model,"
            + " convert(varchar(10), isnull(i.bCheckItem,0)) as option_class,"
            + " convert(varchar(10), i.dEDate, 23) as ended, convert(varchar(20), (select min(bp.PartId) from bas_part bp"
            + " where bp.InvCode=i.cInvCode and " + BomFree.Where("bp") + ")) as part_id"
            + " from Inventory i where i.cInvCode=?";
        // 该母件全部标准 BOM 版本（版本号、生效日期都不能重复）。
        const string VersionsSql = "select convert(varchar(20), b.BomId) as bom_id, convert(varchar(10), b.Version) as version,"
            + " convert(varchar(10), b.VersionEffDate, 23) as eff from bom_bom b join bom_parent p on p.BomId=b.BomId"
            + " where p.ParentId=? and b.BomType=1";
        // 该母件的标准 BOM（U8 要求先有未停用的标准 BOM 才能建替代 BOM，1011005 / 1020018）和同标识的替代 BOM 个数。
        const string AltSql = "select sum(case when b.BomType=1 and b.Status in (0,1,3) then 1 else 0 end) as std,"
            + " sum(case when b.BomType=2 and b.IdentCode=? then 1 else 0 end) as same"
            + " from bom_bom b join bom_parent p on p.BomId=b.BomId where p.ParentId=? and b.BomType in (1,2)";
        const string StepSql = "select top 1 convert(varchar(10), VersionIncrement) as n from mom_parameter";
        const string WhSql = "select convert(varchar(10), dWhEndDate, 23) as ended from Warehouse where cWhCode=?";
        const string NowSql = "select convert(varchar(23), getdate(), 121) as t";
        // 新增之后按（母件、类型、版本号或替代标识）找：fresh 表示创建时间不早于调用前的数据库时间。
        const string NewSql = "select convert(varchar(20), b.BomId) as bom_id,"
            + " case when b.CreateTime >= convert(datetime, ?, 121) then '1' else '0' end as fresh, b.CreateUser as maker"
            + " from bom_bom b join bom_parent p on p.BomId=b.BomId where p.ParentId=? and b.BomType=?"
            + " and (b.BomType=1 and b.Version=? or b.BomType=2 and b.IdentCode=?)";
        // 删除闸门：生产订单、委外订单、组装 / 拆卸 / 形态转换单（AssemVouch）、配比出库单（MatchVouch 表头或表体）、调拨单的 BomId 指向它。
        // U8 删除不查生产订单（实测），其余几类没实测，桥一并拦住。
        const string RefSql = "select (select count(*) from mom_orderdetail where BomId=?) as mo,"
            + " (select count(*) from OM_MODetails where BomId=?) as om, (select count(*) from AssemVouch where BomId=?) as assem,"
            + " (select count(*) from MatchVouch where BomId=?) + (select count(*) from MatchVouchs where Bomid=?) as matched,"
            + " (select count(*) from TransVouch where BomId=?) as trans";
        const string GoneSql = "select count(*) as n from bom_bom where BomId=?";
        const int DefaultStep = 10;

        internal static int PartOf(object conn, string inv, bool parent, string today)
        {
            return PartOf(conn, inv, BomFree.None(), parent, today, null);
        }

        // 子件、替代料：存货加自由项。
        internal static int PartOf(object conn, string inv, string[] free, string today)
        {
            return PartOf(conn, inv, free, false, today, null);
        }

        // 新增母件：同一条存货查询带上模型 / 选项类，供选配闸门用（U8.BOM.1011025）。
        internal static int ParentOf(object conn, BomAsk ask, string today)
        {
            return PartOf(conn, ask.InvCode, ask.Free, true, today, ask);
        }

        // 物料主键；没有时 0。
        internal static int PartId(object conn, string inv, string[] free)
        {
            Dictionary<string, object> row = Inventory(conn, inv, free);
            return row == null ? 0 : CoRows.AsId(CoRows.Col(row, "part_id"));
        }

        static Dictionary<string, object> Inventory(object conn, string inv, string[] free)
        {
            List<object> args = new List<object>(free);
            args.Add(inv);
            return Rows.One(conn, InvSql, args.ToArray());
        }

        static int PartOf(object conn, string inv, string[] free, bool parent, string today, BomAsk ask)
        {
            Dictionary<string, object> row = Inventory(conn, inv, free);
            string who = parent ? "母件" : "子件";
            if (row == null)
            {
                throw Bad(who + "存货不存在：" + inv);
            }
            Capable(row, inv, parent);
            string ended = CoRows.Col(row, "ended");
            if (ended.Length > 0 && string.CompareOrdinal(ended, today) <= 0)
            {
                throw Bad("存货 " + inv + " 已停用");
            }
            int part = CoRows.AsId(CoRows.Col(row, "part_id"));
            if (part <= 0)
            {
                throw Bad("存货 " + BomFree.Label(inv, free) + " 没有物料档案（bas_part）");
            }
            if (ask != null)
            {
                ask.CanOptional = AllowsOptional(row);
            }
            return part;
        }

        // U8 BaseBom：OptionalFlag 仅当母件 IsModel 或 IsOptionClass。
        static bool AllowsOptional(Dictionary<string, object> row)
        {
            return CoRows.Col(row, "model") == "1" || CoRows.Col(row, "option_class") == "1";
        }

        // 母件要「允许 BOM 母件」（U8 BaseBom.__CheckParent 1011034，只看 bBomMain：模型、选项类不是自制件也能做母件），
        // 子件要「允许 BOM 子件」（U8 1020001）。
        static void Capable(Dictionary<string, object> row, string inv, bool parent)
        {
            if (parent && CoRows.Col(row, "main") != "1")
            {
                throw Bad("存货 " + inv + " 不允许做物料清单母件");
            }
            if (!parent && CoRows.Col(row, "sub") != "1")
            {
                throw Bad("存货 " + inv + " 不允许做物料清单子件");
            }
        }

        // 子件：存在、可做子件、不是母件本身（替代 BOM 里 U8 允许）；有仓库就查仓库；行上的替代料按子件同一套规则查（BomSubs.Check）。同一物料只查一次。
        internal static void CheckRows(object conn, BomAsk ask, List<BomRow> rows, string today)
        {
            Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> whs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                BomRow row = rows[i];
                string key = BomFree.Key(row.InvCode, row.Free);
                if (!seen.ContainsKey(key))
                {
                    seen[key] = PartOf(conn, row.InvCode, row.Free, today);
                }
                if (seen[key] == ask.PartId && ask.Type == BomAsk.Standard)
                {
                    throw Bad("第 " + BomReq.Num(row.Seq) + " 行：子件不能是母件本身");
                }
                if (row.Wh.Length > 0 && whs.Add(row.Wh))
                {
                    CheckWh(conn, row.Wh, today);
                }
            }
            BomSubs.Check(conn, ask, rows, today, seen);
            CheckOptional(conn, ask, rows);
        }

        // 本次新增或改过的行里有选配时，母件须是模型或选项类。未改动的现有选配行不查（与 U8 按变更行检查一致）。
        // 修改路径没有走过 ParentOf，按同一条存货 SQL 补读标志。
        static void CheckOptional(object conn, BomAsk ask, List<BomRow> rows)
        {
            if (!AnyOptional(rows))
            {
                return;
            }
            if (!ask.CanOptional)
            {
                Dictionary<string, object> row = Inventory(conn, ask.InvCode, ask.Free);
                ask.CanOptional = row != null && AllowsOptional(row);
            }
            if (!ask.CanOptional)
            {
                throw new BridgeException(409, "state_mismatch", "母件不是模型或选项类，子件不能选配");
            }
        }

        // 母件是选项类（bCheckItem）：U8 BaseBom 不许它的子件带替代料（1011098，PTO 模型同样，由 U8 拒绝）。
        internal static bool ParentIsOptionClass(object conn, string inv)
        {
            Dictionary<string, object> row = Inventory(conn, inv, BomFree.None());
            return row != null && CoRows.Col(row, "option_class") == "1";
        }

        internal static bool AnyOptional(List<BomRow> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Optional == 1)
                {
                    return true;
                }
            }
            return false;
        }

        // 新加的行没给仓库时，U8 的 Component.SetPartId 会填存货的默认仓库（实测）；桥先按同样规则补上并照发，
        // 回读核对才对得上。只补有效（未停用、非资产）的默认仓库，已有行不补（U8 对已有行不改仓库）。
        const string DefWhSql = "select i.cDefWareHouse as wh from Inventory i join Warehouse w on w.cWhCode=i.cDefWareHouse"
            + " where i.cInvCode=? and isnull(w.bWhAsset,0)=0"
            + " and (w.dWhEndDate is null or convert(varchar(10), w.dWhEndDate, 23) > ?)";

        internal static void FillDefaultWh(object conn, List<BomRow> rows, HashSet<int> existing, string today)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                BomRow row = rows[i];
                if (row.Wh.Length > 0 || (existing != null && existing.Contains(row.Seq)))
                {
                    continue;
                }
                Dictionary<string, object> hit = Rows.One(conn, DefWhSql, new object[] { row.InvCode, today });
                if (hit != null)
                {
                    row.Wh = CoRows.Col(hit, "wh").Trim();
                }
            }
        }

        static void CheckWh(object conn, string wh, string today)
        {
            Dictionary<string, object> row = Rows.One(conn, WhSql, new object[] { wh });
            if (row == null)
            {
                throw Bad("仓库不存在：" + wh);
            }
            string ended = CoRows.Col(row, "ended");
            if (ended.Length > 0 && string.CompareOrdinal(ended, today) <= 0)
            {
                throw Bad("仓库 " + wh + " 已停用");
            }
        }

        // 新增：版本号省略时取最大版本加增量；给了就不能与现有版本重复。生效日期不能与该母件其他版本相同（U8 1011030）。
        // 替代 BOM 没有版本号和版本生效日期，按替代标识查重。
        internal static void PickVersion(object conn, BomAsk ask)
        {
            if (ask.Type == BomAsk.Alternate)
            {
                CheckIdent(conn, ask);
                return;
            }
            List<Dictionary<string, object>> rows = Versions(conn, ask.PartId);
            int max = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                int version = Int(CoRows.Col(rows[i], "version"));
                max = Math.Max(max, version);
                if (ask.Version > 0 && version == ask.Version)
                {
                    throw new BridgeException(409, "state_mismatch", "物料清单版本已存在：" + ask.InvCode + " " + ask.VersionText);
                }
            }
            if (ask.Version == 0)
            {
                ask.Version = max + Step(conn);
            }
            CheckEffDate(rows, ask.EffDate, 0);
        }

        static void CheckIdent(object conn, BomAsk ask)
        {
            Dictionary<string, object> row = Rows.One(conn, AltSql, new object[] { ask.Ident, ask.PartId });
            if (Int(CoRows.Col(row, "same")) > 0)
            {
                throw new BridgeException(409, "state_mismatch", "替代标识已存在：" + ask.InvCode + " " + ask.Ident);
            }
            if (Int(CoRows.Col(row, "std")) == 0)
            {
                throw new BridgeException(409, "state_mismatch", "母件 " + ask.InvCode + " 没有未停用的标准 BOM，不能建替代 BOM");
            }
        }

        // 同一母件的其他版本（不含 self）已用这个生效日期：409。
        internal static void CheckEffDate(List<Dictionary<string, object>> rows, string eff, int self)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.Col(rows[i], "eff") == eff && CoRows.AsId(CoRows.Col(rows[i], "bom_id")) != self)
                {
                    throw new BridgeException(409, "state_mismatch",
                        "生效日期 " + eff + " 已被版本 " + CoRows.Col(rows[i], "version") + " 使用");
                }
            }
        }

        internal static List<Dictionary<string, object>> Versions(object conn, int partId)
        {
            return Rows.Query(conn, VersionsSql, new object[] { partId }, 10000);
        }

        static int Step(object conn)
        {
            int n = Int(Rows.Scalar(conn, StepSql, new object[0]));
            return n > 0 ? n : DefaultStep;
        }

        internal static string Now(object conn)
        {
            string text = Rows.Scalar(conn, NowSql, new object[0]);
            if (string.IsNullOrEmpty(text))
            {
                throw new BridgeException(500, "internal", "未能读取数据库时间");
            }
            return text;
        }

        // 按（母件、类型、版本号或替代标识）找本次新建的清单；返回全部命中行（正常只有一行）。
        internal static List<Dictionary<string, object>> Found(object conn, BomAsk ask)
        {
            return Rows.Query(conn, NewSql, new object[] { ask.Since, ask.PartId, ask.Type, ask.Version, ask.Ident }, 10);
        }

        // 删除闸门：任一单据的 BomId 指向它就 409，说明是哪类单据。
        internal static void CheckUnused(object conn, int id)
        {
            Dictionary<string, object> row = Rows.One(conn, RefSql, new object[] { id, id, id, id, id, id });
            string[] keys = new string[] { "mo", "om", "assem", "matched", "trans" };
            string[] names = new string[] { "生产订单", "委外订单", "组装、拆卸或形态转换单", "配比出库单", "调拨单" };
            for (int i = 0; i < keys.Length; i++)
            {
                if (Int(CoRows.Col(row, keys[i])) > 0)
                {
                    throw new BridgeException(409, "state_mismatch", names[i] + "已引用该物料清单，不能删除");
                }
            }
        }

        internal static bool Gone(object conn, int id)
        {
            string n = Rows.Scalar(conn, GoneSql, new object[] { id });
            return n != null && n.Trim() == "0";
        }

        internal static int Int(string text)
        {
            int n;
            if (text != null && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
            {
                return n;
            }
            return 0;
        }

        internal static decimal Dec(string text)
        {
            decimal value;
            if (decimal.TryParse((text ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
            return 0m;
        }

        internal static BridgeException Bad(string text)
        {
            return new BridgeException(400, "bad_request", text);
        }
    }
}
