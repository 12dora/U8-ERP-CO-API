using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 库存单据修改时原位换存货（改已有行 cInvCode）的唯一校验属主（StockEdit / StockMiscEdit 共用）。
    // 只对组件实测通过的 6 种单据（08 其他入库、09 其他出库、12 调拨、62 调拨申请、11 无来源材料出库、01 无来源采购入库）开放；
    // 13 组装、14 拆卸、15 形态转换、19 货位调整、32 销售出库等仍 400 拒绝。
    // 换入的新存货统一核对：存在、未停用、非劳务费用、非序列号、批次/保质期规则（01 另查外购、免检与红字禁保质期）；
    // 换存货时清掉旧的批次、日期、保质期与辅计量列。
    internal static class StockInvSwap
    {
        const string InvSql = "select cInvCode, convert(varchar(10), dEDate, 23) as ended,"
            + " convert(varchar(5), isnull(bService,0)) as service,"
            + " convert(varchar(5), isnull(bInvBatch,0)) as batch,"
            + " convert(varchar(5), isnull(bInvQuality,0)) as quality,"
            + " convert(varchar(5), isnull(bSerial,0)) as serial,"
            + " convert(varchar(5), isnull(bPurchase,0)) as purchase,"
            + " convert(varchar(5), isnull(bPropertyCheck,0)) as propcheck"
            + " from Inventory where cInvCode=?";

        static readonly string[] InvDropCells = new string[]
        {
            "cBatch", "dMadeDate", "dVDate", "dDisDate", "iMassDate", "cMassUnit",
            "cExpirationdate", "dExpirationdate", "iExpiratDateCalcu",
            "cAssUnit", "iInvExchRate"
        };

        internal static bool AllowsSwap(VoucherKind kind)
        {
            string st = kind == null ? "" : kind.StType;
            return st == "08" || st == "09" || st == "12" || st == "62" || st == "11" || st == "01";
        }

        internal static void RefuseOrCheck(object conn, VoucherKind kind, string today,
            Dictionary<string, object> fields, bool redPur)
        {
            if (!AllowsSwap(kind))
            {
                throw new BridgeException(400, "bad_request", "不能修改存货编码，请删除该行后新增");
            }
            string next = CoRows.Col(fields, "cinvcode");
            Dictionary<string, object> row = Rows.One(conn, InvSql, new object[] { next });
            if (row == null)
            {
                throw BridgeException.BadField("lines.cinvcode", "存货不存在：" + next);
            }
            CheckBase(row, next, today);
            CheckKindRules(row, kind.StType, next, fields, redPur);
            CheckLotRules(row, kind.StType, next, fields);
        }

        // 换存货时清掉旧行的批号、生产/失效/保质期、辅计量与件数列，避免非批次存货残留旧批号和日期。
        internal static void ClearInvCells(object dom, object row, List<string> schema, string numCol)
        {
            for (int i = 0; i < InvDropCells.Length; i++)
            {
                ClearIfPresent(dom, row, schema, InvDropCells[i]);
            }
            if (numCol != null && numCol.Length > 0)
            {
                ClearIfPresent(dom, row, schema, numCol);
            }
        }

        static void ClearIfPresent(object dom, object row, List<string> schema, string name)
        {
            for (int i = 0; schema != null && i < schema.Count; i++)
            {
                if (string.Equals(schema[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    StockDom.SetCell(dom, row, schema[i], null, schema);
                    return;
                }
            }
        }

        static void CheckBase(Dictionary<string, object> row, string inv, string today)
        {
            string ended = CoRows.Col(row, "ended");
            string day = today != null && today.Length > 0
                ? today : DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (ended.Length > 0 && string.CompareOrdinal(ended, day) <= 0)
            {
                throw BridgeException.BadField("lines.cinvcode", "存货 " + inv + " 已停用");
            }
            if (CoRows.FlagOf(row, "service"))
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + inv + " 是劳务费用存货，不能用于库存单据");
            }
            if (CoRows.FlagOf(row, "serial"))
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + inv + " 启用序列号管理，修改不支持换入序列号存货");
            }
        }

        static void CheckPurInRules(Dictionary<string, object> row, string inv, bool redPur)
        {
            if (CoRows.FlagOf(row, "propcheck"))
            {
                throw new BridgeException(409, "state_mismatch", "该存货需来料检验，不能直接入库");
            }
            if (!CoRows.FlagOf(row, "purchase"))
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + inv + " 不是外购属性");
            }
            if (redPur && CoRows.FlagOf(row, "quality"))
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + inv + " 启用保质期管理，桥暂不支持红字采购入库");
            }
        }

        static bool NoQualityKind(string st)
        {
            return st == "11" || st == "12" || st == "62";
        }

        static void CheckKindRules(Dictionary<string, object> row, string st, string inv,
            Dictionary<string, object> fields, bool redPur)
        {
            if (st == "01")
            {
                CheckPurInRules(row, inv, redPur);
                return;
            }
            if (CoRows.FlagOf(row, "quality") && NoQualityKind(st))
            {
                string msg = st == "11"
                    ? "存货 " + inv + " 启用保质期管理，本期不支持无来源材料出库"
                    : "存货 " + inv + " 启用保质期管理，修改不支持换入保质期存货";
                throw new BridgeException(409, "state_mismatch", msg);
            }
        }

        static bool NeedShelfDates(string st)
        {
            return st == "01" || st == "08" || st == "09";
        }

        // 批次与保质期必填规则的唯一属主（原位换存货、无来源采购入库新增、有来源采购入库修改新增行共用）。
        internal static void CheckBatch(string inv, bool batch, bool quality, string lot)
        {
            bool needLot = batch || quality;
            string b = lot == null ? "" : lot;
            if (needLot && b.Length == 0)
            {
                throw BridgeException.BadField("lines.cbatch", "存货 " + inv + " 启用批次或保质期管理，必须填批号 cbatch");
            }
            if (!needLot && b.Length > 0)
            {
                throw BridgeException.BadField("lines.cbatch", "存货 " + inv + " 未启用批次管理，不能填批号");
            }
        }

        internal static void CheckLot(string inv, bool batch, bool quality,
            Dictionary<string, object> fields, bool needDates)
        {
            CheckBatch(inv, batch, quality, CoRows.Col(fields, "cbatch"));
            bool missDate = CoRows.Col(fields, "dmadedate").Length == 0 || CoRows.Col(fields, "dvdate").Length == 0;
            if (quality && needDates && missDate)
            {
                throw BridgeException.BadField("lines.dmadedate",
                    "存货 " + inv + " 启用保质期管理，必须填生产日期 dmadedate 和失效日期 dvdate");
            }
        }

        static void CheckLotRules(Dictionary<string, object> row, string st, string inv, Dictionary<string, object> fields)
        {
            CheckLot(inv, CoRows.FlagOf(row, "batch"), CoRows.FlagOf(row, "quality"), fields, NeedShelfDates(st));
        }
    }
}
