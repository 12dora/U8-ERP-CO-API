using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // 生产订单的新增、修改、审核 / 弃审、删除，与 U8 客户端生产订单卡片（MO02001 / MO03002）和批处理同一套组件：
    // 反射调用 UFSoft.U8.U8M.BFDispatcher.MOMExecutor（及 U8MCommonExecutor / BASExecutor / SFExecutor）的真实公共静态方法：
    //   BFMOrder_LoadData / BFMOrder_LoadAuditData(string "LoadById", int moId, ctx)：表头 + 行，不含子件；
    //   BFMOrder_LoadMoAllocates / BFMOrder_LoadMoAllocateSubs(string "ByMoDId", int moDId, ctx)：每行子件与替代料；
    //   BFMomProcess_GetSTFlag / GetSTApplyFlag(int allocateId, ctx)：子件材料出库 / 领料申请检查；
    //   BFVoucher_GetVoucherID("MO21", docParam, false, ctx)：新增未指定单号时预取单号；
    //   BFMomProcess_HMOSaveWithDocNoPara / BFMomProcess_ExPortMOSave(MOrderDs, AutoDocNoGenerateParam, ctx)：新增 / 未审核修改 / 删除；
    //   BFMomProcess_AuditdMoSave(1, DataSet, ctx)：已审核修改（「变更」）；
    //   BFMomProcess_MOStatusProcess("RLS"/"UNR", DataSet, ListDictionary, ctx)：审核 / 弃审；
    //   BFSfcProcess_MoToMoRouting(count, DataTable, ctx)：审核且 AutoSFCFlag 打开时生成车间工序计划；
    //   BFBasProcess_IsExistVariation / BFMomProcess_SaveVariation：变更日志。
    // 写操作全部包在 U8 自己的事务里（MoU8Ctx.InTransaction），不包 CoTrans。提交前出错即回滚并按 U8 拒绝报；提交时出错返回给调用方回读确认。
    internal sealed class MoOrderU8
    {
        internal const string Common = MoOrderU8Net.Common;
        internal const string DoSchema = MoOrderU8Net.DoSchema;
        internal const string GSetup = MoOrderU8Net.GSetup;
        static readonly object Gate = new object();
        static MoOrderU8Net _net;

        readonly MoOrderU8Net _n;
        readonly MoU8Ctx _ctx;
        readonly WorkItem _item;

        MoOrderU8(MoOrderU8Net n, MoU8Ctx ctx, WorkItem item)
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
                return new MoOrderU8(LoadNet(), ctx, item);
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

        // 仅装载表头和行（不装子件），供审核 / 弃审使用。
        public DataSet LoadHeaderLines(int moId)
        {
            DataSet ds = Step("BFMOrder_LoadData", _n.LoadData, new object[] { "LoadById", moId, _ctx.Container }) as DataSet;
            if (ds == null || !ds.Tables.Contains(MoCompDs.Lines) || ds.Tables[MoCompDs.Lines].Rows.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 未返回生产订单");
            }
            return ds;
        }

        // 整张订单：表头 + 全部行 + 每行的子件和替代料（只改一行或整单删除也装全）。没有子件的行 U8 抛 UFNoDataException，跳过。
        public DataSet Load(int moId, bool audited)
        {
            string name = audited ? "BFMOrder_LoadAuditData" : "BFMOrder_LoadData";
            DataSet ds = Step(name, audited ? _n.LoadAudit : _n.LoadData, new object[] { "LoadById", moId, _ctx.Container }) as DataSet;
            if (ds == null || !ds.Tables.Contains(MoCompDs.Lines) || ds.Tables[MoCompDs.Lines].Rows.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 未返回生产订单");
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

        // 构造待新增的生产订单数据集和业务对象（不写库）：清档案缓存、建空白 MOrderDs、取编号参数并赋值表头、行与子件。
        public MoOrderNew BuildCreate(MoCreateAsk ask)
        {
            MoOrderNew made = new MoOrderNew();
            Before("MOrder 新增赋值", delegate
            {
                MoU8Refl.Call(_n.ClearRefs, null);
                DataSet ds = (DataSet)Activator.CreateInstance(_n.OrderDs);
                object orders = MoOrderBe.Get(ds, "Order");
                object head = MoOrderBe.Call(orders, "NewOrderRow", new object[0]);
                MoOrderBe.Call(orders, "AddOrderRow", new object[] { head });
                MoOrderBe order = MoOrderBe.Open(ds);
                object docNoParam = MakeDocNoParam();
                string code = ResolveDocNo(ask.Code, docNoParam);
                order.FillCreate(code, ask);
                made.Ds = ds;
                made.Order = order;
                made.DocNoParam = docNoParam;
            });
            Note("新增准备完成 " + MoCompDs.Counts(made.Ds));
            return made;
        }

        // 新增保存：Pack 后调 BFMomProcess_HMOSaveWithDocNoPara（按 BOM 展开）或 BFMomProcess_ExPortMOSave（带子件）。
        // 提交前出错整笔回滚并直接抛 409；提交时出错返回异常供调用方回读确认。
        public Exception SaveNew(MoOrderNew made, bool hasComps, out int moId)
        {
            string name = hasComps ? "BFMomProcess_ExPortMOSave" : "BFMomProcess_HMOSaveWithDocNoPara";
            int got = 0;
            bool committing = false;
            try
            {
                bool wide = _ctx.InTransaction(delegate
                {
                    Before("MOrder.Pack", delegate { made.Order.Pack(); });
                    Note(name + " 开始 " + MoCompDs.Counts(made.Ds));
                    object r = MoU8Refl.Call(hasComps ? _n.ExPortSave : _n.Save, new object[] { made.Ds, made.DocNoParam, _ctx.Container });
                    got = r == null ? 0 : Convert.ToInt32(r, CultureInfo.InvariantCulture);
                    Note(name + " 返回 " + BomReq.Num(got));
                    committing = true;
                });
                Note(name + " 已提交" + (wide ? "（分布式事务）" : ""));
                moId = got;
                return null;
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                moId = got;
                if (!committing)
                {
                    throw Fail(name, ex);
                }
                Note(name + " 提交异常 " + ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
                return ex;
            }
        }

        // 整单删除：标记删除、调 BFMomProcess_HMOSaveWithDocNoPara，按选项记变更日志。提交前出错回滚并抛 409，提交时出错返回回读。
        public Exception Delete(DataSet ds, int moId, string moCode)
        {
            const string name = "BFMomProcess_HMOSaveWithDocNoPara";
            bool committing = false;
            try
            {
                bool wide = _ctx.InTransaction(delegate
                {
                    Before("MOrder Delete", delegate { MoOrderBe.Open(ds).Delete(); });
                    Note(name + " 删除开始 " + MoCompDs.Counts(ds));
                    MoU8Refl.Call(_n.Save, new object[] { ds, null, _ctx.Container });
                    if (LogVariation())
                    {
                        SaveVariation(moId, moCode, _n.VarDelete, 0, 0);
                    }
                    committing = true;
                });
                Note(name + " 删除已提交" + (wide ? "（分布式事务）" : ""));
                return null;
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (!committing)
                {
                    throw Fail(name, ex);
                }
                Note(name + " 删除提交异常 " + ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
                return ex;
            }
        }

        // 审核（RLS）/ 弃审（UNR）：按选项写变更日志、调 BFMomProcess_MOStatusProcess、核对每行 Errflag、按选项生成工序计划。
        // 任一行失败或提交前出错即回滚并抛 409；提交时出错返回异常供回读。
        public Exception Status(MoStatusPlan plan, bool verify)
        {
            string tag = verify ? "RLS" : "UNR";
            string name = "BFMomProcess_MOStatusProcess(" + tag + ")";
            bool committing = false;
            try
            {
                bool wide = _ctx.InTransaction(delegate
                {
                    RunStatus(plan, verify, tag);
                    committing = true;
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
                if (!committing)
                {
                    throw Fail(name, ex);
                }
                Note(name + " 提交异常 " + ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
                return ex;
            }
        }

        void RunStatus(MoStatusPlan plan, bool verify, string tag)
        {
            bool log = LogVariation();
            if (log)
            {
                EnsureVariation(plan.MoId, plan.MoCode);
            }
            DataSet res = MoU8Refl.Call(_n.StatusProcess, new object[] { tag, plan.Input, plan.AllMoDId, _ctx.Container }) as DataSet;
            List<int> succ = MoStatusPlan.CheckResult(res, plan, verify, _item);
            if (verify && AutoSfc())
            {
                RunSfc(plan, succ);
            }
            if (log && succ.Count > 0)
            {
                SaveVariation(plan.MoId, plan.MoCode, _n.VarModify, 1, 1);
            }
        }

        // 与 U8 MOrderAPI 及客户端 OrderBatchProcessor 一致：工序计划未生成行（selcol > 0）只记提示，不回滚审核。
        void RunSfc(MoStatusPlan plan, List<int> succ)
        {
            DataTable sfc = MoStatusPlan.BuildSfc(plan, succ);
            if (sfc.Rows.Count == 0)
            {
                return;
            }
            DataTable res = MoU8Refl.Call(_n.MoToRouting, new object[] { sfc.Rows.Count, sfc, _ctx.Container }) as DataTable;
            if (res == null)
            {
                return;
            }
            DataRow[] failed = res.Select("selcol > 0");
            if (failed.Length > 0)
            {
                Note("BFSfcProcess_MoToMoRouting 未生成 " + BomReq.Num(failed.Length) + " 行");
            }
        }

        object MakeDocNoParam()
        {
            object info = _ctx.LoginInfo();
            if (info == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 登录上下文不可用");
            }
            object param = MoU8Refl.Unwrap(delegate { return _n.DocNoCtor.Invoke(new object[] { _n.DocNoHandAuto, "MO21" }); });
            Hashtable map = (Hashtable)MoOrderBe.Get(param, "Paramaters");
            Type t = info.GetType();
            map["CreateUser"] = LoginField(info, t, "UserId");
            map["CreateDate"] = LoginField(info, t, "OperDate");
            return param;
        }

        string ResolveDocNo(string given, object docNoParam)
        {
            if (!string.IsNullOrEmpty(given))
            {
                MoOrderBe.Set(docNoParam, "IsCurrentDocNoByHand", true);
                return given;
            }
            Hashtable map = (Hashtable)MoOrderBe.Get(docNoParam, "Paramaters");
            string preview = Values.Text(MoU8Refl.Call(_n.GetVoucherId, new object[] { "MO21", map, false, _ctx.Container }));
            MoOrderBe.Set(docNoParam, "IsCurrentDocNoByHand", false);
            return preview;
        }

        static object LoginField(object info, Type t, string name)
        {
            FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (f == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 登录上下文缺少字段 " + name);
            }
            return f.GetValue(info);
        }

        bool LogVariation()
        {
            object opt = Options();
            return FlagProp(opt, "MoLogNAStatus") || FlagProp(opt, "MoLogFMStatus") || FlagProp(opt, "MoLogOPStatus");
        }

        bool AutoSfc()
        {
            return FlagProp(Options(), "AutoSFCFlag");
        }

        object Options()
        {
            object inst = MoU8Refl.Unwrap(delegate { return _n.ParamsInstance.GetValue(null, null); });
            return MoOrderBe.Get(inst, "Options");
        }

        static bool FlagProp(object target, string name)
        {
            object v = MoOrderBe.Get(target, name);
            return v is bool && (bool)v;
        }

        void EnsureVariation(int moId, string moCode)
        {
            Hashtable ht = new Hashtable();
            ht["BillType"] = "MOM";
            ht["BillNo"] = moCode;
            ht["BillId"] = moId;
            object exists = MoU8Refl.Call(_n.IsExistVariation, new object[] { ht, _ctx.Container });
            if (!(exists is bool && (bool)exists))
            {
                SaveVariation(moId, moCode, _n.VarModify, 1, 1);
            }
        }

        void SaveVariation(int moId, string moCode, object status, int detail, int allocate)
        {
            MoU8Refl.Call(_n.SaveVariation, new object[] { moId, moCode, status, _n.VarManual, detail, allocate, "", _ctx.Container });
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

        // 修改保存：结构检查、写修改人（Pack）和保存放在一个事务里，U8 正常返回才提交，中途任何拒绝或异常都整体回滚。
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

        static MoOrderU8Net LoadNet()
        {
            lock (Gate)
            {
                if (_net == null)
                {
                    _net = MoOrderU8Net.Build();
                }
                return _net;
            }
        }
    }
}
