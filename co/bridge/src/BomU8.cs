using System;
using System.Collections;
using System.Data;
using System.Reflection;

namespace U8Co
{
    // 物料清单全部写操作（标准与替代 BOM 的新增、修改、审核、弃审、删除），与 U8 客户端物料清单卡片同一套组件：
    // 业务对象 BomEntity（BomBe）加 BOMExecutor 的 BFStandardBom_Save（标准）、BFSubstituteBom_Save（替代）和
    // BFBomStateProcess_ChangeState（审核 / 弃审）。不经 U8ApiComBroker。
    // 新增、修改、删除包在 U8 自己的事务里（MoU8Ctx.InTransaction），不包 CoTrans：提交之前出错整体回滚并按 U8 拒绝报；
    // 提交时出错结果未知，异常交给调用方按库确认。审核 / 弃审由 BFBomStateProcess_ChangeState 自行开启 RequiresNew 事务。
    // 修改装载后先核对行版本（BomStamp），避免覆盖期间其他会话的改动（docs/u8-notes.md「物料清单」）。
    internal static class BomU8
    {
        internal const string Api = "UFSoft.U8.U8M.API";
        internal const string Bas = "UFSoft.U8.BAS.BE";
        const string FlowKey = "BO11";
        const string Standard = "BFStandardBom_Save";
        const string Substitute = "BFSubstituteBom_Save";
        const string StateOp = "BFBomStateProcess_ChangeState";
        static readonly string[] RefusalNames = new string[]
        {
            "UFBusinessException", "CheckException", "UFNoDataException",
            "U8MDBConcurrentException", "U8MPersistenceError", "U8MErrorException"
        };
        static readonly object Gate = new object();
        static Net _net;

        internal static Exception Save(WorkContext ctx, BomAsk ask, bool update)
        {
            BomDry.SaveInput(ask, update);
            RequireLogin(ctx);
            DryRun.Stop(ctx, "U8 " + SaveName(ask.Type));
            BomSubs.Resolve(ctx.Conn, ask.Rows);
            bool saved = false;
            try
            {
                using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
                {
                    Net n = Load();
                    u8.InTransaction(delegate
                    {
                        DataSet ds = Build(n, u8.Container, ask, update);
                        MoU8Refl.Call(SaveOf(n, ask.Type), new object[] { ds, u8.Container });
                        saved = true;
                    });
                }
                return null;
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return HandleError(ctx, ex, saved);
            }
        }

        // 审核 / 弃审：先装载读取 StrUfts，再交 BFBomStateProcess_ChangeState（其内部自带 RequiresNew 事务）。
        // 装载阶段出错时尚未变更状态，直接抛；进入状态变更后出错返回给调用方回读确认。
        internal static Exception ChangeState(WorkContext ctx, int id, BomKey key, bool verify)
        {
            BomDry.TripleInput(key);
            RequireLogin(ctx);
            DryRun.Stop(ctx, "U8 " + StateOp);
            bool invoked = false;
            try
            {
                using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
                {
                    Net n = Load();
                    MoU8Refl.Call(n.ClearRefs, null);
                    DataSet ds = (DataSet)MoU8Refl.Call(n.LoadById, new object[] { id, 0, u8.Container });
                    Hashtable args = StateArgs(n.BomType, n.StateProc, id, key.Type, verify, StrUftsOf(ds));
                    invoked = true;
                    MoU8Refl.Call(n.ChangeState, new object[] { args, u8.Container });
                }
                return null;
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return HandleError(ctx, ex, invoked);
            }
        }

        // 删除：U8 事务内装载、BomBe.Delete 标记删除，再按清单类型保存（同 U8 客户端卡片删除）。
        internal static Exception Delete(WorkContext ctx, int id, BomKey key)
        {
            BomDry.TripleInput(key);
            RequireLogin(ctx);
            DryRun.Stop(ctx, "U8 " + SaveName(key.Type));
            bool saved = false;
            try
            {
                using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
                {
                    Net n = Load();
                    u8.InTransaction(delegate
                    {
                        MoU8Refl.Call(n.ClearRefs, null);
                        DataSet ds = (DataSet)MoU8Refl.Call(n.LoadById, new object[] { id, 0, u8.Container });
                        BomBe.Open(ds).Delete();
                        MoU8Refl.Call(SaveOf(n, key.Type), new object[] { ds, u8.Container });
                        saved = true;
                    });
                }
                return null;
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return HandleError(ctx, ex, saved);
            }
        }

        internal static Hashtable StateArgs(Type bomTypeEnum, Type stateProcEnum, int bomId, int bomType, bool verify, string ufts)
        {
            Hashtable args = new Hashtable();
            args.Add("BomType", Enum.ToObject(bomTypeEnum, bomType));
            args.Add("BomId", bomId);
            args.Add("ProcessType", Enum.ToObject(stateProcEnum, verify ? 2 : 1));
            args.Add("Ufts", ufts);
            args.Add("Reason", "");
            return args;
        }

