using System.Globalization;

namespace U8Co
{
    // 检验单（QM03 / QM04）在审批中修改的桥侧闸门（只读）。适用：受审批流控制、iVerifyStateNew 不为 0、尚未审核。
    // U8 的 bVerifyCanModify 在无界面下不核对待办人，所以桥自己查：功能权限（*11）、该单据所在审批流的发布版本是否允许修改
    // （Table_WorkFlowRelease.bModifyBizData，经 WF_ActiveFlow.PDID 关联）、操作员是否是当前待办人（Table_Task）。
    // 其他检验单、不良品处理单不在此列（没有 *11 授权），仍按 409 workflow_enabled。
    internal static class QmWfEdit
    {
        public const string NotAllowed = "流程设置审核中不允许修改";
        const string NoPermission = "没有审核中修改单据的权限";
        const string NotApprover = "只有当前审批人或退回后的提交人可以修改";

        // 在途（FlagCode=0）的审批流实例数；已结束 / 终止（iVerifyStateNew=-1 等）的单据没有，不走审批中修改。
        internal const string RunningSql = "select count(*) from WF_ActiveFlow where VoucherType=?"
            + " and VoucherId=CONVERT(varchar(20), ?) and FlagCode=0";
        // 在途实例绑定的发布版本是否允许审核中修改；没有在途实例返回空串。
        internal const string ModifySql = "select top 1 convert(varchar(5), isnull(r.bModifyBizData, 0)) from WF_ActiveFlow f"
            + " inner join Table_WorkFlowRelease r on r.PDID=f.PDID where f.VoucherType=? and f.VoucherId=CONVERT(varchar(20), ?)"
            + " and f.FlagCode=0 order by f.StartTime desc, f.ID desc";
        // 本人待办：待办人（Table_Task.cUserID 存人员编码）、任务类型 1 审批、4 弃审后重审、5 退回后重新提交（2、3 是通知类，不算），
        // 且任务属于在途实例（cProcInstID = WF_ActiveFlow.PIID，FlagCode=0），已结束流程遗留的待办不算。
        internal const string MineSql = "select count(*) from Table_Task t inner join WF_ActiveFlow f on f.PIID=t.cProcInstID"
            + " where f.FlagCode=0 and t.cVoucherType=? and t.cVoucherID=CONVERT(varchar(20), ?)"
            + " and t.cTK_State=0 and t.cTaskType in (1, 4, 5) and t.cUserID=?";
        const string TaskSql = "select convert(varchar(10), count(*)) + '|' + isnull(min(convert(varchar(40), cTK_ID)), '')"
            + " + '|' + isnull(max(convert(varchar(40), cTK_ID)), '') from Table_Task"
            + " where cVoucherType=? and cVoucherID=CONVERT(varchar(20), ?) and cTK_State=0";
        const string StateSql = "select convert(varchar(10), isnull(iVerifyStateNew, 0)) from {0} where ID=? and CVOUCHTYPE=?";

        // 审批中修改的功能 id（审批中修改单据按钮）：来料检验单 QM02010211、产品检验单 QM02020211；其他类型没有。
        public static string Auth(string kind)
        {
            if (kind == "qm_incoming_check")
            {
                return "QM02010211";
            }
            return kind == "qm_product_check" ? "QM02020211" : "";
        }

        // 走审批中修改：受控、已提交（含退回）、未审核，且是来料 / 产品检验单。
        public static bool Applies(string kind, bool controlled, bool moving, bool verified)
        {
            return controlled && moving && !verified && Auth(kind).Length > 0;
        }

        // 有在途审批流实例才走审批中修改；否则（已结束、终止）仍按 409 workflow_enabled，不查任何权限。
        public static bool Running(object conn, string vouchType, int id)
        {
            return QmSql.Dec(QmSql.Scalar(conn, RunningSql, vouchType, id)) > 0m;
        }

        // 发布版本的 bModifyBizData 读数（"1" 允许）。
        public static bool Allows(string flag)
        {
            return (flag ?? "").Trim() == "1";
        }

        // 闸门：功能权限 → 流程允许修改 → 当前待办人。通过后在 job 上记下审批状态快照，保存后回读核对。
        public static void Require(object conn, QmEditJob job, int id)
        {
            string kind = job.Ask.Kind.Name;
            PermRule rule = PermRegistry.ForKey("write:" + kind + ":update_in_wf");
            PermContext perm = PermCheck.Of(job.Ctx);
            if (rule == null || perm == null || !perm.HasAny(rule.Auths))
            {
                throw new BridgeException(403, "no_permission", NoPermission);
            }
            if (!Allows(QmSql.Scalar(conn, ModifySql, job.VouchType, id)))
            {
                throw new BridgeException(409, "workflow_enabled", NotAllowed);
            }
            string person = Person(job.Ctx);
            if (person.Length == 0)
            {
                throw new BridgeException(409, "not_current_approver", "操作员未关联人员");
            }
            if (QmSql.Dec(QmSql.Scalar(conn, MineSql, job.VouchType, id, person)) <= 0m)
            {
                throw new BridgeException(409, "not_current_approver", NotApprover);
            }
            job.InWf = true;
            job.WfState = Snapshot(conn, job);
        }

        // 审批状态快照：iVerifyStateNew | 待办数 | 最小、最大任务号。修改不应改动它；任何一项变化都按结果未知处理。
        public static string Snapshot(object conn, QmEditJob job)
        {
            string sql = string.Format(CultureInfo.InvariantCulture, StateSql, CoRows.Ident(job.HeadTable));
            return QmSql.Scalar(conn, sql, job.Id, job.VouchType) + "#" + QmSql.Scalar(conn, TaskSql, job.VouchType, job.Id);
        }

        static string Person(WorkContext ctx)
        {
            if (ctx == null || ctx.Session == null || ctx.Session.EmployeeId == null)
            {
                return "";
            }
            return ctx.Session.EmployeeId.Trim();
        }
    }
}
