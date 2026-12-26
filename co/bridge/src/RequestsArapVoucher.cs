using System.Collections.Generic;

namespace U8Co
{
    // arap/voucher（应收 / 应付制单）：带 type、id（与 vouchers/* 一样由公共校验解析，审计里有单据类型和 id），
    // 另收 flag、sign、voucher_date、digest、cash_items、income_accounts、line_digests、with_arap_verify（ArapVoucherReq）。合并制单用 ids = [{type, id}, …] 代替 id：公共校验不要求 id，
    // 顶层 type 照常必填（API 层省略时按 ids 补上）。arap/voucher/delete（取消制单）不带 type、id：flag、pz_id。
    // arap/voucher/redo（凭证重做）不走公共的 type、id 解析（Typeless）：flag、type（只收 sale_invoice）、pz_id、digest、
    // income_accounts、line_digests、expect、repair 由 ArapVoucherRedoReq 校验。三条路由的登录子系统都是 flag。处理在 ArapVoucher、ArapVoucherDrop、
    // ArapVoucherRedo。
    internal static partial class Requests
    {
        internal const string ArapVoucherPath = "/u8co/v1/arap/voucher";
        internal const string ArapVoucherDropPath = "/u8co/v1/arap/voucher/delete";
        internal const string ArapVoucherRedoPath = "/u8co/v1/arap/voucher/redo";

        // 自检用：路由除登录字段外收的字段（RouteSpecs），没有这条路由时为空。
        internal static string[] RouteFields(string path)
        {
            return ExtraKeys(path);
        }

        static bool IsArapVoucher(string path)
        {
            return path == ArapVoucherPath || path == ArapVoucherDropPath || path == ArapVoucherRedoPath;
        }

        // 合并制单（带 ids）：公共校验不解析顶层 id（ApplyId）。
        static bool ArapVoucherMerge(Dictionary<string, object> body, string path)
        {
            return path == ArapVoucherPath && ArapVoucherReq.Merging(body);
        }

        static string ArapVoucherAction(string path)
        {
            if (path == ArapVoucherRedoPath)
            {
                return ArapVoucherRedoReq.Action;
            }
            return path == ArapVoucherDropPath ? ArapVoucherReq.DropAction : ArapVoucherReq.Action;
        }

        static void ApplyArapVoucher(Dictionary<string, object> body, WorkItem item)
        {
            if (item.Path == ArapVoucherRedoPath)
            {
                VoucherRedoAsk redo = ArapVoucherRedoReq.Parse(body);
                ArapVoucherRedoReq.CheckDry(redo, item.DryRun);
                item.SubId = redo.Flag;
                CoRows.Note(item, (redo.Rebuild ? "凭证重建 " : "凭证重做 ") + redo.PzId);
                return;
            }
            if (item.Path == ArapVoucherDropPath)
            {
                VoucherDropAsk drop = ArapVoucherReq.ParseDrop(body);
                item.SubId = drop.Flag;
                CoRows.Note(item, "取消制单 " + drop.PzId);
                return;
            }
            VoucherAsk ask = ArapVoucherReq.Parse(body);
            item.SubId = ask.Flag;
            // 审核登记只在预演的回滚事务里模拟，正式制单不带。
            if (ask.WithVerify && !item.DryRun)
            {
                throw BridgeException.BadField(ArapVoucherPreAudit.Field, "with_arap_verify 仅可与 dry_run 同时使用（预览未审核发票的凭证）");
            }
            if (ask.UseEngine && !item.DryRun)
            {
                throw BridgeException.BadField(ArapVoucherReq.UseEngineField, "use_engine 仅可与 dry_run 同时使用（对照 U8 制单引擎预演分录）");
            }
            if (ask.Merge)
            {
                List<string> ids = new List<string>();
                foreach (int id in ask.Ids)
                {
                    ids.Add(KeyPart(id));
                }
                CoRows.Note(item, "合并制单 " + ask.Kind + " " + string.Join(",", ids.ToArray()));
                return;
            }
            CoRows.Note(item, "制单 " + ask.Kind + " " + KeyPart(ask.Id));
        }
    }
}