        internal static string StrUftsOf(DataSet ds)
        {
            if (ds == null || !ds.Tables.Contains("StandardBom") || ds.Tables["StandardBom"].Rows.Count == 0
                || !ds.Tables["StandardBom"].Columns.Contains("StrUfts"))
            {
                throw MoU8Refl.Missing("StrUfts");
            }
            return Values.Text(ds.Tables["StandardBom"].Rows[0]["StrUfts"]);
        }

        // U8 业务与校验异常：事务提交前由组件抛出并已回滚，直接按 409 u8_rejected 返回。
        internal static bool IsRefusal(Exception ex)
        {
            return ex != null && Array.IndexOf(RefusalNames, ex.GetType().Name) >= 0;
        }

        static void RequireLogin(WorkContext ctx)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录");
            }
        }

        static Exception HandleError(WorkContext ctx, Exception ex, bool reachedCommit)
        {
            CoRows.Note(ctx.Item, "BomU8 " + ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
            if (!reachedCommit)
            {
                throw MoApi.Failed(ex);
            }
            return ex;
        }

        static string SaveName(int bomType)
        {
            return bomType == BomAsk.Alternate ? Substitute : Standard;
        }

        static MethodInfo SaveOf(Net n, int bomType)
        {
            return bomType == BomAsk.Alternate ? n.SaveSubstitute : n.SaveStandard;
        }

        // 要保存的数据集。档案缓存按线程保留，写线程会换账套，先清掉。
        static DataSet Build(Net n, object container, BomAsk ask, bool update)
        {
            MoU8Refl.Call(n.ClearRefs, null);
            DataSet ds = (DataSet)(update ? MoU8Refl.Call(n.LoadById, new object[] { ask.BomId, 0, container })
                : MoU8Refl.Call(n.NewEmpty, new object[] { container }));
            if (update)
            {
                BomStamp.Require(ds, ask.Stamp);
            }
            BomBe bom = BomBe.Open(ds);
            if (!update)
            {
                MoU8Refl.Call(n.SetAudit, bom.AuditArgs(n.SetAudit.GetParameters()[0].ParameterType));
                bom.NewHead(ask);
            }
            bom.Fill(ask, update);
            bom.Pack();
            if (!update && (bool)MoU8Refl.Call(n.FlowStart, new object[] { FlowKey, container }))
            {
                ds.Tables["StandardBom"].Rows[0]["IsWFControlled"] = 1;
            }
            return ds;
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

        // 反射拿到的 U8 成员；成功后缓存。NewEmpty、SetBillAuditValue 初始化空的标准 BOM 数据集与缺省审核信息。
        sealed class Net
        {
            public MethodInfo LoadById;
            public MethodInfo SaveStandard;
            public MethodInfo SaveSubstitute;
            public MethodInfo ChangeState;
            public MethodInfo FlowStart;
            public MethodInfo NewEmpty;
            public MethodInfo SetAudit;
            public MethodInfo ClearRefs;
            public Type BomType;
            public Type StateProc;

            public static Net Build()
            {
                Assembly bf = MoU8Refl.Asm(MoU8Ctx.Dispatcher);
                Assembly api = MoU8Refl.Asm(Api);
                Assembly common = MoU8Refl.Asm(MoOrderU8.Common);
                Type bom = MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".BOMExecutor");
                Net n = new Net();
                n.LoadById = MoU8Refl.Proxy(bom, "BFStandardBom_LoadDataByParentId", 3);
                n.SaveStandard = MoU8Refl.Proxy(bom, Standard, 2);
                n.SaveSubstitute = MoU8Refl.Proxy(bom, Substitute, 2);
                n.ChangeState = MoU8Refl.Proxy(bom, StateOp, 2);
                n.FlowStart = MoU8Refl.Proxy(MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".BASExecutor"), "BFBasProcess_IsFlowStart", 2);
                n.NewEmpty = MoU8Refl.Proxy(MoU8Refl.Need(api, Api + ".UAPAPI.BomNewProcess"), "NewEmpty", 1);
                n.SetAudit = MoU8Refl.Proxy(MoU8Refl.Need(api, Api + ".UAPAPI.CommonInfoWritter"), "SetBillAuditValue", 3);
                n.ClearRefs = MoU8Refl.Method(MoU8Refl.Need(MoU8Refl.Asm(Bas), Bas + ".BASReferenceObject"), "ClearAll", Type.EmptyTypes);
                n.BomType = MoU8Refl.Need(common, MoOrderU8.Common + ".EnumBOMCatalogType");
                n.StateProc = MoU8Refl.Need(common, MoOrderU8.Common + ".EnumStateProcessType");
                return n;
            }
        }
    }
}
