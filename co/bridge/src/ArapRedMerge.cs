using System;
using System.Collections.Generic;

namespace U8Co
{
    // 合并后的一张红票对冲单据：同一张单据（类型 + 单号）的各项金额相加（Ask.Line 为 0，整张）；Named 是调用方给的发票行
    // （只校验属于本单）。
    internal sealed class RedAskDoc
    {
        public TransferAskLine Ask;
        public List<int> Named = new List<int>();
    }

    // 红票对冲按单据整张进行：U8 的 AP_JZ_Red 与核销的 Save 一样，在核销方式不是按行核销的线程上不按 redvouch / bluevouch 的
    // iinvid 落行（按行核销的线程上按 iinvid 落行，所以报文 iinvid 一律 0，见 ArapRedPlan.Xml），而是把每个
    // vouch 的金额按单据行先后（iBVid 升序）冲有余额的行，同一次调用里各 vouch 都用调用前的余额（测试账套实测：一张两行蓝字
    // 发票拆成两个 bluevouch 时处理行与请求不符；只给第二行时金额落在第一行）。所以同一张单据的各项合并成一个 vouch，
    // 桥按同样的顺序（ArapRedRule.Spread，整张各行）算出期望的逐行处理行再核对。
    internal static class ArapRedMerge
    {
        // 单号不分大小写（同 API 的校验和 SQL Server 的比较），合并后的单号由闸门换成库里的写法。
        public static List<RedAskDoc> Merge(List<TransferAskLine> lines)
        {
            List<RedAskDoc> docs = new List<RedAskDoc>();
            Dictionary<string, RedAskDoc> byKey = new Dictionary<string, RedAskDoc>(StringComparer.OrdinalIgnoreCase);
            foreach (TransferAskLine line in lines)
            {
                string key = line.Type + "|" + line.Code;
                RedAskDoc doc;
                if (!byKey.TryGetValue(key, out doc))
                {
                    doc = new RedAskDoc();
                    doc.Ask = new TransferAskLine();
                    doc.Ask.Type = line.Type;
                    doc.Ask.Code = line.Code;
                    byKey[key] = doc;
                    docs.Add(doc);
                }
                doc.Ask.Amount += line.Amount;
                if (line.Line > 0)
                {
                    doc.Named.Add(line.Line);
                }
            }
            return docs;
        }

        // 一张单据的各笔合成一个 vouch 的金额（原币、本币）；iinvid 为 0（U8 按行先后分摊），审核行取第一笔的。
        public static decimal[] Sum(List<RedPiece> pieces)
        {
            decimal[] sum = new decimal[2];
            foreach (RedPiece p in pieces)
            {
                sum[0] += p.F;
                sum[1] += p.N;
            }
            return sum;
        }
    }
}
