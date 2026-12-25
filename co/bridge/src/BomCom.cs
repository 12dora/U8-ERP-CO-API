using System;
using System.Collections.Generic;

namespace U8Co
{
    // U8API 定位一张清单的三个参数：母件物料、清单类型、版本号（标准）或替代标识（替代）。
    internal sealed class BomKey
    {
        public int PartId;
        public int Type;
        public string Code;
    }

    // 物料清单的 U8API 调用（修改和替代 BOM 的新增除外，见 BomU8）（U8ApiComBroker，AppType BOM，登录子系统 BO）。与生产订单同一套 Env / Broker，
    // API 自己开 TransactionScope 提交，不包 CoTrans。见 docs/u8-notes.md「物料清单」。
    // 审核 / 弃审 / 删除（BomAuditing / BomUnauditing / BomDelete）：AssignNormalValue partid（bas_part.PartId，整数）、
    // bomtype（1 标准、2 替代）、versionoridencode（版本号的字符串，或替代标识）。
    // 新增（BomAdd）：Connect 之后 GetExtBoEntity("extbo")，NewItem 建表头、GetSubEntity("Bom_Component")
    // 建行，行上 GetSubEntity("Bom_ComponentSubs" / "Bom_ComponentLoc") 建替代料、定位符，SetValue 填字段。
    // 调用前（建对象、Connect、填实体）出错照常报；InvokeApi 开始后的非桥异常和 IPC 错误返回给调用方按库确认。
    internal static class BomCom
    {
        internal const string AuditUrl = "U8API/BOM/BomAuditing";
        internal const string UnauditUrl = "U8API/BOM/BomUnauditing";
        internal const string DeleteUrl = "U8API/BOM/BomDelete";
        const string AddUrl = "U8API/BOM/BomAdd";

        delegate void Filler(Com com);

        internal static Exception Triple(WorkContext ctx, string url, BomKey key)
        {
            BomDry.TripleInput(key);
            return Run(ctx, url, delegate(Com com)
            {
                ComUtil.Call(com.Broker, "AssignNormalValue", new object[] { "partid", key.PartId });
                ComUtil.Call(com.Broker, "AssignNormalValue", new object[] { "bomtype", key.Type });
                ComUtil.Call(com.Broker, "AssignNormalValue", new object[] { "versionoridencode", key.Code });
            });
        }

        internal static Exception Save(WorkContext ctx, BomAsk ask, bool update)
        {
            BomDry.SaveInput(ask, update);
            if (update || ask.Type == BomAsk.Alternate)
            {
                BomSubs.Resolve(ctx.Conn, ask.Rows);
                return BomU8.Save(ctx, ask, update);
            }
            return Run(ctx, AddUrl, delegate(Com com)
            {
                com.Ext = ComUtil.Call(com.Broker, "GetExtBoEntity", new object[] { "extbo" });
                Fill(com, ask);
            });
        }

