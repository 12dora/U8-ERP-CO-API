using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data;
using System.Globalization;

namespace U8Co
{
    // 生产订单审核 / 弃审（MOMExecutor.BFMomProcess_MOStatusProcess）的批处理表构造与结果核对，
    // 字段与筛选规则照 U8 客户端 OrderBatchTarget / OrderBatchProcessor（纯数据，不连库、不碰 U8 组件）。
    internal sealed class MoStatusPlan
    {
        public int MoId;
        public string MoCode;
        public DataSet Input;
        public ListDictionary AllMoDId;
        public HashSet<int> Targets;
        public int TargetCount;

        // 重复计划（MoClass=3）不能走生产订单审核 / 删除。
        internal static void CheckNoRepetitive(DataSet ds)
        {
            if (ds == null || !ds.Tables.Contains(MoCompDs.Lines))
            {
                return;
            }
            DataTable lines = ds.Tables[MoCompDs.Lines];
            for (int i = 0; i < lines.Rows.Count; i++)
            {
                if (IntCol(lines.Rows[i], "MoClass") == 3)
                {
                    throw new BridgeException(409, "u8_rejected", "重复计划订单不支持此操作");
                }
            }
        }

        // 从 BFMOrder_LoadData 返回的数据集构造审核（RLS）/ 弃审（UNR）入参。
        internal static MoStatusPlan Build(DataSet ds, bool verify)
        {
            if (ds == null || !ds.Tables.Contains(MoCompDs.Order) || ds.Tables[MoCompDs.Order].Rows.Count == 0
                || !ds.Tables.Contains(MoCompDs.Lines) || ds.Tables[MoCompDs.Lines].Rows.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 未返回生产订单");
            }
            CheckNoRepetitive(ds);
            DataRow head = ds.Tables[MoCompDs.Order].Rows[0];
            MoStatusPlan plan = new MoStatusPlan();
            plan.MoId = IntCol(head, "MoId");
            plan.MoCode = StrCol(head, "MoCode");
            plan.AllMoDId = new ListDictionary();
            plan.Targets = new HashSet<int>();
            DataTable dt = CreateTable();
            DataTable lines = ds.Tables[MoCompDs.Lines];
            for (int i = 0; i < lines.Rows.Count; i++)
            {
                AddLine(lines.Rows[i], plan, dt, verify);
            }
            if (dt.Rows.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", verify ? "单据已审核" : "单据未审核");
            }
            plan.Input = new DataSet();
            plan.Input.Tables.Add(dt);
            plan.TargetCount = dt.Rows.Count;
            return plan;
        }

        static void AddLine(DataRow src, MoStatusPlan plan, DataTable dt, bool verify)
        {
            int moDId = IntCol(src, "MoDId");
            string ufts = StrCol(src, "Ufts3");
            plan.AllMoDId.Add(moDId, ufts);
            int status = IntCol(src, "Status");
            bool want = verify ? (status == 1 || status == 2) : (status == 3);
            if (!want)
            {
                return;
            }
            if (IntCol(src, "IsWFControlled") == 1)
            {
                throw new BridgeException(409, "workflow_enabled", "单据已启用审批流，本期不支持");
            }
            if (BoolCol(src, "FmFlag") || (!verify && BoolCol(src, "ReformFlag")))
            {
                throw new BridgeException(409, "u8_rejected", RejectText(verify, -1));
            }
            dt.Rows.Add(CopyRow(dt.NewRow(), src, plan.MoCode, ufts));
            plan.Targets.Add(moDId);
        }

