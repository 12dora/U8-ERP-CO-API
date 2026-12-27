using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的发货单参照多张销售订单部分：声明与锁键、请求解析、来源表头核对（RequireSameOrder）、核对字段的路径。不连库、不建 COM。
    internal static class SaleGenSoSrcSelfTest
    {
        public static void Run()
        {
            CheckApply();
            CheckSame();
            CheckLocked();
            CheckAudit();
            CheckHeadSkip();
            CheckPinPath();
            Expect("meta feature", (bool)MetaHook.MetaFeatures()["dispatch_multi_source"]);
        }

        static void CheckApply()
        {
            WorkItem item = Item();
            GenSources.Apply(Body(2m), item, null);
            GenSources.CheckSource(item);
            Expect("apply", item.Id == 801 && item.GenSources.Length == 2);
            Expect("keys", Keys(item) == "sale_order:801,sale_order:802,new:dispatch");
            WorkItem single = Item();
            single.Id = 7;
            Expect("single keys", Keys(single) == "sale_order:7,new:dispatch");
            BridgeException negative = Thrown(delegate { GenSources.Apply(Body(-1m), Item(), null); });
            Expect("negative", negative != null && negative.Status == 400);
            WorkItem other = Item();
            GenSources.Apply(Body(1m), other, null);
            other.Source = Kinds.Find("sale_quote");
            BridgeException wrong = Thrown(delegate { GenSources.CheckSource(other); });
            Expect("wrong source", wrong != null && wrong.Message == "sources 只用于参照销售订单生成发货单");
        }

        static void CheckSame()
        {
            Dictionary<string, object> first = Party();
            Dictionary<string, object> same = Party();
            same["iexchrate"] = "1.0000000000";
            same["ccuscode"] = "c900001";
            same["cmemo"] = "x";
            same["cdefine1"] = "x";
            same["cpersoncode"] = "P900002";
            same["bcashsale"] = "False";
            SaleGen.RequireSameOrder(first, same);
            Dictionary<string, object> other = Party();
            other["itaxrate"] = "6";
            other["bcashsale"] = "True";
            other["caddcode"] = "02";
            BridgeException ex = Thrown(delegate { SaleGen.RequireSameOrder(first, other); });
            Expect("differs", ex != null && ex.Status == 409 && ex.Code == "state_mismatch");
            Expect("message", ex.Message == "来源订单的表头税率、现款结算、收货地址编码须与第一张来源相同");
            Expect("reason", (string)ex.Detail["reason"] == "source_mismatch");
            Expect("fields", string.Join(",", Array.ConvertAll((object[])ex.Detail["fields"], Convert.ToString))
                == "itaxrate,bcashsale,caddcode");
            Expect("no view row", Thrown(delegate { SaleGen.RequireSameOrder(first, null); }) != null);
        }

        // 保存的事务里加锁重读的订单行：剩余不够、已关闭、不存在都 409。
        static void CheckLocked()
        {
            SaleGen.RefuseShort(Locked("5", "3", ""), 2m);
            Expect("short", Refused(Locked("5", "3", ""), 3m) == "超过可生单数量");
            Expect("closed", Refused(Locked("5", "0", "u"), 1m) == "单据已关闭");
            Expect("gone", Refused(null, 1m) == "销售订单行不存在");
        }

        static string Refused(Dictionary<string, object> row, decimal qty)
        {
            BridgeException ex = Thrown(delegate { SaleGen.RefuseShort(row, qty); });
            return ex != null && ex.Status == 409 && ex.Code == "state_mismatch" ? ex.Message : "";
        }

        static Dictionary<string, object> Locked(string qty, string shipped, string closer)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["iQuantity"] = qty;
            row["iFHQuantity"] = shipped;
            row["cSCloser"] = closer;
            return row;
        }

        // 审计行：sources 记全部来源（登录前的草稿和工作线程的草稿一致）；单张不写 source_ids。
        static void CheckAudit()
        {
            WorkItem item = Item();
            AuditDraft early = new AuditDraft();
            GenSources.Apply(Body(1m), item, early);
            Expect("audit early", Audited(early) == "801,802" && early.Id == 801);
            Expect("audit worker", Audited(WorkRun.DraftOf(item)) == "801,802");
            WorkItem single = Item();
            single.Id = 7;
            Expect("audit single", Audited(WorkRun.DraftOf(single)) == null);
        }

        static string Audited(AuditDraft draft)
        {
            Dictionary<string, object> row = AuditLog.Row(new BridgeConfig(), draft, "ok", "", "", 0);
            object ids;
            return row.TryGetValue("source_ids", out ids) ? string.Join(",", Array.ConvertAll((object[])ids, Convert.ToString)) : null;
        }

        // 来源订单自己的变更人、打印次数、系统条码不进新单。
        static void CheckHeadSkip()
        {
            string skip = "," + SaleGen.HeadSkip + ",";
            foreach (string col in new string[] { "cchanger", "iprintcount", "csysbarcode" })
            {
                Expect("head skip " + col, skip.Contains("," + col + ","));
            }
        }

        static void CheckPinPath()
        {
            List<InvPinLine> lines = new List<InvPinLine>();
            lines.Add(Pin("sources.1.lines.0"));
            lines.Add(Pin(null));
            SalePins pins = SalePins.Collect(SalePins.Dispatch, lines);
            Expect("pin path", pins.Items[0].Path == "sources.1.lines.0.cbdefine1" && pins.Items[1].Path == "lines.1.cbdefine1");
        }

        static InvPinLine Pin(string at)
        {
            InvPinLine line = new InvPinLine();
            line.At = at;
            line.Fields = new Dictionary<string, object>();
            line.Fields["cbdefine1"] = "x";
            return line;
        }

        static Dictionary<string, object> Party()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["ccuscode"] = "C900001";
            map["cexch_name"] = "人民币";
            map["iexchrate"] = "1";
            map["itaxrate"] = "13";
            map["cpersoncode"] = "P900001";
            map["bcashsale"] = null;
            return map;
        }

        static WorkItem Item()
        {
            WorkItem item = new WorkItem();
            item.Type = Kinds.Find("dispatch");
            item.Source = Kinds.Find("sale_order");
            return item;
        }

        static string Keys(WorkItem item)
        {
            return string.Join(",", GenSources.LockKeys(item, GenSources.Find("dispatch")));
        }

        static Dictionary<string, object> Body(decimal qty)
        {
            ArrayList sources = new ArrayList();
            for (int id = 801; id <= 802; id++)
            {
                Dictionary<string, object> line = new Dictionary<string, object>();
                line["source_line_id"] = id;
                line["quantity"] = qty;
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["id"] = id;
                one["lines"] = new ArrayList(new object[] { line });
                sources.Add(one);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body[GenSources.Field] = sources;
            return body;
        }

        static BridgeException Thrown(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex;
            }
            return null;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_gen_so_src " + name);
            }
        }
    }
}
