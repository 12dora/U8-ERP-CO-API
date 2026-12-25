using System;
using System.Collections.Generic;

namespace U8Co
{
    // 不合格品记录单（45，卡片 0314）、不合格品处理单（46，卡片 0315）：同表 ScrapVouch / ScrapVouchs，按 cVouchType 区分。
    // 同走 USERPCO.VoucherCO，由 StockMisc 分派；这里放两种单据自己的字段、缺省值和必填。
    // 记录单：把仓库里的合格品记为不合格品。审核时 U8 加该仓库的不合格品数量 fDisableQuantity，并生成一张未审核的
    // 其他出库单（cBusType / cSource = 不合格品），那张单审核后才减现存量。
    // 处理单：审核时减 fDisableQuantity，不生成出入库单；处理数量不能超过不合格品现存量，由 U8 判断。
    // U8 没有记录单与处理单之间的关联列，两者只通过不合格品现存量衔接。
    internal static class StockScrap
    {
        internal const string RecordName = "scrap_record";
        internal const string DisposalName = "scrap_disposal";
        internal const string RecordTitle = "不合格品记录单";
        internal const string DisposalTitle = "不合格品处理单";
        internal const string RecordSt = "45";
        internal const string DisposalSt = "46";
        // 手工录入的记录单来源写「库存」：为空时 U8 新增报「使用 Null 无效」；U8 按它把入库仓库置成与 cOutWhCode 相同。
        internal const string ManualSource = "库存";

        internal static readonly string[] HeadNames = new string[]
        {
            "ddate", "coutwhcode", "cdepcode", "cpersoncode", "ccuscode", "cvencode", "cordcode", "cmemo"
        };

        static readonly string[] SharedBody = new string[]
        {
            "cinvcode", "iquantity", "cassunit", "cbatch", "iunitcost", "iprice", "cbvencode", "dmadedate", "dvdate", "cbmemo"
        };

        // 处理日期、处理地点、处理方式：U8 档案里没有对应枚举，都是自由录入的文本。
        internal static readonly string[] DealNames = new string[] { "ddealdate", "cdealplace", "cdealmode" };

        internal static bool Is(string st)
        {
            return st == RecordSt || st == DisposalSt;
        }

        internal static VoucherKind[] AllKinds()
        {
            return new VoucherKind[] { Kind(RecordName, RecordTitle, RecordSt), Kind(DisposalName, DisposalTitle, DisposalSt) };
        }

        static VoucherKind Kind(string name, string title, string st)
        {
            VoucherKind kind = Kinds.Blank(name, title, "st", "ST");
            Kinds.Fill(kind, "ScrapVouch", "Id", "cSpCode", "ScrapVouchs", "ID");
            Kinds.Mark(kind, "cVerifyPerson", "dVerifyDate");
            kind.StType = st;
            kind.LineIdColumn = "AutoId";
            kind.Creatable = true;
            kind.Deletable = true;
            kind.Updatable = true;
            kind.Verifiable = true;
            return kind;
        }

        internal static bool BodyField(string st, string low)
        {
            return Array.IndexOf(SharedBody, low) >= 0 || (st == DisposalSt && Array.IndexOf(DealNames, low) >= 0);
        }

        internal static IEnumerable<string> MetaNames()
        {
            List<string> all = new List<string>(HeadNames);
            all.AddRange(SharedBody);
            all.AddRange(DealNames);
            return all;
        }

        // 记录单审核后、提交前：U8 应已生成未审核的其他出库单。
        internal static void RequireMade(List<StockMade> docs)
        {
            if (docs.Count == 0 || docs.Exists(delegate(StockMade made) { return made.Verified; }))
            {
                throw new BridgeException(409, "u8_rejected", "审核后没有读到本单生成的未审核其他出库单");
            }
        }

        internal static void RequireWh(string st, string wh)
        {
            if (Is(st) && wh.Length == 0)
            {
                throw new BridgeException(400, "bad_request", "必须指定仓库 coutwhcode");
            }
        }
    }
}