        static DataRow CopyRow(DataRow dst, DataRow src, string moCode, string ufts)
        {
            dst["Type"] = 0;
            dst["Ufts"] = ufts;
            dst["MoDId"] = IntCol(src, "MoDId");
            dst["MoId"] = IntCol(src, "MoId");
            dst["SortSeq"] = IntCol(src, "SortSeq");
            dst["VerifyState"] = IntCol(src, "iVerifyState");
            dst["ReturnCount"] = IntCol(src, "iReturnCount");
            dst["MoCode"] = moCode;
            dst["MDeptCode"] = StrCol(src, "MDeptCode");
            dst["Procdate"] = DateTime.Now;
            dst["CollectiveFlag"] = IntCol(src, "CollectiveFlag");
            dst["MoClass"] = IntCol(src, "MoClass");
            dst["OrdFlag"] = BoolCol(src, "OrdFlag");
            dst["CustBomId"] = IntCol(src, "CustBomId");
            dst["BomType"] = ByteCol(src, "BomType");
            dst["InvCode"] = StrCol(src, "InvCode");
            dst["OrderDId"] = IntCol(src, "OrderDId");
            dst["OrderType"] = ByteCol(src, "OrderType");
            dst["Status"] = ByteCol(src, "Status");
            dst["FmFlag"] = BoolCol(src, "FmFlag");
            dst["RoutingId"] = IntCol(src, "RoutingId");
            dst["BomId"] = IntCol(src, "BomId");
            dst["PartId"] = IntCol(src, "PartId");
            return dst;
        }

        static DataTable CreateTable()
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("Type", typeof(int));
            dt.Columns.Add("Ufts", typeof(string));
            dt.Columns.Add("MoDId", typeof(int));
            dt.Columns.Add("MoId", typeof(int));
            dt.Columns.Add("SortSeq", typeof(int));
            dt.Columns.Add("VerifyState", typeof(int));
            dt.Columns.Add("ReturnCount", typeof(int));
            dt.Columns.Add("MoCode", typeof(string));
            dt.Columns.Add("MDeptCode", typeof(string));
            dt.Columns.Add("Procdate", typeof(DateTime));
            dt.Columns.Add("CollectiveFlag", typeof(int));
            dt.Columns.Add("MoClass", typeof(int));
            dt.Columns.Add("OrdFlag", typeof(bool));
            dt.Columns.Add("CustBomId", typeof(int));
            dt.Columns.Add("BomType", typeof(byte));
            dt.Columns.Add("InvCode", typeof(string));
            dt.Columns.Add("OrderDId", typeof(int));
            dt.Columns.Add("OrderType", typeof(byte));
            dt.Columns.Add("Status", typeof(byte));
            dt.Columns.Add("FmFlag", typeof(bool));
            dt.Columns.Add("RoutingId", typeof(int));
            dt.Columns.Add("BomId", typeof(int));
            dt.Columns.Add("PartId", typeof(int));
            return dt;
        }

        // 核对 BFMomProcess_MOStatusProcess 返回表：每个目标 MoDId 必须恰好有一条明确成功（Errflag=false）的记录，
        // 缺少目标、重复、未知行、缺少或空 Errflag、或任一行 Errflag=true 均在提交前拒绝回滚。
        internal static List<int> CheckResult(DataSet res, MoStatusPlan plan, bool verify, WorkItem item)
        {
            DataTable dt = ResultTable(res, plan, verify);
            HashSet<int> seen = new HashSet<int>();
            List<int> succ = new List<int>();
            bool failed = false;
            int errNo = -1;
            for (int i = 0; i < dt.Rows.Count; i++)
            {
                if (!AcceptResultRow(dt.Rows[i], plan.Targets, seen, succ, item, ref errNo))
                {
                    failed = true;
                }
            }
            if (failed || succ.Count != plan.Targets.Count)
            {
                throw new BridgeException(409, "u8_rejected", RejectText(verify, errNo));
            }
            return succ;
        }

        static DataTable ResultTable(DataSet res, MoStatusPlan plan, bool verify)
        {
            if (res == null || res.Tables.Count == 0 || plan == null || plan.Targets == null || plan.Targets.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", RejectText(verify, -1));
            }
            DataTable dt = res.Tables[0];
            if (!dt.Columns.Contains("MoDId") || !dt.Columns.Contains("Errflag"))
            {
                throw new BridgeException(409, "u8_rejected", RejectText(verify, -1));
            }
            return dt;
        }

