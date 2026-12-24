using System.Collections.Generic;

namespace U8Co
{
    // 交给 U8ApVoucher.Voucher_Proc.AP_ZD 的单条制单目标（对应 U8ApVoucher.clsZD）。
    internal sealed class ZdItem
    {
        public string Flag = "AR";
        public string ProcStyle = "";
        public string CancelNo = "";
        public string VouchId = "";
        public string ProcSign = "";
        public string Group = "1";
        public string Sign = "";
        public string Date = "";
        public string DwCode = "";
        public bool IncludeEp;
    }

    // 调用 ArapZdEngine.Generate 的输入：无界面 U8 引擎制单的参数集合。
    internal sealed class ZdRequest
    {
        public string Flag = "AR";
        public int Year;
        public string Date = "";
        public string Sign = "";
        // 没给 Sign 时的首选类别（GlSign.Resolve）。
        public string DefaultSign = ArapVoucherRule.Transfer;
        public string DefaultOutSign = "AR";
        public string Digest = "";
        public int FixedNo;
        public string DocKind = "";
        public bool CashByColumn;
        public CashItemMap CashItems = new CashItemMap();
        public Dictionary<int, string> LineDigests = new Dictionary<int, string>();
        public List<ZdItem> Items = new List<ZdItem>();
    }

    // 从 $vp.Pubzz.WbTableName 读出并规范化后的一行凭证分录（1-based Entry）。
    internal sealed class ZdLineInfo
    {
        public int Entry;
        public int RawInId;
        public string MergeNo = "";
        public string OutSign = "";
        public string OutBillSign = "";
        public string OutId = "";
        public string OutDate = "";
        public string Operator = "";
        public string AccountName = "";
        public string Control = "";
        public bool Controlled;
        public bool CashBank;
        public bool CashItem;
        public GlLine Line = new GlLine();
    }

    // TmpZD1 经 TmpZD2（cmergeno → t_inid → 最终 Entry）映射后的一行来源记录，供回写 ino_id 与单据头使用。
    internal sealed class ZdBackRow
    {
        public string TableName = "";
        public string BillNoId = "";
        public string ProcStyle = "";
        public string CancelNo = "";
        public string OutBillSign = "";
        public string OutId = "";
        public string Code = "";
        public string Control = "";
        public int Link;
        public int Entry;
    }

    // ArapZdEngine.Generate 的完整输出（所有 temp 表与 LockVouch 已在返回前清理）。
    internal sealed class ZdOutput
    {
        public string PzId = "";
        public string OutSign = "";
        public string Sign = "";
        public int Seq;
        public string Date = "";
        public int Attachments;
        public List<ZdLineInfo> Lines = new List<ZdLineInfo>();
        public List<ZdBackRow> BackRows = new List<ZdBackRow>();
        public VoucherPlan Plan = new VoucherPlan();
    }
}