        static Exception Run(WorkContext ctx, string url, Filler fill)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录");
            }
            // 预演（校验模式）：U8API 自己提交，调用方的闸门都已查完，这里停（在 try 之外，DryRunDone 不会被下面改写）。
            DryRun.Stop(ctx, "U8API " + url.Substring(url.LastIndexOf('/') + 1));
            // 整段 Connect → 填实体 → InvokeApi → Disconnect / Final 在全机串行锁里（U8PoolGate）；调用方的确认 SQL 在锁外。
            using (U8PoolGate.Enter(ctx))
            {
                return Locked(ctx, url, fill);
            }
        }

        static Exception Locked(WorkContext ctx, string url, Filler fill)
        {
            Com com = new Com();
            try
            {
                com.Env = MoApi.Need(ComUtil.Create(MoApi.EnvProgId));
                ComUtil.Set(com.Env, "U8Login", ctx.Session.Login);
                com.Broker = MoApi.Need(ComUtil.Create(MoApi.BrokerProgId));
                ComUtil.Call(com.Broker, "Connect", new object[] { url, com.Env });
                com.Connected = true;
                fill(com);
                com.Invoked = true;
                bool ok = Values.Flag(ComUtil.Call(com.Broker, "InvokeApi", new object[0]));
                string err = Values.Text(ComUtil.Call(com.Broker, "GetLastError", new object[0])).Trim();
                return Settle(ctx, ok, err);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, ex.GetType().Name + " " + MoApi.FirstLine(ex.Message));
                if (!com.Invoked)
                {
                    throw MoApi.Failed(ex);
                }
                return ex;
            }
            finally
            {
                com.Release();
            }
        }

        // InvokeApi 返回 false：IPC 错误（U8MPool 没起）交给调用方按库确认，其余是 U8 拒绝（409 u8_rejected，去掉堆栈的原文）。
        static Exception Settle(WorkContext ctx, bool ok, string err)
        {
            if (err.Length > 0)
            {
                CoRows.Note(ctx.Item, MoApi.FirstLine(err));
            }
            if (!ok && MoApi.IsIpc(err))
            {
                return new InvalidOperationException(err);
            }
            if (!ok)
            {
                throw MoApi.Refused(err);
            }
            return null;
        }

        static void Fill(Com com, BomAsk ask)
        {
            object head = com.Keep(ComUtil.Call(com.Ext, "NewItem", new object[0]));
            Put(head, "BomType", ask.Type);
            Put(head, "InvCode", ask.InvCode);
            PutFree(head, "InvFree_", ask.Free);
            Put(head, "Version", ask.Version);
            Put(head, "VersionDesc", ask.VersionDesc);
            Put(head, "VersionEffDate", ask.EffDate);
            Put(head, "ParentScrap", ask.ParentScrap);
            object body = com.Keep(ComUtil.Call(head, "GetSubEntity", new object[] { "Bom_Component" }));
            for (int i = 0; i < ask.Rows.Count; i++)
            {
                object item = com.Keep(ComUtil.Call(body, "NewItem", new object[0]));
                FillRow(item, ask.Rows[i]);
                FillSubs(com, item, ask.Rows[i]);
            }
        }

        static void FillRow(object item, BomRow row)
        {
            Put(item, "DSortSeq", row.Seq);
            Put(item, "DOpSeq", row.OpSeq);
            Put(item, "DInvCode", row.InvCode);
            PutFree(item, "DInvFree_", row.Free);
            Put(item, "DBaseQtyN", row.QtyN);
            Put(item, "DBaseQtyD", row.QtyD);
            Put(item, "DCompScrap", row.Scrap);
            Put(item, "DWIPType", row.Wip);
            if (row.Wh.Length > 0)
            {
                Put(item, "DWhCode", row.Wh);
            }
            if (row.Remark.Length > 0)
            {
                Put(item, "DRemark", row.Remark);
            }
            Put(item, "DEffBegDate", row.EffBeg);
            Put(item, "DEffEndDate", row.EffEnd);
            FillFlags(item, row);
        }

        // 不送这些标志 SaveBOM 报 CheckStructureIntegrity（实测）。DCompScrapFlag 恒为 0：U8 不读它，已有的分段损耗原样保留。
        // 名字照 U8 BomBase._AddBomDetails 的拼写（DCostWIPRel）。
        static void FillFlags(object item, BomRow row)
        {
            Put(item, "DFVFlag", row.FvFlag);
            Put(item, "DOffset", row.Offset);
            Put(item, "DPlanRate", row.PlanRate);
            Put(item, "DByproductFlag", row.Byproduct);
            Put(item, "DAccuCostFlag", row.AccuCost);
            Put(item, "DOptionalFlag", row.Optional);
            Put(item, "DMutexRule", row.Mutex);
            Put(item, "DProductType", row.ProductType);
            Put(item, "DCompScrapFlag", 0);
            Put(item, "DCostWIPRel", row.CostWip);
        }

        // 替代料（Bom_ComponentSubs）、定位符（Bom_ComponentLoc）：一条都没有时不建子实体，U8 按空处理。
        static void FillSubs(Com com, object item, BomRow row)
        {
            if (row.Subs.Count > 0)
            {
                object subs = com.Keep(ComUtil.Call(item, "GetSubEntity", new object[] { "Bom_ComponentSubs" }));
                for (int i = 0; i < row.Subs.Count; i++)
                {
                    BomSub sub = row.Subs[i];
                    object one = com.Keep(ComUtil.Call(subs, "NewItem", new object[0]));
                    Put(one, "DSequence", sub.Seq);
                    Put(one, "DInvCode", sub.InvCode);
                    PutFree(one, "DInvFree_", sub.Free);
                    Put(one, "DFactor", sub.Factor);
                    Put(one, "DReplaceFlag", sub.Replace);
                    Put(one, "DEffBegDate", sub.EffBeg);
                    Put(one, "DEffEndDate", sub.EffEnd);
                }
            }
            if (row.Locs.Count > 0)
            {
                object locs = com.Keep(ComUtil.Call(item, "GetSubEntity", new object[] { "Bom_ComponentLoc" }));
                for (int i = 0; i < row.Locs.Count; i++)
                {
                    object one = com.Keep(ComUtil.Call(locs, "NewItem", new object[0]));
                    Put(one, "DLoc", row.Locs[i]);
                }
            }
        }

        // 自由项：U8 按存货加自由项重取物料，有值的必须带上，否则会换成不带自由项的物料。
        static void PutFree(object item, string prefix, string[] free)
        {
            for (int i = 0; i < free.Length; i++)
            {
                if (free[i].Length > 0)
                {
                    Put(item, prefix + BomReq.Num(i + 1), free[i]);
                }
            }
        }

        static void Put(object item, string name, object value)
        {
            ComUtil.Call(item, "SetValue", new object[] { name, value });
        }

        // 本次调用建的 COM 对象：扩展实体的子对象只 ReleaseOne，自己 Create 的 Env / Broker 在 Disconnect 之后 Final。
        sealed class Com
        {
            public object Env;
            public object Broker;
            public object Ext;
            public bool Connected;
            public bool Invoked;
            readonly List<object> _items = new List<object>();

            public object Keep(object item)
            {
                _items.Add(item);
                return item;
            }

            public void Release()
            {
                for (int i = _items.Count - 1; i >= 0; i--)
                {
                    ComUtil.ReleaseOne(_items[i]);
                }
                ComUtil.ReleaseOne(Ext);
                MoApi.Disconnect(Broker, Connected);
                ComUtil.Final(Broker);
                ComUtil.Final(Env);
            }
        }
    }
}