        static bool AcceptResultRow(DataRow row, HashSet<int> targets, HashSet<int> seen, List<int> succ, WorkItem item,
            ref int errNo)
        {
            if (row.IsNull("MoDId"))
            {
                return false;
            }
            int moDId = IntCol(row, "MoDId");
            bool errFlag;
            if (!TryBoolCol(row, "Errflag", out errFlag))
            {
                return false;
            }
            if (errFlag)
            {
                int no = IntCol(row, "ErrNo");
                CoRows.Note(item, "MoStatus " + BomReq.Num(moDId) + " ErrNo=" + BomReq.Num(no));
                if (errNo < 0)
                {
                    errNo = no;
                }
                return false;
            }
            if (!targets.Contains(moDId) || !seen.Add(moDId))
            {
                return false;
            }
            succ.Add(moDId);
            return true;
        }

        static bool TryBoolCol(DataRow row, string col, out bool value)
        {
            value = false;
            if (!row.Table.Columns.Contains(col) || row.IsNull(col))
            {
                return false;
            }
            try
            {
                value = Convert.ToBoolean(row[col], CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // 审核且启用自动生成车间工序计划（AutoSFCFlag）时，挑选带工艺路线的成功行交给 BFSfcProcess_MoToMoRouting。
        internal static DataTable BuildSfc(MoStatusPlan plan, List<int> succ)
        {
            DataTable dt = new DataTable("MoOrders");
            dt.Columns.Add("MoCode", typeof(string));
            dt.Columns.Add("MoDId", typeof(int));
            dt.Columns.Add("SortSeq", typeof(int));
            dt.Columns.Add("DMoClass", typeof(int));
            dt.Columns.Add("DPFlag", typeof(string));
            dt.Columns.Add("ufts", typeof(string));
            DataTable src = plan.Input.Tables[0];
            for (int i = 0; i < src.Rows.Count; i++)
            {
                int moDId = IntCol(src.Rows[i], "MoDId");
                if (IntCol(src.Rows[i], "RoutingId") == 0 || !succ.Contains(moDId))
                {
                    continue;
                }
                DataRow r = dt.NewRow();
                r["MoCode"] = src.Rows[i]["MoCode"];
                r["MoDId"] = moDId;
                r["SortSeq"] = src.Rows[i]["SortSeq"];
                r["DMoClass"] = src.Rows[i]["MoClass"];
                r["DPFlag"] = IntCol(src.Rows[i], "CollectiveFlag") > 0 ? "*" : "";
                r["ufts"] = "";
                dt.Rows.Add(r);
            }
            return dt;
        }

        static string RejectText(bool verify, int errNo)
        {
            if (errNo == 0)
            {
                return verify ? "无权限审核该生产订单或单据已被其他会话修改" : "无权限弃审该生产订单或单据已被其他会话修改";
            }
            if (!verify && errNo == 101)
            {
                return "本月成本已计算，不能弃审该生产订单";
            }
            return verify ? "U8 未审核该生产订单" : "U8 未弃审该生产订单，请检查是否已有报检、领料或入库";
        }

        static int IntCol(DataRow row, string col)
        {
            if (!row.Table.Columns.Contains(col) || row.IsNull(col))
            {
                return 0;
            }
            return Convert.ToInt32(row[col], CultureInfo.InvariantCulture);
        }

        static byte ByteCol(DataRow row, string col)
        {
            if (!row.Table.Columns.Contains(col) || row.IsNull(col))
            {
                return 0;
            }
            return Convert.ToByte(row[col], CultureInfo.InvariantCulture);
        }

        static bool BoolCol(DataRow row, string col)
        {
            if (!row.Table.Columns.Contains(col) || row.IsNull(col))
            {
                return false;
            }
            return Convert.ToBoolean(row[col], CultureInfo.InvariantCulture);
        }

        static string StrCol(DataRow row, string col)
        {
            if (!row.Table.Columns.Contains(col) || row.IsNull(col))
            {
                return "";
            }
            return Convert.ToString(row[col], CultureInfo.InvariantCulture);
        }
    }
}
