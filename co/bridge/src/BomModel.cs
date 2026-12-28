using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 物料清单（bom）写给 U8 的一行子件。新增按实测的缺省（与 U8 界面新增的 BOM 一致），
    // 修改先按库里的现值打底（BomRead.RowOf），再叠调用方这次送来的字段（Apply）。
    // 标志不送 U8 会在 SaveBOM 里报 CheckStructureIntegrity，所以每行都要带全（docs/u8-notes.md「物料清单」）。
    internal sealed class BomRow
    {
        public const string EndDate = "2099-12-31";
        public int Seq;
        public string OpSeq = "0000";
        public string InvCode = "";
        // 子件物料的自由项（BomFree）；修改时取库里的现值，存货和自由项都不能改。
        public string[] Free = BomFree.None();
        public decimal QtyN;
        public decimal QtyD = 1m;
        public decimal Scrap;
        public int Wip = 3;
        public string Wh = "";
        public string Remark = "";
        // 空串：不送，由 U8 取缺省（替代 BOM 的新行是系统最小日期）。
        public string EffBeg = "";
        public string EffEnd = EndDate;
        public int FvFlag = 1;
        public int Offset;
        public decimal PlanRate = 100m;
        public int Byproduct;
        public int AccuCost = 1;
        public int Optional;
        public int Mutex = 2;
        public int ProductType = 1;
        public int CostWip;
        // 替代料、定位符：新增行缺省没有；修改时先取库里现有的（BomSubs.Take），调用方给了才整组替换。
        public List<BomSub> Subs = new List<BomSub>();
        public List<string> Locs = new List<string>();

        // 调用方的字段（BomReq 已校验、键为小写）叠到本行上。行号、存货只在新增行上出现。
        // 清除选配时 Mutex 写成 2（U8 ComponentOption 清除 OptionalFlag 同样强制 MutexRule=2）。
        public void Apply(Dictionary<string, object> fields)
        {
            foreach (KeyValuePair<string, object> kv in fields)
            {
                Set(kv.Key, kv.Value);
            }
            object optional;
            if (fields.TryGetValue("optional", out optional) && (int)optional == 0)
            {
                Mutex = 2;
            }
        }

        void Set(string key, object value)
        {
            if (key == "optional")
            {
                Optional = (int)value;
                return;
            }
            if (key == "mutex_rule")
            {
                Mutex = (int)value;
                return;
            }
            if (BomFree.Owns(key))
            {
                Free = (string[])Free.Clone();
                Free[int.Parse(key.Substring(4), CultureInfo.InvariantCulture) - 1] = (string)value;
                return;
            }
            if (key == BomSubs.SubsKey || key == BomSubs.LocsKey)
            {
                SetList(key, value);
                return;
            }
            SetNamed(key, value);
        }

        // BomSubReq 解析好的整组（空列表即清空）；每行一份副本，Settle 补日期时不改到请求本身。
        void SetList(string key, object value)
        {
            if (key == BomSubs.LocsKey)
            {
                Locs = new List<string>((List<string>)value);
                return;
            }
            Subs = new List<BomSub>();
            foreach (BomSub sub in (List<BomSub>)value)
            {
                BomSub copy = new BomSub();
                copy.Seq = sub.Seq;
                copy.InvCode = sub.InvCode;
                copy.Free = sub.Free;
                copy.Factor = sub.Factor;
                copy.Replace = sub.Replace;
                copy.EffBeg = sub.EffBeg;
                copy.EffEnd = sub.EffEnd;
                Subs.Add(copy);
            }
        }

        void SetNamed(string key, object value)
        {
            switch (key)
            {
                case "sort_seq":
                    Seq = (int)value;
                    return;
                case "inv_code":
                    InvCode = (string)value;
                    return;
                case "op_seq":
                    OpSeq = (string)value;
                    return;
                case "wh_code":
                    Wh = (string)value;
                    return;
                case "remark":
                    Remark = (string)value;
                    return;
                case "wip_type":
                    Wip = (int)value;
                    return;
            }
            SetNumber(key, (decimal)value);
        }

        // 写后回读核对：回读行（BomRead.RowOf）与要写的行逐项相同——桥送给 U8 的每个字段都要对上
        // （DCompScrapFlag 除外：U8 的 _AddBomDetails 不读它），替代料、定位符也要相同。编码去空格、存货和仓库不分大小写。
        // 要写的生效日期为空表示交给 U8 取缺省，不比。
        public bool SameAs(BomRow want)
        {
            return Seq == want.Seq && SameText(want) && QtyN == want.QtyN && QtyD == want.QtyD && Scrap == want.Scrap
                && Wip == want.Wip && SameDates(want) && SameFlags(want) && BomSubs.Same(this, want);
        }

        bool SameDates(BomRow want)
        {
            return (want.EffBeg.Length == 0 || EffBeg == want.EffBeg) && EffEnd == want.EffEnd;
        }

        bool SameText(BomRow want)
        {
            return OpSeq.Trim() == want.OpSeq.Trim()
                && BomFree.Same(InvCode, Free, want.InvCode, want.Free)
                && string.Equals(Wh.Trim(), want.Wh.Trim(), StringComparison.OrdinalIgnoreCase)
                && Remark.Trim() == want.Remark.Trim();
        }

        bool SameFlags(BomRow want)
        {
            return FvFlag == want.FvFlag && Offset == want.Offset && PlanRate == want.PlanRate && Byproduct == want.Byproduct
                && AccuCost == want.AccuCost && Optional == want.Optional && Mutex == want.Mutex
                && ProductType == want.ProductType && CostWip == want.CostWip;
        }

        void SetNumber(string key, decimal value)
        {
            if (key == "base_qty_n")
            {
                QtyN = value;
            }
            else if (key == "base_qty_d")
            {
                QtyD = value;
            }
            else if (key == "comp_scrap")
            {
                Scrap = value;
            }
        }
    }

    // 请求里的一行：op（新增时都是 add；修改是 add / update / delete）、行号（0 表示没给）、已校验的其余字段。
    internal sealed class BomChange
    {
        public string Op = "add";
        public int Seq;
        public Dictionary<string, object> Fields = new Dictionary<string, object>(StringComparer.Ordinal);
    }

    // 一次新增或修改。登录前由 BomReq 填请求部分；登录后由 BomSql / BomEdit 填母件、版本和最终要写的行。
    internal sealed class BomAsk
    {
        public const int Standard = 1;
        public const int Alternate = 2;
        // bom_bom.BomType：1 标准 BOM（按版本号区分），2 替代 BOM（按替代标识区分，没有版本号和版本生效日期）。
        public int Type = Standard;
        public string Ident = "";
        public string IdentDesc = "";
        // 修改时的 bom_bom.BomId。
        public int BomId;
        // 修改：读清单之前取的行版本（BomStamp）。
        public List<string> Stamp = new List<string>();
        public string InvCode = "";
        // 母件物料的自由项。
        public string[] Free = BomFree.None();
        // 0：新增时按该母件的最大版本加版本增量（mom_parameter.VersionIncrement，读不到按 10）。
        public int Version;
        public Dictionary<string, object> Head = new Dictionary<string, object>(StringComparer.Ordinal);
        public List<BomChange> Changes = new List<BomChange>();
        public int PartId;
        // 母件存货是模型（bInvModel）或选项类（bCheckItem）时，子件才允许选配。
        public bool CanOptional;
        // 调用前的数据库时间（style 121）：拿不到调用结果时按它认本次新建的版本。
        public string Since = "";
        public string VersionDesc = "";
        public string EffDate = "";
        public decimal ParentScrap;
        public List<BomRow> Rows = new List<BomRow>();
        // 修改前已有的行号（BomMerge.Merge 填）。
        public HashSet<int> Existing = new HashSet<int>();

        public string VersionText
        {
            get { return Version.ToString(CultureInfo.InvariantCulture); }
        }

        // 报错用：版本号或替代标识。
        public string Name
        {
            get { return Type == Alternate ? Ident : VersionText; }
        }

        public string HeadText(string key)
        {
            object value;
            return Head.TryGetValue(key, out value) ? value as string : null;
        }
    }

    // 物料清单定位信息（预演、审核、弃审、删除共用）：母件物料、清单类型、版本号（标准）或替代标识（替代）。
    internal sealed class BomKey
    {
        public int PartId;
        public int Type;
        public string Code;
    }
}
