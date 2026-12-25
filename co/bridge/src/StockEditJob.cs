using System.Collections.Generic;

namespace U8Co
{
    // 库存单据修改的请求、整单和逐行操作的数据。
    internal static partial class StockEdit
    {
        sealed class EditOp
        {
            public string Op;
            public Dictionary<string, object> Fields;
            public object Target;
            // 本行的 positions 和它的字段路径（StockPosReq）。
            public StockPosRec[] Bins;
            public string BinsAt;
        }

        sealed class EditJob
        {
            public object Conn;
            public StockProject Project;
            public VoucherKind Kind;
            public int Id;
            public object DomH;
            public object DomB;
            public Dictionary<string, object> Head;
            public object[] Lines;
            public bool Eight;
            public bool Red;
            public string Today;
            public string OldWh;
            public string Wh;
            public HashSet<int> Bins;
            public List<StockPosChange> PosChanges;
            public List<StockPosAdd> PosAdds;
            public StockPosPlan Positions;
            public StockPosEdit PosEdit;
            public StockLotEdit Lots;
        }

        sealed class OpRun
        {
            public StockPosEdit PosEdit;
            public StockLotEdit Lots;
            public object Conn;
            public StockProject Project;
            public VoucherKind Kind;
            public int Id;
            public object Dom;
            public bool Eight;
            public bool Red;
            public string Today;
            public object Seed;
            // 当前操作的字段前缀 lines.<i>（EachOp）。
            public string At;
            public bool Generated;
            public int Next;
            public List<string> Schema;
            // 当前行改写之前的数量、件数和换算率（StockUnits.Before）；新增行为 null。
            public Dictionary<string, string> Before;
            public string TvCode;
            // 表头仓库编码（StockEdit 在入出库单据修改时填入用于货位核对；StockMiscEdit 在盘点单修改时填入用于补账面数量）。
            public string Wh;
            public bool WhPosChecked;
            public bool WhPos;
            public HashSet<int> Bins;
            public List<StockPosChange> PosChanges;
            public List<StockPosAdd> PosAdds;
        }
    }
}
