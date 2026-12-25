using System;
using System.Data;
using System.Reflection;

namespace U8Co
{
    // 物料清单的修改和替代 BOM（BomType=2）的新增，与 U8 客户端物料清单卡片同一套：业务对象 BomEntity（BomBe）加
    // BOMExecutor 的 BFStandardBom_Save（标准）、BFSubstituteBom_Save（替代）。标准 BOM 的新增、审核、弃审、删除走 U8 API（BomCom）。
    // 修改不走 U8 API 的 BomUpdate：它在自己的事务里装载并删掉没送的行，桥看不到装载到的内容，别处刚加的行会被删掉；
    // 这里装载后先核对行版本（BomStamp）。BomAdd / BomUpdate 对替代 BOM 走不通：它们不分类型都调用 BFStandardBom_Save，
    // 那里读版本号和版本生效日期，而替代 BOM 没有这两项（docs/u8-notes.md「物料清单」）。
    // 装载、改业务对象和保存包在 U8 自己的事务里（MoU8Ctx.InTransaction），不包 CoTrans：提交之前出错就整体回滚，
    // 直接按 U8 的拒绝报；提交时出错结果未知，异常交给调用方按库确认。
    internal static class BomU8
    {
        internal const string Api = "UFSoft.U8.U8M.API";
        internal const string Bas = "UFSoft.U8.BAS.BE";
        const string FlowKey = "BO11";
        const string Standard = "BFStandardBom_Save";
        const string Substitute = "BFSubstituteBom_Save";
        static readonly object Gate = new object();
        static Net _net;

        internal static Exception Save(WorkContext ctx, BomAsk ask, bool update)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录");
            }
            DryRun.Stop(ctx, "U8 " + SaveName(ask));
            bool saved = false;
            try
            {
                using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
                {
                    Net n = Load();
                    u8.InTransaction(delegate
                    {
                        DataSet ds = Build(n, u8.Container, ask, update);
                        MoU8Refl.Call(ask.Type == BomAsk.Alternate ? n.SaveSubstitute : n.SaveStandard, new object[] { ds, u8.Container });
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
                CoRows.Note(ctx.Item, "BomU8 " + ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
                if (!saved)
                {
                    throw MoApi.Failed(ex);
                }
                return ex;
            }
        }

        static string SaveName(BomAsk ask)
        {
            return ask.Type == BomAsk.Alternate ? Substitute : Standard;
        }

        // 要保存的数据集。档案缓存按线程保留，写线程会换账套，先清掉（U8 API 每次调用前同样清）。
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
            bom.Fill(ask);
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

        // 反射拿到的 U8 成员；成功后缓存。NewEmpty、SetBillAuditValue 是 U8 API 建清单用的内部类型的公共静态方法。
        sealed class Net
        {
            public MethodInfo LoadById;
            public MethodInfo SaveStandard;
            public MethodInfo SaveSubstitute;
            public MethodInfo FlowStart;
            public MethodInfo NewEmpty;
            public MethodInfo SetAudit;
            public MethodInfo ClearRefs;

            public static Net Build()
            {
                Assembly bf = MoU8Refl.Asm(MoU8Ctx.Dispatcher);
                Assembly api = MoU8Refl.Asm(Api);
                Type bom = MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".BOMExecutor");
                Net n = new Net();
                n.LoadById = MoU8Refl.Proxy(bom, "BFStandardBom_LoadDataByParentId", 3);
                n.SaveStandard = MoU8Refl.Proxy(bom, Standard, 2);
                n.SaveSubstitute = MoU8Refl.Proxy(bom, Substitute, 2);
                n.FlowStart = MoU8Refl.Proxy(MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".BASExecutor"), "BFBasProcess_IsFlowStart", 2);
                n.NewEmpty = MoU8Refl.Proxy(MoU8Refl.Need(api, Api + ".UAPAPI.BomNewProcess"), "NewEmpty", 1);
                n.SetAudit = MoU8Refl.Proxy(MoU8Refl.Need(api, Api + ".UAPAPI.CommonInfoWritter"), "SetBillAuditValue", 3);
                n.ClearRefs = MoU8Refl.Method(MoU8Refl.Need(MoU8Refl.Asm(Bas), Bas + ".BASReferenceObject"), "ClearAll", Type.EmptyTypes);
                return n;
            }
        }
    }
}
