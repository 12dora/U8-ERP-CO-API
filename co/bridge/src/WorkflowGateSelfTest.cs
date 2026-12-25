using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的审批流闸门（WorkflowGate）：两类调用方在有无业务对象行、是否已发布、审批流表不存在时放行还是拒绝。
    // 用假的查询，不连库。
    internal static class WorkflowGateSelfTest
    {
        const string Unknown = "workflow_unknown";
        const string Enabled = "workflow_enabled";
        const string NoObject = "AuditBizObjects 没有该单据表";
        const string NoTable = "审批流表不可用";

        public static void Run()
        {
            // 采购单据、无来源采购入库：没有业务对象行放行；没有业务对象行且发布表不存在仍 409。
            Expect("released off", Released(Fake(true, false, false)) == "");
            Expect("released on", Released(Fake(true, true, false)).StartsWith(Enabled, StringComparison.Ordinal));
            Expect("released no object", Released(Fake(false, false, false)) == "");
            Expect("released no object no table", Released(Fake(false, false, true)) == Unknown + " " + NoTable);
            // 销售订单、发货单、库存单据：没有业务对象行就拒绝；单据已标记时不查发布表。
            Expect("require off", Required(Fake(true, false, false), false) == "");
            Expect("require on", Required(Fake(true, true, false), false).StartsWith(Enabled, StringComparison.Ordinal));
            Expect("require no object", Required(Fake(false, false, true), true) == Unknown + " " + NoObject);
            Expect("require no table", Required(Fake(true, false, true), false) == Unknown + " " + NoTable);
            Expect("require flagged", Required(Fake(true, false, true), true).StartsWith(Enabled, StringComparison.Ordinal));
            CheckHints();
            CheckObject();
        }

        // 按业务对象查：须有已登记的业务对象、该对象的提交事件、Status = 0；体检用同一条件。
        static void CheckObject()
        {
            string seen = "";
            WorkflowGate.RowProbe probe = delegate(string sql, string id)
            {
                seen = id + " " + sql;
                return true;
            };
            Expect("object on", WorkflowGate.ReleasedFor(probe, "QM03"));
            Expect("object sql", seen.StartsWith("QM03 ", StringComparison.Ordinal) && seen.Contains(WorkflowGate.ReleaseFrom(""))
                && seen.EndsWith("where o.cBizObjectId = ?", StringComparison.Ordinal));
            Expect("object off", !WorkflowGate.ReleasedFor(Fake(true, false, false), "QM05"));
            Expect("readiness sql", ReportsReadinessSql.WorkflowSql.Contains(WorkflowGate.ReleaseFrom("")));
        }

        // 采购单据只读已提交的数据，其余加 nolock。
        static void CheckHints()
        {
            List<string> seen = new List<string>();
            WorkflowGate.RowProbe probe = delegate(string sql, string table)
            {
                seen.Add(sql);
                return false;
            };
            WorkflowGate.RefuseReleased(probe, "PO_Pomain", true);
            WorkflowGate.RefuseReleased(probe, "RdRecord01", false);
            Expect("hint count", seen.Count == 2);
            Expect("hint committed", seen[0].IndexOf("nolock", StringComparison.Ordinal) < 0);
            Expect("hint nolock", seen[1].IndexOf("Table_WorkFlowRelease r with(nolock)", StringComparison.Ordinal) > 0
                && seen[1].IndexOf("AuditBizObjects o with(nolock)", StringComparison.Ordinal) > 0);
        }

        // row：业务对象行存在；released：流程已发布；missing：发布表不存在（SQL Server 的原文）。
        static WorkflowGate.RowProbe Fake(bool row, bool released, bool missing)
        {
            return delegate(string sql, string table)
            {
                if (sql.IndexOf("Table_WorkFlowRelease", StringComparison.Ordinal) < 0)
                {
                    return row;
                }
                if (missing)
                {
                    throw new InvalidOperationException("Invalid object name 'Table_WorkFlowRelease'.");
                }
                return released;
            };
        }

        static string Released(WorkflowGate.RowProbe probe)
        {
            return Caught(delegate { WorkflowGate.RefuseReleased(probe, "PO_Pomain", true); });
        }

        static string Required(WorkflowGate.RowProbe probe, bool flagged)
        {
            return Caught(delegate { WorkflowGate.Require(probe, "SO_SOMain", flagged); });
        }

        static string Caught(Action act)
        {
            try
            {
                act();
                return "";
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409 ? ex.Code + " " + ex.Message : "status " + ex.Status;
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("workflow gate " + name);
            }
        }
    }
}
