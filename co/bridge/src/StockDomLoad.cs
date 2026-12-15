using System;

namespace U8Co
{
    // 事务内库存单据 DOM 装载（唯一入口）：不走 USERPCO.Load（它另开 U8 自己的连接，在请求连接的未提交事务里
    // 读不到刚写的行或互相等锁），而是在请求连接上以 SET NO_BROWSETABLE OFF + 客户端静态游标 + adLockBatchOptimistic
    // 打开视图并持久化为 MSXML DOM（带 rs:updatable="true" 且不含 ADO 浏览模式附加的隐藏键 / 时间戳列），
    // 按各单据类型补齐 USERPCO.Load 附加的计算列（ava* / taskguid / parentscrp / 盘点仓库等），同时按 voucherextendinfo
    // 并入表头 / 表体扩展自定义项，防止 Update 把 *_extradefine 扩展表列清成 NULL；扩展表存在但缺少关联定义时按 fail-closed 409 拒绝。
    // 复用 AdoXml 的扩展读取、安全校验与 DOM 装载，卡片号复用 MetaFieldsVt.Plan（唯一维护点）。
    internal static class StockDomLoad
    {
        const string ExtraTableSql = "select case when object_id(?, N'U') is null then '0' else '1' end";
        const string NoBrowse = "SET NO_BROWSETABLE OFF; ";
        const string AvaInCols = ", convert(float,0) as avaInQuantity, convert(float,0) as avaInNum, convert(nvarchar(40),'') as taskguid";
        const string AvaOutCols = ", convert(float,0) as avaInQuantity, convert(float,0) as avaInNum, convert(float,0) as avaOutQuantity, convert(float,0) as avaOutNum, convert(nvarchar(40),'') as taskguid";
        const string TaskCols = ", convert(nvarchar(40),'') as taskguid";
        const string CheckCols = ", convert(nvarchar(20),N'') as cwhcode, convert(nvarchar(20),N'') as cwhname, convert(nvarchar(20),N'') as cmanager, convert(nvarchar(20),N'') as cmanagername";
        const string TransferHeadCols = ", convert(decimal(36,6),null) as parentscrp";

        // 测试账套上已实测 DOM 逐列一致且 Update 成功的类型（10 仅验证空改）；
        // 形态转换(15) 与期初(34) 无法在测试账套验证改单，组装(13)/拆卸(14)/领料申请(64)/盘点(18) 尚无数据实测，暂不开放。
        static readonly string[] ProvenTypes = new string[] { "01", "08", "09", "10", "11", "12", "19", "32", "62" };

        internal static bool Proven(string stType)
        {
            return Array.IndexOf(ProvenTypes, stType) >= 0;
        }

        public static void Load(object conn, VoucherKind kind, int id, StockLoaded loaded)
        {
            if (kind == null || loaded == null)
            {
                throw new BridgeException(500, "internal", "缺少库存单据类型或装载容器");
            }
            if (!Proven(kind.StType))
            {
                throw new BridgeException(409, "state_mismatch", "该库存单据类型的事务内装载尚未实测，暂不支持");
            }
            string headView = StockDom.ViewName(kind.StType, true);
            string bodyView = StockDom.ViewName(kind.StType, false);
            object head = null;
            object body = null;
            object pos = null;
            try
            {
                head = LoadSide(conn, kind, headView, true, id);
                body = LoadSide(conn, kind, bodyView, false, id);
                pos = LoadPos(conn, kind.StType, id);
                loaded.Head = Swap(loaded.Head, head);
                head = null;
                loaded.Body = Swap(loaded.Body, body);
                body = null;
                loaded.Pos = Swap(loaded.Pos, pos);
                pos = null;
            }
            finally
            {
                ComUtil.Final(pos);
                ComUtil.Final(body);
                ComUtil.Final(head);
            }
        }

        internal static string CardOf(VoucherKind kind)
        {
            if (kind == null)
            {
                return null;
            }
            string[] plan = MetaFieldsVt.Plan(kind);
            return plan == null || string.IsNullOrEmpty(plan[0]) ? null : plan[0];
        }

        internal static string HeadExtra(string stType)
        {
            return stType == "12" ? TransferHeadCols : "";
        }

