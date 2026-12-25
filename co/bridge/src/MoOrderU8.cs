using System;
using System.Data;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // 生产订单修改的装载与保存（行字段、子件、替代料共用），与 U8 生产订单卡片（未审核 MO02001、已审核 MO03002）同一套：
    // 反射调用 UFSoft.U8.U8M.BFDispatcher.MOMExecutor 的真实公共静态方法（代理按自己的方法名拼 BF 动作）：
    //   BFMOrder_LoadData / BFMOrder_LoadAuditData(string command="LoadById", int moId, ctx)：表头 + 行，不含子件；
    //   BFMOrder_LoadMoAllocates(string "ByMoDId", int moDId, ctx)、BFMOrder_LoadMoAllocateSubs(同)：每行的子件、替代料，
    //     用 UFSoft.U8.U8M.Common.DataObjectReBuilder.MergeWithExclude(源, 目标, 排除表) 并进订单数据集；
    //   BFMomProcess_GetSTFlag / GetSTApplyFlag(int allocateId, ctx)：子件有材料出库 / 领料申请（卡片删除前的检查）；
    //   BFMomProcess_HMOSaveWithDocNoPara(MOrderDs, AutoDocNoGenerateParam=null, ctx)：未审核保存；
    //   BFMomProcess_AuditdMoSave(int type=1 生产订单, DataSet, ctx)：已审核保存（「变更」）。
    // 按数据集行状态写库：没动的行、子件保留 AllocateId；行数量变了时保存里按新旧数量的比例重算变动用量子件。
    // Pack 和保存包在 U8 自己的事务里（MoU8Ctx.InTransaction），不包 CoTrans。每一步记一条 CoRows.Note，跑测试账套时能看出停在哪一步。
    internal sealed class MoOrderU8
    {
        internal const string Common = "UFSoft.U8.U8M.Common";
        static readonly object Gate = new object();
        static Net _net;

        readonly Net _n;
        readonly MoU8Ctx _ctx;
        readonly WorkItem _item;

        MoOrderU8(Net n, MoU8Ctx ctx, WorkItem item)
        {
            _n = n;
            _ctx = ctx;
            _item = item;
        }

        // 必须在 U8Resolve.Enter 之后、MoU8Ctx.Open 之后调用。缺成员 503 com_unavailable。
        public static MoOrderU8 Bind(MoU8Ctx ctx, WorkItem item)
        {
            try
            {
                return new MoOrderU8(Load(), ctx, item);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw MoApi.Failed(ex);
            }
        }

        // 整张订单：表头 + 全部行 + 每行的子件和替代料（只改一行也装全，数据集要完整）。没有子件的行 U8 抛 UFNoDataException，跳过。
        public DataSet Load(int moId, bool audited)
        {
            string name = audited ? "BFMOrder_LoadAuditData" : "BFMOrder_LoadData";
            DataSet ds = Step(name, audited ? _n.LoadAudit : _n.LoadData, new object[] { "LoadById", moId, _ctx.Container }) as DataSet;
            if (ds == null || !ds.Tables.Contains(MoCompDs.Lines) || ds.Tables[MoCompDs.Lines].Rows.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有返回生产订单");
            }
            DataTable lines = ds.Tables[MoCompDs.Lines];
            for (int i = 0; i < lines.Rows.Count; i++)
            {
                int moDId = Convert.ToInt32(lines.Rows[i]["MoDId"], CultureInfo.InvariantCulture);
                Merge(ds, _n.LoadAllocs, "BFMOrder_LoadMoAllocates", moDId, new string[] { "OrderDetails" });
                Merge(ds, _n.LoadSubs, "BFMOrder_LoadMoAllocateSubs", moDId, new string[0]);
            }
            Note("装载完成 " + MoCompDs.Counts(ds));
            MoCompDs.Settle(ds, _item);
            return ds;
        }

        void Merge(DataSet ds, MethodInfo load, string name, int moDId, string[] exclude)
        {
            DataSet part;
            try
            {
                part = MoU8Refl.Call(load, new object[] { "ByMoDId", moDId, _ctx.Container }) as DataSet;
            }
            catch (Exception ex)
            {
                if (ex.GetType().Name == "UFNoDataException")
                {
                    return;
                }
                throw Fail(name, ex);
            }
            if (part == null)
            {
                return;
            }
            Step("DataObjectReBuilder.MergeWithExclude", _n.Merge, new object[] { part, ds, exclude });
        }

        // U8 卡片删除子件前的检查：有材料出库（GetSTFlag）或领料申请（GetSTApplyFlag）就不删。
        public void RequireNoIssue(int allocateId)
        {
            if (Flag("BFMomProcess_GetSTFlag", _n.StFlag, allocateId))
            {
                throw new BridgeException(409, "state_mismatch", MoCompSql.OutText);
            }
            if (Flag("BFMomProcess_GetSTApplyFlag", _n.StApply, allocateId))
            {
                throw new BridgeException(409, "state_mismatch", MoCompSql.AppText);
            }
        }

        bool Flag(string name, MethodInfo m, int allocateId)
        {
            object r = Step(name, m, new object[] { allocateId, _ctx.Container });
            bool hit = r is bool && (bool)r;
            Note(name + " " + MoCompPlan.Num(allocateId) + " = " + (hit ? "true" : "false"));
            return hit;
        }

        // 行字段的赋值（业务对象当场检查，出错时什么都没写）。
        public void Edit(DataSet ds, MoPlan plan)
        {
            Before("MOrder 赋值", delegate { MoOrderBe.Open(ds).Apply(plan); });
        }

        // 自由项变了的子件由业务对象取物料（检查同 U8 子件页）。
        public void Parts(DataSet ds, MoCompRun run)
        {
            if (run.Ops.Exists(delegate(MoCompOp op) { return op.FreeChanged; }))
            {
                Before("子件 SetPartId", delegate { MoOrderBe.Open(ds).Parts(run); });
            }
        }

        void Before(string name, Action step)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                throw Fail(name, ex);
            }
        }

        // 结构检查、写修改人（Pack）和保存，放在一个事务里：U8 正常返回才提交，中途任何拒绝或异常都整体回滚。
        // Pack 的拒绝直接抛；保存或提交的异常返回给调用方，由回读确认库里没变（提交时断线结果未知）。
        public Exception Save(DataSet ds, bool audited)
        {
            string name = audited ? "BFMomProcess_AuditdMoSave" : "BFMomProcess_HMOSaveWithDocNoPara";
            try
            {
                bool wide = _ctx.InTransaction(delegate
                {
                    Before("MOrder.Pack", delegate { MoOrderBe.Open(ds).Pack(); });
                    Note(name + " 开始 " + MoCompDs.Counts(ds));
                    object r = audited ? MoU8Refl.Call(_n.AuditSave, new object[] { 1, ds, _ctx.Container })
                        : MoU8Refl.Call(_n.Save, new object[] { ds, null, _ctx.Container });
                    Note(name + " 返回 " + Values.Text(r));
                });
                Note(name + " 已提交" + (wide ? "（分布式事务）" : ""));
                return null;
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Note(name + " " + ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
                return ex;
            }
        }

        // 保存之前的调用：出错时什么都没写，按 MoApi.Failed 报（IPC 503，其余 409 u8_rejected），并记下是哪一步。
        object Step(string name, MethodInfo m, object[] args)
        {
            try
            {
                return MoU8Refl.Call(m, args);
            }
            catch (Exception ex)
            {
                throw Fail(name, ex);
            }
        }

        BridgeException Fail(string name, Exception ex)
        {
            Note(name + " " + ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
            return ex is BridgeException ? (BridgeException)ex : MoApi.Failed(ex);
        }

        void Note(string text)
        {
            CoRows.Note(_item, "MoOrder " + text);
        }

        static Net Load()
        {
            lock (Gate)
            {
                if (_net == null)
                {
                    _net = Net.Build();
                }
                return _net;
            }
        }

        sealed class Net
        {
            public MethodInfo LoadData;
            public MethodInfo LoadAudit;
            public MethodInfo LoadAllocs;
            public MethodInfo LoadSubs;
            public MethodInfo Merge;
            public MethodInfo StFlag;
            public MethodInfo StApply;
            public MethodInfo Save;
            public MethodInfo AuditSave;

            public static Net Build()
            {
                Assembly bf = MoU8Refl.Asm(MoU8Ctx.Dispatcher);
                Type mom = MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".MOMExecutor");
                Net n = new Net();
                n.LoadData = MoU8Refl.Proxy(mom, "BFMOrder_LoadData", 3);
                n.LoadAudit = MoU8Refl.Proxy(mom, "BFMOrder_LoadAuditData", 3);
                n.LoadAllocs = MoU8Refl.Proxy(mom, "BFMOrder_LoadMoAllocates", 3);
                n.LoadSubs = MoU8Refl.Proxy(mom, "BFMOrder_LoadMoAllocateSubs", 3);
                n.StFlag = MoU8Refl.Proxy(mom, "BFMomProcess_GetSTFlag", 2);
                n.StApply = MoU8Refl.Proxy(mom, "BFMomProcess_GetSTApplyFlag", 2);
                n.Save = MoU8Refl.Proxy(mom, "BFMomProcess_HMOSaveWithDocNoPara", 3);
                n.AuditSave = MoU8Refl.Proxy(mom, "BFMomProcess_AuditdMoSave", 3);
                Type rebuild = MoU8Refl.Need(MoU8Refl.Asm(Common), Common + ".DataObjectReBuilder");
                n.Merge = MoU8Refl.Method(rebuild, "MergeWithExclude", new Type[] { typeof(DataSet), typeof(DataSet), typeof(string[]) });
                return n;
            }
        }
    }
}
