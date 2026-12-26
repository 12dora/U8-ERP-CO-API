using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一条要核对、要授予的权限。
    internal sealed class GrantItem
    {
        public string Right;
        // 对象：空为整库（服务器级为整个服务器），"SCHEMA::dbo" 为架构，其余是 dbo 下的对象名。
        public string Object;
        public bool Required;

        public string Label
        {
            get { return Object.Length == 0 ? Right : Right + " " + Object; }
        }
    }

    // 清单的一行：范围、权限、对象、条件、是否必需、用途。
    internal sealed class SqlGrant
    {
        public readonly string Scope;
        public readonly string Rights;
        public readonly string On;
        public readonly string When;
        public readonly bool Required;
        public readonly string Use;

        public SqlGrant(string scope, string rights, string on, string when, bool required, string use)
        {
            Scope = scope;
            Rights = rights;
            On = on;
            When = when;
            Required = required;
            Use = use;
        }
    }

    // 配置里决定需要哪些权限的部分。
    internal sealed class GrantFacts
    {
        public readonly List<string> ReadAccounts = new List<string>();
        public readonly List<string> WriteAccounts = new List<string>();
        public bool Reports;
        public bool Orphans;
        // 要在账套库建、删工作表的账套（WriteAccounts 的一部分）。
        public readonly List<string> TableAccounts = new List<string>();
        // 许可采样开着；通用报表可能做只读核对。
        public bool Sampling;
        public bool ReportCheck;
        // 台账库名；关闭时为空串。
        public string Ledger = "";
        // 专用登录连接的数据库服务器，只写进脚本的说明。
        public string Server = "";

        // 在账套库建工作表的写入：存货核算记账、期末处理和存货期初记账。
        static readonly string[] TableWrites = new string[]
        {
            "ia/post#post", "ia/post#unpost", "ia/period_end#run", "ia/period_end#cancel",
            "openings/post#post:ia", "openings/post#unpost:ia"
        };

        // 在 BridgeConfig.Parse 之后调用（台账和通用报表的设置由它读入）。
        public static GrantFacts Of(BridgeConfig cfg)
        {
            GrantFacts facts = new GrantFacts();
            facts.Reports = UapConfig.Current.Enabled;
            foreach (string acc in cfg.AllowedAccounts)
            {
                facts.Account(cfg, acc);
            }
            facts.Orphans = cfg.CleanOrphanTasks;
            facts.Sampling = cfg.LicenseSampleMinutes > 0;
            facts.Ledger = IdemLedger.Name ?? "";
            facts.Server = cfg.SqlAddress;
            return facts;
        }

        // 只读账套有例外写入（readOnlyExceptions）时按可写账套授权。工作表只对这些写入开得起来的账套授权：
        // 它们只对开了第二级写入的测试账套开放（TestAccountGate），只读账套还要有放行它们的例外。
        void Account(BridgeConfig cfg, string acc)
        {
            bool readOnly = BridgeConfig.IsReadOnlyAccount(cfg, acc);
            bool write = !readOnly || Excepted(cfg, acc, null);
            List<string> list = write ? WriteAccounts : ReadAccounts;
            if (list.Contains(acc))
            {
                return;
            }
            list.Add(acc);
            bool test = BridgeConfig.IsTestAccount(cfg, acc);
            ReportCheck = ReportCheck || (Reports && test);
            if (test && cfg.EnableReplicatedWrites && (!readOnly || Excepted(cfg, acc, TableWrites)))
            {
                TableAccounts.Add(acc);
            }
        }

        // ids 为 null 时任何例外都算。
        static bool Excepted(BridgeConfig cfg, string acc, string[] ids)
        {
            foreach (ReadOnlyExceptionRule rule in cfg.ReadOnlyExceptions ?? new ReadOnlyExceptionRule[0])
            {
                if (Array.IndexOf(rule.Accounts, acc) >= 0 && (ids == null || Opens(rule, ids)))
                {
                    return true;
                }
            }
            return false;
        }

        static bool Opens(ReadOnlyExceptionRule rule, string[] ids)
        {
            foreach (string id in rule.Ids)
            {
                if (Array.IndexOf(ids, id) >= 0)
                {
                    return true;
                }
            }
            return false;
        }
    }

    // 专用 SQL 登录（sql.json）需要的权限，唯一属主：--database test、--database script 和 docs/configuration.md 的表都以它为准。
    // scripts/tests/test_sql_grants.py 用正则读 Row(…) 和下面的常量，核对文档的表和桥源码里 UFSYSTEM.. 的表名：写法不要改。
    internal static class SqlGrants
    {
        public const string Account = "账套年度库";
        public const string Meta = "UFMeta 库";
        public const string UfSystem = "UFSystem";
        public const string Temp = "tempdb";
        public const string Ledger = "台账库";
        public const string Server = "服务器";

        const string Always = "总是";
        const string Writable = "可写账套";
        const string Reports = "启用 uapReports";
        const string WritableOrReports = "可写账套或启用 uapReports";
        const string Orphans = "启用 cleanOrphanTasks";
        const string LedgerOn = "启用 idemLedger";
        const string WorkTables = "第二级写入的测试账套";
        const string Sampling = "启用许可采样";
        const string ReportCheck = "启用 uapReports 且有测试账套";

        public const string Schema = "SCHEMA::dbo";

        static readonly SqlGrant[] Rows = new SqlGrant[]
        {
            Row(Account, "SELECT", "", Always, true, "读取单据、档案和报表"),
            Row(Account, "INSERT, UPDATE, DELETE, EXECUTE", "", Writable, true, "写入单据，调用 U8 存储过程"),
            Row(Account, "CREATE TABLE", "", WorkTables, true, "存货核算期末处理和恢复记账建立 U8 的工作表"),
            Row(Account, "ALTER", Schema, WorkTables, true, "在 dbo 架构下建立和删除上述工作表"),
            Row(Account, "EXECUTE", "", Reports, false, "通用报表组件调用 U8 存储过程"),
            Row(Account, "VIEW DEFINITION", "", Always, false, "兼容性自检读取库结构"),
            Row(Meta, "SELECT", "", Reports, true, "通用报表的目录和定义"),
            Row(UfSystem, "SELECT", "UA_Account, UA_AccountDatabase, UA_Account_sub, UA_Period", Always, true, "账套、年度库、启用模块和会计期间"),
            Row(UfSystem, "SELECT", "UA_User, UA_Group, UA_Role, UA_HoldAuth, UA_Auth_lang", Always, true, "操作员、角色和功能权限"),
            Row(UfSystem, "SELECT", "UA_TaskLog", Sampling, true, "许可采样"),
            Row(UfSystem, "SELECT", "UA_PatchList", Always, false, "账套体检的补丁记录"),
            Row(UfSystem, "SELECT, DELETE", "UA_TaskLog, ua_Task_Common", Orphans, true, "清理审批流孤儿任务"),
            Row(UfSystem, "SELECT, INSERT, UPDATE", "UA_Identity", Writable, true, "U8 组件：单据主键计数"),
            Row(UfSystem, "UPDATE", "UA_Account_sub", Writable, true, "U8 组件：结账更新模块期间"),
            Row(UfSystem, "VIEW DEFINITION", "", Always, false, "兼容性自检读取库结构"),
            Row(Temp, "SELECT, INSERT, UPDATE, DELETE, CREATE TABLE", "", WritableOrReports, true, "应收应付制单和通用报表的暂存表"),
            Row(Temp, "ALTER", Schema, WritableOrReports, true, "在 dbo 架构下建立和删除上述暂存表"),
            Row(Ledger, "SELECT, INSERT, UPDATE, DELETE, VIEW DEFINITION", "co_idem_mark", LedgerOn, true, "幂等台账"),
            Row(Server, "VIEW SERVER STATE", "", Writable, false, "组合写入读取事务标识，缺少时组合写入不可用"),
            Row(Server, "VIEW SERVER STATE", "", ReportCheck, false, "通用报表的只读核对（verify_readonly）读索引更新计数"),
            Row(Server, "ALTER ANY CONNECTION", "", Writable, false, "组合写入中止自阻塞的会话")
        };

        static SqlGrant Row(string scope, string rights, string on, string when, bool required, string use)
        {
            return new SqlGrant(scope, rights, on, when, required, use);
        }

        // 一个范围内按配置需要的权限。writable：有没有可写账套；账套库用 ForAccount。
        public static List<GrantItem> For(string scope, bool writable, GrantFacts facts)
        {
            return Pick(scope, delegate(string when) { return Applies(when, writable, facts); });
        }

        // 一个账套的年度库需要的权限。
        public static List<GrantItem> ForAccount(string acc, GrantFacts facts)
        {
            bool writable = facts.WriteAccounts.Contains(acc);
            bool tables = facts.TableAccounts.Contains(acc);
            return Pick(Account, delegate(string when) { return when == WorkTables ? tables : Applies(when, writable, facts); });
        }

        static List<GrantItem> Pick(string scope, Predicate<string> applies)
        {
            List<GrantItem> items = new List<GrantItem>();
            foreach (SqlGrant row in Rows)
            {
                if (row.Scope == scope && applies(row.When))
                {
                    Add(items, row);
                }
            }
            return items;
        }

        static void Add(List<GrantItem> items, SqlGrant row)
        {
            foreach (string on in row.On.Split(','))
            {
                foreach (string right in row.Rights.Split(','))
                {
                    GrantItem item = new GrantItem();
                    item.Right = right.Trim();
                    item.Object = on.Trim();
                    item.Required = row.Required;
                    GrantItem same = items.Find(delegate(GrantItem x) { return x.Label == item.Label; });
                    if (same == null)
                    {
                        items.Add(item);
                    }
                    else
                    {
                        same.Required = same.Required || item.Required;
                    }
                }
            }
        }

        static bool Applies(string when, bool writable, GrantFacts facts)
        {
            switch (when)
            {
                case Always:
                    return true;
                case Writable:
                    return writable;
                case Reports:
                    return facts.Reports;
                case WritableOrReports:
                    return writable || facts.Reports;
                case Orphans:
                    return facts.Orphans;
                case Sampling:
                    return facts.Sampling;
                case ReportCheck:
                    return facts.ReportCheck;
                default:
                    return when == LedgerOn && facts.Ledger.Length > 0;
            }
        }
    }
}
