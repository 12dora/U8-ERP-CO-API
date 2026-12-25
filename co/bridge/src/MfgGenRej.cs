using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 产成品入库参照产品不良品处理单（QM06）：处理流程为「降级 / 让步接收 / 升级」（IDISPOSEFLOW=2）的不良品按
    // 处理后存货（CDIMINVCODE）、处理后数量（FDIMQUANTITY）入库，走和产品检验单来源相同的 VoucherCO.Insert("10")。
    // 表体 iRejectIds / cRejectCode 挂不良品处理单，iCheckIdBaks / cCheckCode 挂它的检验单，iMPoIds 是生产订单行 MoDId。
    // 不良品处理单没有累计入库数量列，已入库数量按 rdrecords10.iRejectIds 汇总；U8 入库后把 QMREJECTVOUCHERS.BFLAG 置 1。
    internal static partial class MfgGen
    {
        // 一行的来源是不良品处理单表头 + 表体，加上生产订单行。
        static void LoadReject(MfgJob job, GenSource source)
        {
            object conn = job.Ctx.Conn;
            Dictionary<string, object> rej = RejSrc.Head(conn, RejSrc.Product, source.Id);
            RequireMoSource(rej);
            Dictionary<string, object> detail = Rows.One(conn, DetailSql, new object[] { CoRows.AsId(CoRows.Col(rej, "MoDId")) });
            if (detail == null)
            {
                throw new BridgeException(409, "state_mismatch", "不良品处理单对应的生产订单不存在");
            }
            RequireReleased(CoRows.Col(detail, "Status"));
            for (int i = 0; i < source.Lines.Length; i++)
            {
                try
                {
                    job.Lines.Add(RejectLine(conn, rej, detail, source.Id, source.Lines[i]));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        static MfgLine RejectLine(object conn, Dictionary<string, object> rej, Dictionary<string, object> detail, int rejectId, object raw)
        {
            Dictionary<string, object> line = MfgReq.LineOf(raw, true);
            int id = MfgReq.LineId(line);
            decimal qty = MfgReq.LineQty(line);
            Dictionary<string, object> src = RejSrc.Line(conn, rej, rejectId, id);
            RejSrc.CheckQty(conn, RejSrc.Product, src, id, qty);
            QmMergeIn.Overlay(src, detail);
            MfgLine item = NewLine(line, id, qty, src);
            if (item.Batch.Length == 0)
            {
                item.Batch = CoRows.Col(src, "DimBatch");
            }
            return item;
        }

        static void RequireMoSource(Dictionary<string, object> rej)
        {
            if (CoRows.Col(rej, "CSOURCE") != "生产订单" || CoRows.AsId(CoRows.Col(rej, "MoDId")) <= 0)
            {
                throw new BridgeException(409, "state_mismatch", "不良品处理单来源不是生产订单");
            }
        }

        // 产成品行参照不良品处理单：照 U8 自己生成的行写 iRejectIds（表体 AUTOID）、cRejectCode、检验单号和检验人。
        static void RejLine(MfgLine line, object dom, object row, List<string> schema)
        {
            Put(dom, row, schema, "cinvcode", CoRows.Col(line.Src, "InvCode"));
            Put(dom, row, schema, "inquantity", CoRows.Col(line.Src, "BaseQty"));
            Put(dom, row, schema, "impoids", CoRows.Col(line.Src, "MoDId"));
            Put(dom, row, schema, "irejectids", line.Id.ToString(CultureInfo.InvariantCulture));
            Put(dom, row, schema, "crejectcode", CoRows.Col(line.Src, "CREJECTCODE"));
            Copy(dom, row, schema, "icheckidbaks", CoRows.Col(line.Src, "CheckId"));
            Copy(dom, row, schema, "ccheckcode", CoRows.Col(line.Src, "CCHECKCODE"));
            Copy(dom, row, schema, "ccheckpersoncode", CoRows.Col(line.Src, "CCHECKPERSON"));
            Copy(dom, row, schema, "dcheckdate", CoRows.Col(line.Src, "CheckDate"));
        }

        internal static BridgeException Mismatch(string what, decimal before, decimal after)
        {
            return new BridgeException(409, "u8_rejected", what + "（前 " + Dec(before) + "，后 " + Dec(after) + "）");
        }

        internal static string Dec(decimal value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        internal static decimal Num(string text)
        {
            decimal value;
            if (text == null || !StockUnits.Dec(text.Trim(), out value))
            {
                return 0m;
            }
            return value;
        }
    }
}
