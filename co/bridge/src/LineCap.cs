using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 单据表体行数上限（config.json 的 maxLines，缺省 500，范围 1 到 2000；测试账套实测 500 行库存入库经组件保存正常）。
    // 统一给新增、修改、生单与按行操作使用；不修改总账凭证（2–200）或专门上限（如生产订单 50）。
    internal static class LineCap
    {
        public const string ConfigKey = "maxLines";
        public const int Default = 500;
        public const int Min = 1;
        public const int Max = 2000;
        // 超过 200 行的单据写入只提高起跑余量（ExtraStartMs，每多 1 行 +30ms，上限 MaxExtraStartMs，保证起跑余量
        // 不超过 HttpWaitMs − 5 秒）；HTTP 等待 WaitMs 保持 75 秒不变，始终小于 API 允许的最低 80 秒超时（ApiMinTimeoutMs）。
        // 超过 200 行的单据步骤同样禁止进入组合写入 /transactions（ComposeGuard.CheckWaitMs）。
        public const int ComposeMaxLines = 200;
        const int ScaleBase = 200;
        const int ExtraMsPerLine = 30;
        public const int MinQueueBudgetMs = 5000;
        public const int MaxExtraStartMs = WorkItem.HttpWaitMs - WorkItem.MinWriteStartMs - MinQueueBudgetMs;
        // API U8CO_BRIDGE_TIMEOUT 允许的最小值（80 秒，与 api/u8co_api/config.py _limits_ok / _route_timeout 同步锁定）。
        public const int ApiMinTimeoutMs = 80000;
        static volatile int _maxLines = Default;

        public static int MaxLines
        {
            get { return _maxLines; }
        }

        public static void Load(Dictionary<string, object> map)
        {
            int cap = BridgeConfig.OptionalInt(map, ConfigKey, Default, Min, Max);
            CheckWaitInvariant();
            _maxLines = cap;
        }

        // 启动与 --check-config 复核：桥写等待必须严格小于 API 最低超时，大单起跑余量上限必须保留排队余量。
        internal static void CheckWaitInvariant()
        {
            if (WorkItem.HttpWaitMs >= ApiMinTimeoutMs)
            {
                throw new InvalidOperationException("桥写等待不能达到或超过 API 最低超时（80 秒）");
            }
            if (MaxExtraStartMs < 0 || WorkItem.MinWriteStartMs + MaxExtraStartMs > WorkItem.HttpWaitMs - MinQueueBudgetMs)
            {
                throw new InvalidOperationException("大单起跑余量上限超出桥写等待预算");
            }
        }

        internal static void SetForTest(int value)
        {
            _maxLines = value;
        }

        // 处理批次、多张单据、权限行的读取：取全、不设上限（可能在组件保存之后执行，不能按条数拒绝）。
        public static List<Dictionary<string, object>> QueryAll(object conn, string sql, object[] args)
        {
            return Rows.Query(conn, sql, args, int.MaxValue);
        }

        // 修改后的表体行数（原有 − 删除 + 新增），调用组件之前判：超过 limit 且比原有的多时 400。
        public static void RequireMerged(int merged, int before, int limit)
        {
            if (merged > Math.Max(limit, before))
            {
                throw BridgeException.BadField("lines", "表体须为 1 到 " + limit.ToString(CultureInfo.InvariantCulture) + " 行");
            }
        }

        // 读一张单据的全部明细行（闸门、下限、回退核对等内部用）：不按 maxLines 截断，超过 Max 行 409，不拿不完整的行继续处理。
        public static List<Dictionary<string, object>> QueryLines(object conn, string sql, object[] args)
        {
            return RequireWhole(Rows.Query(conn, sql, args, Max + 1));
        }

        internal static List<Dictionary<string, object>> RequireWhole(List<Dictionary<string, object>> rows)
        {
            if (rows != null && rows.Count > Max)
            {
                throw new BridgeException(409, "state_mismatch",
                    "单据明细超过 " + Max.ToString(CultureInfo.InvariantCulture) + " 行，请在 U8 客户端处理");
            }
            return rows;
        }

        public static int LineCount(WorkItem item)
        {
            if (item == null)
            {
                return 0;
            }
            if (item.Lines != null)
            {
                return item.Lines.Length;
            }
            if (item.GenSources != null)
            {
                return SaleInvSources.LineCount(item.GenSources);
            }
            return item.LineIds != null ? item.LineIds.Length : 0;
        }

        public static void ScaleStart(WorkItem item)
        {
            if (item == null || !WriteGate.IsWrite(item))
            {
                return;
            }
            int count = LineCount(item);
            if (count <= ScaleBase)
            {
                return;
            }
            long raw = (long)(count - ScaleBase) * ExtraMsPerLine;
            int extra = raw > MaxExtraStartMs ? MaxExtraStartMs : (int)raw;
            if (extra > item.ExtraStartMs)
            {
                item.ExtraStartMs = extra;
            }
        }

        public static string Num()
        {
            return _maxLines.ToString(CultureInfo.InvariantCulture);
        }

        public static string BodyRange(int min)
        {
            return "表体须为 " + min.ToString(CultureInfo.InvariantCulture) + " 到 " + Num() + " 行";
        }

        public static string Between(int min)
        {
            return "表体行数必须在 " + min.ToString(CultureInfo.InvariantCulture) + " 到 " + Num() + " 之间";
        }

        public static string LinesRange(int min)
        {
            return "lines 必须是 " + min.ToString(CultureInfo.InvariantCulture) + " 到 " + Num() + " 行";
        }

        public static string LinesMaxMsg()
        {
            return "lines 不能超过 " + Num() + " 行";
        }

        public static string IdsRange(string key)
        {
            return key + " 必须是 1 到 " + Num() + " 个";
        }
    }
}
