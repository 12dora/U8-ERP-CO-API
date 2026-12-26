using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    internal sealed class WorkItem
    {
        public const string LoginKind = "login";
        public const string SaleKind = "sale";
        public const string DispatchKind = "dispatch";
        public const int HttpWaitMs = 75000;
        // 写路由（WriteGate.IsWrite）开始执行时至少要剩这么多时间（按 DeadlineUtcTicks 算）。不够就不开始，
        // 按排队超时返回 503 busy_timeout（没有执行，可以重试），免得 HTTP 等待先到、返回 504 outcome_unknown 而 U8 照样写进去。
        // 也就是写入最多排队 HttpWaitMs − MinWriteStartMs = 45 秒。
        public const int MinWriteStartMs = 30000;
        public const int Queued = 0;
        public const int Running = 1;
        public const int Abandoned = 2;
        public const int Finished = 3;

        public BridgeConfig Config;
        public string Kind;
        public string Acc;
        public string Year;
        public string Operator;
        public string Password;
        public string Date;
        public bool HasId;
        public int Id;
        public string Action;
        public string ClientIp;
        // 审计行的 auth、skew、client；组合写入的内部步骤不带。
        public AuditSigned Signed;
        public string Path;
        public DateTime Started;
        public ManualResetEvent Done;
        public ApiResult Result;
        public int Phase;
        // 排队截止时刻，也是 HTTP 线程等结果的截止时刻。入队前已设（更早）的保留，否则入队时设为 HttpWaitMs 之后。
        public long DeadlineUtcTicks;
        public string TranBefore;
        public string TranAfter;
        public string Route;
        public VoucherKind Type;
        public string Opinion;
        public Dictionary<string, object> Head;
        public object[] Lines;
        // 库存单据新增、生单、修改明细行上的序列号（StockSnReq.Take 从行里取走），没有为 null。
        public StockSnPlan Serials;
        // 库存单据明细行上的多货位（StockPosReq.Take 从行里取走），没有为 null。
        public StockPosPlan Positions;
        public string Detail;
        // null 表示整单关闭或打开；检验单合并检验生单时是来源报检单表体行（QmMergeReq）。生单成功前 Id 是来源单据，Source 是来源类型。
        public int[] LineIds;
        public VoucherKind Source;
        // 多来源生单（GenSources，请求体 sources）；单张的 id + lines 时为 null。
        public GenSource[] GenSources;
        // 销售出库生单：接收最终单号的表头扩展自定义项（请求体 code_to_head，StockGenSaleCode）；没给为 null。
        public string[] CodeToHead;
        // 销售出库按行生单：可出数量放宽到 U8 的超发上限（请求体 allow_over_dispatch）。
        public bool AllowOverDispatch;
        // 入队时算好的单据锁键。取到任务的线程持有它们，跑完在 finally 里放掉。
        public string[] LockKeys;
        public bool KeysHeld;
        // 入队时算好的固定线程序号（OperatorPin.Index）：写线程池里只有这条线程取它；None 表示任一线程可取。
        public int Pin = OperatorPin.None;
        // 只给读线程：登录缓存里的连接串和姓名。跑完清掉，不进审计和响应。
        public AuthEntry Auth;
        // 解析后的请求体（不含 password_enc）。总账、档案、列表的领域类从这里读路由字段。
        public Dictionary<string, object> Body;
        // 路由指定的登录子系统；空表示按单据类型（WorkRun.SubOf）。
        public string SubId;
        // 幂等键（只在新建类路由上、调用方带了 idempotency_key 时非空），见 IdemReq / IdemFlow。
        public IdemAsk Idem;
        // 写预演（DryRunReq）：请求体 dry_run=true；DryRunMode 是登录前按 DryRunModes 查到的 rollback / validate，预演结束时改成实际停下的模式。
        public bool DryRun;
        public string DryRunMode;
        // 预演组合的新增步骤没有占用 U8 单号（ArapPreviewCode 核对过单号记录和存下的单号）；为 false 时新增、生单按可能跳号提醒。
        public bool NumberKept;
        // 请求体的 caller（调用方，进审计；不带为空）。
        public string Caller;
        // 请求体的 caller_trust（API 已验签的信任项 name）：入队后只读例外 callers 规则按它再判一次；不带为 null。
        public string Trust;
        // 写入策略：登录前的分类结果（WriteClass；读路由为 null）和判定（allow 或拒绝的错误码；未配置策略为空）。
        public WriteRequestInfo WriteInfo;
        public string Policy;
        // 只读例外命中的种类（operator / caller，ReadOnlyGate）；没命中为空。
        public string ReadOnlyMatch;
        // 只记录时缺的功能权限组（WritePermGate），写进审计行的 perm_missing。
        public string[] PermMissing;
        // 本任务的 HTTP 等待（毫秒），也是排队截止的起算长度。缺省 HttpWaitMs（75 秒，始终小于 API 最低 80 秒超时）；
        // 存货核算的长任务（ia/post、ia/period_end、含存货核算的 periods/close）登录前改成 iaCommandSeconds + 60 秒（IaReq.LongWait）。
        // 普通大单不拉长 WaitMs，只通过 ExtraStartMs 提高起跑余量。看门狗只在脚本执行期间放宽（IaRun.RunScripts）。
        public int WaitMs = HttpWaitMs;
        // 大单（>200 行）写入开始执行前额外要求的剩余时间（毫秒，由 LineCap.ScaleStart 设置，上限见 LineCap.MaxExtraStartMs）。
        public int ExtraStartMs;
        // 存货核算脚本的请求级截止时刻（UTC ticks）：长任务开始执行时设为当时 + iaCommandSeconds（IaReq.Arm），0 表示没设。
        public long IaDeadlineTicks;
        // 本请求已执行的存货核算脚本总时长（ticks）。回滚前看门狗按它再放宽（IaRun.BeforeRollback）。
        public long IaWorkTicks;
        // 本请求在事务里开始执行过存货核算脚本（IaRun.RunScripts）。只有这时才按事务层数判断结果未知（IaRun.AfterRollback）。
        public bool IaStarted;
        // 组合写入（/u8co/v1/transactions）：计划与各步审计摘要（steps），非组合请求为 null。
        public ComposePlan Compose;
        public List<object> ComposeAuditSteps;

        // 写路由剩下的时间已不够开始执行（见 MinWriteStartMs）。读路由总是 false。
        public static bool TooLateToWrite(WorkItem item, long nowTicks)
        {
            return WriteGate.IsWrite(item) && item.DeadlineUtcTicks - nowTicks < MinStartMs(item) * TimeSpan.TicksPerMillisecond;
        }

        // 开始执行至少要剩的时间：MinWriteStartMs 加上长任务多出的等待和大单额外起跑余量（ExtraStartMs）。
        // 大单不拉长 WaitMs（维持 75 秒），排队过久时拒绝起跑返回 503 busy_timeout，避免 504 outcome_unknown。
        internal static long MinStartMs(WorkItem item)
        {
            return MinWriteStartMs + Math.Max(0L, (long)item.WaitMs - HttpWaitMs) + Math.Max(0L, (long)item.ExtraStartMs);
        }
    }
}
