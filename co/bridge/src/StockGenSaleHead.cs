using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库参照发货单 / 退货单生单时的表头字段覆盖（ddate、cmemo、cdefine1–16、chdefine1–99），以及单号 ccode、code_to_head（StockGenSaleCode）。
    // 1. 解析阶段即校验白名单、ddate（trim + 库存未结账），以及 cdefine1–16 与 chdefine1–99（SalePins.ForHeadEdit，
    //    按 INFORMATION_SCHEMA 查列类型、长度与数值 / 日期范围，调用 U8 前 400）。
    // 2. 按行新增的单据随表头 DOM 一起保存；MakeOutVouch 生成的无货位出库单在同一事务里经请求连接构造 DOM
    //    （StockDomLoad.Load）、Update("32") 写表头。随后回读 ddate / cmemo，并由 SalePins.Settle 补写（chdefineN 及模板缺列）与按列类型回读全部 cdefineN / chdefineN。
    internal static partial class StockGen
    {
        const string OutDateNowSql = "select convert(varchar(10), dDate, 120) from rdrecord32 where ID=?";
        const string OutMemoNowSql = "select isnull(convert(nvarchar(4000), cMemo), '') from rdrecord32 where ID=?";

        sealed class OutHeadAsk
        {
            public Dictionary<string, string> Dom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, object> PinFields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            public string Date;
            // 指定的单号（ccode，没给为 null）；接收最终单号的 chdefineN 和它们的列目录（code_to_head）。
            public CodeKeepAsk Keep;
            public string[] CodeTo = new string[0];
            public Dictionary<string, SaleCol> CodeCols;

            public bool Any
            {
                get { return Dom.Count > 0 || PinFields.Count > 0 || Keep != null || CodeTo.Length > 0; }
            }
        }

        // 校验表头白名单（ddate、cmemo、cdefine1–16、chdefine1–99）；日期 trim 后检查 yyyy-MM-dd 与库存未结账；
        // cdefine1–16 与 chdefine1–99 在调 U8 之前走 SalePins 按 INFORMATION_SCHEMA 校验（不合法直接 400）。
        static OutHeadAsk ParseOutHead(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head)
        {
            OutHeadAsk ask = new OutHeadAsk();
            TakeOutCode(ctx, kind, ask, ref head);
            if (head == null || head.Count == 0)
            {
                return ask;
            }
            Dictionary<string, object> copy = new Dictionary<string, object>(head);
            ask.PinFields = SaleEditMore.SplitExtra(kind, copy, null);
            foreach (KeyValuePair<string, object> kv in copy)
            {
                TakeOutHeadField(ctx, ask, kv.Key, kv.Value);
            }
            if (ask.PinFields.Count > 0)
            {
                SalePins pre = SalePins.ForHeadEdit(ctx.Conn, kind.Name, 0, ask.PinFields, true);
                CopyBasePinsToDom(ask, pre);
            }
            return ask;
        }

        static void CopyBasePinsToDom(OutHeadAsk ask, SalePins pre)
        {
            if (pre == null)
            {
                return;
            }
            for (int i = 0; i < pre.Items.Count; i++)
            {
                if (!pre.Items[i].Extra)
                {
                    ask.Dom[pre.Items[i].Field] = pre.Items[i].Value;
                }
            }
        }

        static void TakeOutHeadField(WorkContext ctx, OutHeadAsk ask, string key, object value)
        {
            string low = key == null ? "" : key.Trim().ToLowerInvariant();
            if (!OutHeadAllowed(low))
            {
                throw BridgeException.BadField(FieldPath.Join("head", key), "不能设置字段 " + key)
                    .WithHint(FieldPath.WritableHint);
            }
            if (ask.Dom.ContainsKey(low) || ask.PinFields.ContainsKey(low))
            {
                throw BridgeException.BadField(FieldPath.Join("head", key), "字段重复 " + key);
            }
            if (value == null || value is DBNull)
            {
                throw BridgeException.BadField(FieldPath.Join("head", key), "字段 " + key + " 不能为 null");
            }
            string text = OutHeadCell(key, value);
            if (ArapReq.Span(low, "cdefine", 1, 16))
            {
                ask.PinFields[low] = value;
                return;
            }
            if (low == "ddate")
            {
                text = text.Trim();
                CheckOutHeadDate(ctx, text);
                ask.Date = text;
            }
            ask.Dom[low] = text;
        }

        // meta：ccode 只在参照发货单（蓝字）时收。
        internal static bool MetaSaleOutHead(string low, bool red)
        {
            string key = low == null ? "" : low.Trim().ToLowerInvariant();
            return OutHeadAllowed(key) || (!red && CodeKeep.Is(Kinds.Find(SalePins.SaleOut), key)) || SalePins.HeadEditExtra("sale_out", key);
        }

        internal static bool OutHeadAllowed(string low)
        {
            return low == "ddate" || low == "cmemo" || ArapReq.Span(low, "cdefine", 1, 16);
        }

        static string OutHeadCell(string key, object value)
        {
            string s = value as string;
            if (s != null)
            {
                return s;
            }
            if (value is bool || !(value is IConvertible))
            {
                throw BridgeException.BadField(FieldPath.Join("head", key), "字段 " + key + " 只能是字符串或数字");
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static void CheckOutHeadDate(WorkContext ctx, string text)
        {
            DateTime day;
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw BridgeException.BadField("head.ddate", "ddate 必须是 yyyy-MM-dd");
            }
            RequireOutMonth(ctx, text);
        }

        static void RequireOutMonth(WorkContext ctx, string text)
        {
            if (StockPosClearSql.Closed(ctx.Conn, ctx.Item.Acc, text))
            {
                throw new BridgeException(409, StockPosClear.PeriodCode, "出库日期所在月份库存已结账");
            }
        }

        // MakeOutVouch 生成之后，在同一事务里对每张销售出库单写表头字段（DOM Update + 回读）和核对字段（cdefine1–16 / chdefine1–99 走 SalePins）。
        static void ApplyOutHeadIn(OutPart job, object co)
        {
            if (job.Head == null || !job.Head.Any)
            {
                return;
            }
            RefuseManyCodes(job.Head.Keep, job.Made.Count);
            bool updated = false;
            for (int i = 0; i < job.Made.Count; i++)
            {
                updated = ApplyOutHeadOne(job, job.Made[i], co) || updated;
            }
            if (updated)
            {
                StockCall.AfterCheck(job.Ctx, delegate(object conn) { CheckLines(job, conn); }, OutLabel(job));
            }
        }

        // Insert 保存的新单：表头字段已随 DOM 写入，这里核对，并补写 DOM 上没有的请求自定义项和 code_to_head。来源单据的扩展自定义项只随 DOM 写：账套的关联定义（voucherextendinfo）没有该列时不带（MakeOutVouch 也不带）。
        static void SettleNewHead(OutPart job, int id, object domH)
        {
            object conn = job.Ctx.Conn;
            RequireOutHeadFixed(conn, job.Ctx.Item, id, job.Head);
            if (job.Head.PinFields.Count > 0)
            {
                List<string> schema = DomRows.Schema(domH);
                SalePins pins = SalePins.ForHeadEdit(conn, job.Kind.Name, id, job.Head.PinFields, true);
                if (pins != null)
                {
                    pins.MarkDom(delegate(string name) { return MatchCol(schema, name) != null; }, null);
                    SalePins.Settle(conn, job.Ctx.Item, pins, id, null);
                }
            }
            WriteCodeTo(job, id);
        }

        // 一张出库单：表头 DOM 字段和单号同一次 Update，再写核对字段，最后写 code_to_head（单号已定）。返回是否调用了 Update。
        static bool ApplyOutHeadOne(OutPart job, int id, object co)
        {
            object conn = job.Ctx.Conn;
            SalePins pins = job.Head.PinFields.Count > 0
                ? SalePins.ForHeadEdit(conn, job.Kind.Name, id, job.Head.PinFields, true)
                : null;
            if (job.Head.Keep != null)
            {
                job.Head.Keep.Id = id;
                CodeKeep.Peek(conn, job.Head.Keep);
            }
            bool update = job.Head.Dom.Count > 0 || CodeKeep.Active(job.Head.Keep);
            if (update)
            {
                UpdateOutHeadOne(job, id, co, pins);
            }
            else if (pins != null)
            {
                pins.MarkDom(null, null);
            }
            if (pins != null)
            {
                SalePins.Settle(conn, job.Ctx.Item, pins, id, null);
            }
            WriteCodeTo(job, id);
            return update;
        }

        static void UpdateOutHeadOne(OutPart job, int id, object co, SalePins pins)
        {
            if (StockPosGuard.BinnedLines(job.Ctx.Conn, job.Kind, id).Count > 0)
            {
                throw new BridgeException(409, "state_mismatch", "生成的销售出库单已有货位记录，生单暂不支持同时覆盖表头字段");
            }
            CodeKeepAsk keep = job.Head.Keep;
            CodeKeep.Gate(job.Ctx.Conn, keep);
            StockLoaded loaded = new StockLoaded();
            object msg = Rows.NewDom();
            try
            {
                StockDomLoad.Load(job.Ctx.Conn, job.Kind, id, loaded);
                if (loaded.Pos == null)
                {
                    loaded.Pos = Rows.NewDom();
                }
                WriteOutHeadDom(loaded, job.Head.Dom, pins);
                CodeKeep.ApplyDom(keep, loaded.Head, loaded.Body);
                int[] refs;
                object[] args = StockCall.UpdateArgs(job.Kind,
                    StockCall.Forms(loaded.Head, loaded.Body, loaded.Pos, job.Ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Update", args, refs, null);
                at.Before = CodeKeep.Before(keep, at.Before);
                at.After = CodeKeep.After(job.Ctx.Item, keep, at.After);
                StockCall.RunIn(job.Ctx, co, at);
                RequireOutHeadFixed(job.Ctx.Conn, job.Ctx.Item, id, job.Head);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(loaded.Pos);
                ComUtil.Final(loaded.Body);
                ComUtil.Final(loaded.Head);
            }
        }

        static void WriteOutHeadDom(StockLoaded loaded, Dictionary<string, string> fields, SalePins pins)
        {
            List<object> heads = DomRows.RowsOf(loaded.Head);
            List<object> rows = DomRows.RowsOf(loaded.Body);
            try
            {
                if (heads.Count == 0)
                {
                    throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单没有表头");
                }
                List<string> hSchema = DomRows.Schema(loaded.Head);
                if (pins != null)
                {
                    pins.MarkDom(delegate(string name) { return MatchCol(hSchema, name) != null; }, null);
                }
                StockDom.SetCell(loaded.Head, heads[0], "editprop", "M", hSchema);
                foreach (KeyValuePair<string, string> kv in fields)
                {
                    string col = MatchCol(hSchema, kv.Key);
                    if (col == null)
                    {
                        if (pins != null && SalePins.OffDom(pins.Kind, kv.Key.ToLowerInvariant(), true, false))
                        {
                            continue;
                        }
                        throw BridgeException.BadField(FieldPath.Join("head", kv.Key), "未知字段 " + kv.Key);
                    }
                    StockDom.SetCell(loaded.Head, heads[0], col, kv.Value, hSchema);
                }
                List<string> bSchema = DomRows.Schema(loaded.Body);
                for (int i = 0; i < rows.Count; i++)
                {
                    StockDom.SetCell(loaded.Body, rows[i], "editprop", "", bSchema);
                }
            }
            finally
            {
                ReleaseAll(heads);
                ReleaseAll(rows);
            }
        }

        static string MatchCol(List<string> schema, string key)
        {
            for (int i = 0; schema != null && i < schema.Count; i++)
            {
                if (string.Equals(schema[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return schema[i];
                }
            }
            return null;
        }

        // 回读固定表头字段（ddate、cmemo）；cdefine1–16 与 chdefine1–99 由 SalePins.Settle 按列类型回读。
        static void RequireOutHeadFixed(object conn, WorkItem item, int id, OutHeadAsk ask)
        {
            string wantDate;
            if (ask.Dom.TryGetValue("ddate", out wantDate))
            {
                string gotDate = Values.Text(Rows.Scalar(conn, OutDateNowSql, new object[] { id })).Trim();
                if (gotDate != wantDate)
                {
                    CoRows.Note(item, "回写核对 销售出库单日期 " + wantDate + " 实际 " + gotDate);
                    throw new BridgeException(409, "u8_rejected", "U8 保存的销售出库单日期与请求不一致");
                }
            }
            string wantMemo;
            if (ask.Dom.TryGetValue("cmemo", out wantMemo))
            {
                string got = Values.Text(Rows.Scalar(conn, OutMemoNowSql, new object[] { id })).Trim();
                if (!string.Equals(got, wantMemo.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    CoRows.Note(item, "回写核对 销售出库单 head.cmemo 应为 [" + wantMemo + "] 实际 [" + got + "]");
                    throw new BridgeException(409, "u8_rejected", "U8 保存的销售出库单表头字段 cmemo 与请求不一致");
                }
            }
        }
    }
}
