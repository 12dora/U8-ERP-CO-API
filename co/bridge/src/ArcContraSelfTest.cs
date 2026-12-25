using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的发运方式、付款条件和三张对照表部分：只测纯逻辑（档案定义、编码、EAI 报文、预演模式、权限登记、删除引用、解析范围），
    // 不连库、不建 COM、不读 U8 目录（字段表用与 RsXml 相同的固定表）。
    internal static class ArcContraSelfTest
    {
        static readonly string[] Names = new string[]
        {
            ArcKindRwMore.Shipping, ArcKindRwMore.PayCondition, ArcKindRwMore.VoucherRd, ArcKindRwMore.WhInv, ArcKindRwMore.InvPos
        };

        public static void Run()
        {
            CheckKinds();
            CheckCodes();
            CheckEnvelope();
            for (int i = 0; i < Names.Length; i++)
            {
                CheckWiring(Names[i]);
            }
            CheckRefs();
        }

        static void CheckKinds()
        {
            ArcKind ship = ArcKind.Find(ArcKindRwMore.Shipping);
            Expect("shipping kind", ship.Root == "shippingchoice" && ship.RsFile == "ShippingChoiceXmlRs.xml" && ship.CodeMax == 2);
            ArcKind pay = ArcKind.Find(ArcKindRwMore.PayCondition);
            Expect("pay kind", pay.Root == "paycondition" && pay.CodeMax == 3 && pay.DefaultOf("creditdays") == "0"
                && pay.NameTag == null && pay.Blocked("name"));
            CheckContraKinds();
        }

        static void CheckContraKinds()
        {
            ArcKind rd = ArcKind.Find(ArcKindRwMore.VoucherRd);
            Expect("voucher rd kind", rd.NameTag == null && rd.Blocked("cvbtid") && rd.CodeTags.Length == 1 && rd.Key == "cVBTID");
            ArcKind wh = ArcKind.Find(ArcKindRwMore.WhInv);
            Expect("warehouse inventory read only", wh.ReadOnly && PermRegistry.ForKey(ArcGuard.RuleKey(ArcKindRwMore.WhInv, "create")) == null);
            ArcKind pos = ArcKind.Find(ArcKindRwMore.InvPos);
            Expect("inventory position kind", pos.Root == "invposcontrapose" && pos.Blocked("cposcode") && !pos.Blocked("iprior"));
            CheckWritable();
        }

        static void CheckWritable()
        {
            for (int i = 0; i < Names.Length; i++)
            {
                ArcKind k = ArcKind.Find(Names[i]);
                if (Names[i] != ArcKindRwMore.WhInv)
                {
                    Expect("writable " + Names[i], !k.ReadOnly && !k.NoDelete && k.RoRead);
                }
            }
        }

        static void CheckCodes()
        {
            ArcKind wh = ArcKind.Find(ArcKindRwMore.WhInv);
            object[] parts = ArcPair.KeyArgs(wh, "01:A\\:1");
            Expect("warehouse inventory code", (string)parts[0] == "01" && (string)parts[1] == "A:1");
            Expect("warehouse inventory where", ArcPair.KeyWhere(wh) == "cWhCode=? AND cInvCode=?");
            Expect("inventory position where", ArcPair.KeyWhere(ArcKind.Find(ArcKindRwMore.InvPos)) == "cInvCode=? AND cPosCode=?");
            Expect("voucher rd where", ArcPair.KeyWhere(ArcKind.Find(ArcKindRwMore.VoucherRd)) == "cVBTID=?");
        }

        // 对照表按编码两段的标签发，不发 <code>；发运方式发 <code>。
        static void CheckEnvelope()
        {
            ArcBag bag = new ArcBag();
            bag.Put("iprior", "1");
            ArcReq req = Req(ArcKindRwMore.InvPos, "A1:0101", new string[] { "cinvcode", "cinvcode", "cposcode", "cposcode", "iprior", "iPrior" });
            string xml = ArcXml.Envelope(req, "add", bag);
            Expect("contrast envelope", xml.IndexOf("<invposcontrapose><cinvcode>A1</cinvcode><cposcode>0101</cposcode><iprior>1</iprior>"
                + "</invposcontrapose>", StringComparison.Ordinal) > 0);
            req = Req(ArcKindRwMore.Shipping, "01", new string[] { "code", "cSCCode", "name", "cSCName" });
            xml = ArcXml.Envelope(req, "delete", new ArcBag());
            Expect("shipping envelope", xml.IndexOf("roottag='shippingchoice'", StringComparison.Ordinal) > 0
                && xml.IndexOf("<shippingchoice><code>01</code></shippingchoice>", StringComparison.Ordinal) > 0);
        }

        // 写入走 EAI（预演 validate），读写权限都登记。
        static void CheckWiring(string name)
        {
            string[] ops = name == ArcKindRwMore.WhInv ? new string[0]
                : ArcKind.Find(name).NoUpdate ? new string[] { "create", "delete" }
                : new string[] { "create", "update", "delete" };
            for (int i = 0; i < ops.Length; i++)
            {
                Expect(name + " dry " + ops[i], DryRunModes.Lookup("archives/" + ops[i], name, "archive_" + ops[i], "") == "validate");
                Expect(name + " write rule " + ops[i], PermRegistry.ForKey(ArcGuard.RuleKey(name, ops[i])) != null);
            }
            PermRule read = PermRegistry.ForKey("archive:" + name);
            Expect(name + " read rule", read != null && read.Auths.Length == 2);
        }

        static void CheckRefs()
        {
            Expect("refs", ArcRefs.Covers(ArcKindRwMore.Shipping) && ArcRefs.Covers(ArcKindRwMore.PayCondition));
            Expect("resolve", ArcResolveReq.Supports(ArcKind.Find(ArcKindRwMore.Shipping))
                && ArcResolveReq.Supports(ArcKind.Find(ArcKindRwMore.PayCondition))
                && !ArcResolveReq.Supports(ArcKind.Find(ArcKindRwMore.VoucherRd))
                && !ArcResolveReq.Supports(ArcKind.Find(ArcKindRwMore.WhInv))
                && !ArcResolveReq.Supports(ArcKind.Find(ArcKindRwMore.InvPos)));
            Expect("field refs", (string)MetaRefs.FieldRefs()["csccode"] == ArcKindRwMore.Shipping
                && (string)MetaRefs.FieldRefs()["cpaycode"] == ArcKindRwMore.PayCondition);
        }

        // 不经 ArcReq.Parse（它要读 U8 目录的 RsXml）：手工组请求。
        static ArcReq Req(string archive, string code, string[] pairs)
        {
            ArcReq req = new ArcReq();
            req.Op = "create";
            req.Kind = ArcKind.Find(archive);
            req.Code = code;
            req.Map = ArcMap.Fixed(pairs);
            return req;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
