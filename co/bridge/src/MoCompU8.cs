using System;
using System.Data;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // 子件增删改调用的 U8 生产制造组件，与 U8 生产订单卡片（MO02001 / 已审核修改 MO03002 的子件页）同一套，
    // 反射调用 UFSoft.U8.U8M.BFDispatcher.MOMExecutor 的真实公共静态方法（代理按自己的方法名拼 BF 动作）：
    //   BFMOrder_LoadData / BFMOrder_LoadAuditData(string command="LoadById", int moId, ctx)：表头 + 行，不含子件；
    //   BFMOrder_LoadMoAllocates(string "ByMoDId", int moDId, ctx)、BFMOrder_LoadMoAllocateSubs(同)：每行的子件、替代料，
    //     用 UFSoft.U8.U8M.Common.DataObjectReBuilder.MergeWithExclude(源, 目标, 排除表) 并进订单数据集（同 U8 API 的 MOrderAPI）；
    //   BFMomProcess_GetSTFlag / GetSTApplyFlag(int allocateId, ctx)：子件有材料出库 / 领料申请（卡片删除前的检查）；
    //   BFMomProcess_HMOSaveWithDocNoPara(MOrderDs, AutoDocNoGenerateParam=null, ctx)：未审核保存；
    //   BFMomProcess_AuditdMoSave(int type=1 生产订单, DataSet, ctx)：已审核保存（「变更」）。
    // 两个保存都自己提交（EnterpriseServiceOption 3），不包 CoTrans。每一步记一条 CoRows.Note，跑测试账套时能看出停在哪一步。
    internal sealed class MoCompU8
    {
        internal const string Common = "UFSoft.U8.U8M.Common";
        static readonly object Gate = new object();
        static Net _net;

        readonly Net _n;
        readonly MoU8Ctx _ctx;
        readonly WorkItem _item;

        MoCompU8(Net n, MoU8Ctx ctx, WorkItem item)
        {
            _n = n;
            _ctx = ctx;
            _item = item;
        }

        // 必须在 U8Resolve.Enter 之后、MoU8Ctx.Open 之后调用。缺成员 503 com_unavailable。
        public static MoCompU8 Bind(MoU8Ctx ctx, WorkItem item)
        {
            try
            {
                return new MoCompU8(Load(), ctx, item);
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

        public bool StFlag(int allocateId)
        {
            return Flag("BFMomProcess_GetSTFlag", _n.StFlag, allocateId);
        }

        public bool StApplyFlag(int allocateId)
        {
            return Flag("BFMomProcess_GetSTApplyFlag", _n.StApply, allocateId);
        }

        bool Flag(string name, MethodInfo m, int allocateId)
        {
            object r = Step(name, m, new object[] { allocateId, _ctx.Container });
            bool hit = r is bool && (bool)r;
            Note(name + " " + MoCompPlan.Num(allocateId) + " = " + (hit ? "true" : "false"));
            return hit;
        }

        // 保存：异常原样抛给调用方（MoComp 按回读决定 409 / 503 / 504）。
        public void Save(DataSet ds, bool audited)
        {
            string name = audited ? "BFMomProcess_AuditdMoSave" : "BFMomProcess_HMOSaveWithDocNoPara";
            Note(name + " 开始 " + MoCompDs.Counts(ds));
            object r;
            try
            {
                r = audited ? MoU8Refl.Call(_n.AuditSave, new object[] { 1, ds, _ctx.Container })
                    : MoU8Refl.Call(_n.Save, new object[] { ds, null, _ctx.Container });
            }
            catch (Exception ex)
            {
                Note(name + " " + ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
                throw;
            }
            Note(name + " 返回 " + Values.Text(r));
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
            CoRows.Note(_item, "MoComp " + text);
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
