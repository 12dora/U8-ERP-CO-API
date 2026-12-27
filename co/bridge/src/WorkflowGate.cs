using System;

namespace U8Co
{
    // 某张单据表是否启用了审批流。Unknown：AuditBizObjects 里没有这张表，判断不了，放行还是拒绝由调用方定。
    internal enum WorkflowState
    {
        Off,
        On,
        Unknown
    }

    // 「单据表是否启用审批流」的唯一读取处：表名和 SQL 只写在这里。审批流表本身不存在时各调用方都拒绝，在这里统一 409。
    // 没有业务对象行时各调用方不同：销售订单、发货单、库存单据拒绝（Require）；采购与应收应付单据、无来源采购入库放行（RefuseReleased）。
    internal static class WorkflowGate
    {
        // 查询有没有行：参数是 SQL 和单据表名。自检用假的查询代替数据库。
        internal delegate bool RowProbe(string sql, string table);

        const string DirtyRead = " with(nolock)";

        public static void Ensure(object conn, bool saleOrder, HeadState head)
        {
            Require(conn, saleOrder ? "SO_SOMain" : "DispatchList", head.Workflow);
        }

        // 判断不了和已启用都拒绝；flagged 是单据自己的审批流标志。
        internal static void Require(object conn, string table, bool flagged)
        {
            Require(ProbeOf(conn), table, flagged);
        }

        internal static void Require(RowProbe probe, string table, bool flagged)
        {
            WorkflowState state = Read(probe, table, flagged);
            if (state == WorkflowState.Unknown)
            {
                throw NoObject();
            }
            if (state == WorkflowState.On)
            {
                throw Enabled();
            }
        }

        // 只在已启用时拒绝：没有业务对象行时放行，交给 U8。直接查发布表，发布表不存在时照样 409。
        // committed 为真时只读已提交的数据（采购单据），为假时加 nolock。
        internal static void RefuseReleased(object conn, string table, bool committed)
        {
            RefuseReleased(ProbeOf(conn), table, committed);
        }

        internal static void RefuseReleased(RowProbe probe, string table, bool committed)
        {
            if (Released(probe, table, committed))
            {
                throw Enabled();
            }
        }

        // flagged 为真（单据上已标记）时不再查发布表。
        static WorkflowState Read(RowProbe probe, string table, bool flagged)
        {
            if (!HasObject(probe, table, false))
            {
                return WorkflowState.Unknown;
            }
            if (flagged)
            {
                return WorkflowState.On;
            }
            return Released(probe, table, false) ? WorkflowState.On : WorkflowState.Off;
        }

        static bool Released(RowProbe probe, string table, bool committed)
        {
            // 业务对象 ID 不写死，按 AuditBizObjects.srcTable 对到发布表。事件是对象 ID 加 .Submit。
            string sql = "select top 1 r.cBizObjectId from " + ReleaseFrom(committed ? "" : DirtyRead) + " where o.srcTable = ?";
            return Exists(probe, sql, table);
        }

        // 「提交流程已发布并启用」的唯一条件：发布表的行属于已登记的业务对象 o、事件是该对象的 .Submit、Status = 0。
        // 调用方在后面按 o.srcTable 或 o.cBizObjectId 选对象。
        internal static string ReleaseFrom(string hint)
        {
            return "Table_WorkFlowRelease r" + hint + " inner join AuditBizObjects o" + hint
                + " on o.cBizObjectId = r.cBizObjectId and r.Status = 0 and r.cBizEventId = o.cBizObjectId + '.Submit'";
        }

        // 几种单据同表时（质量单据）按业务对象 ID 查提交流程是否已发布。AuditBizObjectFlows.nStatus 每种单据出厂都是 3，不能用来判断。
        internal static bool ReleasedFor(object conn, string objectId)
        {
            return ReleasedFor(ProbeOf(conn), objectId);
        }

        internal static bool ReleasedFor(RowProbe probe, string objectId)
        {
            return Exists(probe, "select top 1 r.cBizObjectId from " + ReleaseFrom("") + " where o.cBizObjectId = ?", objectId);
        }

        // AuditBizObjects 里登记了这张单据表。
        internal static bool HasObject(object conn, string table, bool committed)
        {
            return HasObject(ProbeOf(conn), table, committed);
        }

        static bool HasObject(RowProbe probe, string table, bool committed)
        {
            string sql = "select top 1 o.cBizObjectId from AuditBizObjects o" + (committed ? "" : DirtyRead) + " where o.srcTable=?";
            return Exists(probe, sql, table);
        }

        internal static BridgeException NoObject()
        {
            return new BridgeException(409, "workflow_unknown", "AuditBizObjects 没有该单据表");
        }

        internal static BridgeException Enabled()
        {
            return new BridgeException(409, "workflow_enabled", "单据已启用审批流，本期不支持");
        }

        internal static BridgeException TableUnavailable()
        {
            return new BridgeException(409, "workflow_unknown", "审批流表不可用");
        }

        static RowProbe ProbeOf(object conn)
        {
            return delegate(string sql, string table)
            {
                return SqlNativeError.Guard(conn, delegate
                {
                    return Rows.One(conn, sql, new object[] { table }) != null;
                }, SqlNativeError.IsMissingObject, TableUnavailable);
            };
        }

        static bool Exists(RowProbe probe, string sql, string table)
        {
            return probe(sql, table);
        }
    }
}