        internal static string BodyExtra(string stType)
        {
            if (stType == "32")
            {
                return AvaOutCols;
            }
            if (stType == "01")
            {
                return AvaInCols;
            }
            if (stType == "08" || stType == "09" || stType == "10" || stType == "11")
            {
                return TaskCols;
            }
            if (stType == "18")
            {
                return CheckCols;
            }
            return "";
        }

        internal static string HeadSql(string stType, string view, string fields, string join)
        {
            return NoBrowse + "select " + view + ".*, N'' as editprop" + HeadExtra(stType) + JoinPart(fields)
                + " from " + view + " " + view + JoinPart(join)
                + " where " + view + ".id=?";
        }

        internal static string BodySql(string stType, string view, string fields, string join)
        {
            return NoBrowse + "select " + view + ".*" + BodyExtra(stType) + ", '' as editprop" + JoinPart(fields)
                + " from " + view + " " + view + JoinPart(join)
                + " where " + view + ".id=? order by " + view + ".autoid";
        }

        internal static string PosSql()
        {
            return NoBrowse + "select *, '' as editprop from InvPosition"
                + " where (InvPosition.cSource = N'' or InvPosition.cSource is null)"
                + " and RdId=? and cVouchType=?";
        }

        // fail-closed：*_extradefine 表存在时必须能构造出完整的扩展列与关联，否则拒绝事务内装载（409），避免 Update 清空扩展列。
        internal static void CheckExtend(string extTable, bool tableExists, string card, string fields, string join)
        {
            bool hasFields = !string.IsNullOrEmpty(fields);
            bool hasJoin = !string.IsNullOrEmpty(join);
            if (hasFields != hasJoin)
            {
                throw new BridgeException(409, "state_mismatch",
                    "单据扩展表 " + extTable + " 的 voucherextendinfo 关联定义不完整，拒绝事务内装载");
            }
            if (!tableExists)
            {
                return;
            }
            if (string.IsNullOrEmpty(card) || !hasFields || !hasJoin)
            {
                throw new BridgeException(409, "state_mismatch",
                    "单据扩展表 " + extTable + " 存在但缺少可用的 voucherextendinfo 关联定义，拒绝事务内装载");
            }
        }

        static object LoadSide(object conn, VoucherKind kind, string view, bool head, int id)
        {
            string baseTable = head ? kind.HeadTable : kind.BodyTable;
            string extTable = string.IsNullOrEmpty(baseTable) ? "" : baseTable + "_extradefine";
            bool hasExtra = extTable.Length > 0 && HasExtraTable(conn, extTable);
            string card = CardOf(kind);
            string fields = "";
            string join = "";
            if (card != null)
            {
                AdoXml.ReadExtend(conn, card, head ? "T" : "B", out fields, out join);
            }
            CheckExtend(extTable, hasExtra, card, fields, join);
            string sql = head ? HeadSql(kind.StType, view, fields, join) : BodySql(kind.StType, view, fields, join);
            AdoXml.QueryArg[] args = new AdoXml.QueryArg[] { AdoXml.QueryArg.Int("id", id) };
            return AdoXml.LoadDom(conn, sql, args, AdoXml.AdLockBatchOptimistic, head);
        }

        static bool HasExtraTable(object conn, string extTable)
        {
            return Rows.Scalar(conn, ExtraTableSql, new object[] { extTable }) == "1";
        }

        static object LoadPos(object conn, string stType, int id)
        {
            AdoXml.QueryArg[] args = new AdoXml.QueryArg[]
            {
                AdoXml.QueryArg.Int("id", id),
                AdoXml.QueryArg.Text("vt", stType, 10)
            };
            return AdoXml.LoadDom(conn, PosSql(), args, AdoXml.AdLockBatchOptimistic, false);
        }

        static string JoinPart(string text)
        {
            return text == null || text.Length == 0 ? "" : " " + text;
        }

        static object Swap(object oldDom, object nextDom)
        {
            if (oldDom != null && !object.ReferenceEquals(oldDom, nextDom))
            {
                ComUtil.Final(oldDom);
            }
            return nextDom;
        }
    }
}
