namespace U8Co
{
    // 审核时生成其他出入库单的来源单据（登记在 StockMisc.Makers）。
    internal sealed class StockMaker
    {
        internal readonly string St;
        internal readonly string Title;
        // 会生成的单据类型：other_out、other_in。
        internal readonly string[] Types;
        // 生成单表头 cSource、cBusType 的 LIKE 模式（「X%」前缀，「%X%」包含），任一符合即是。
        internal readonly string Source;
        internal readonly string[] BusTypes;

        internal StockMaker(string st, string title, string[] types, string source, params string[] busTypes)
        {
            St = st;
            Title = title;
            Types = types;
            Source = source;
            BusTypes = busTypes;
        }
    }

    // 一张审核生成的其他出入库单。
    internal sealed class StockMade
    {
        internal readonly VoucherKind Kind;
        internal readonly int Id;
        internal readonly bool Verified;

        internal StockMade(VoucherKind kind, int id, bool verified)
        {
            Kind = kind;
            Id = id;
            Verified = verified;
        }
    }
}
