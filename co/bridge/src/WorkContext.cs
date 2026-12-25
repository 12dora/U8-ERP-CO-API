using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    internal delegate ApiResult Handler(WorkContext ctx);

    internal sealed class WorkContext : IDisposable
    {
        object _conn;
        public WorkItem Item;
        public U8Session Session;
        public BridgeConfig Config;
        public WfSnap WfBefore;
        public string WfNote;
        // 读线程没有 Session，连接串和操作员姓名来自登录缓存。
        public string ConnString;
        public string AuthName;
        // 操作员权限：读路由由 PermGate 在处理函数之前填好；写路由按需 PermCheck.Of 取。
        public PermContext Perm;
        public PermRule PermRule;
        // 本次库存写入新引用的项目；写入事务里复核（StockProject.Recheck）。
        internal StockProject Projects;
        // 登录复用（LoginCache）：by-ref 把登录交给 U8 组件 Init 的路径调用 DropLogin，本次登录用完即关、不放回缓存。
        public bool KeepLogin = true;

        public void DropLogin()
        {
            KeepLogin = false;
        }

        // 请求连接是否已经打开过（StaExec.KeepAfter 用它避免为查 @@TRANCOUNT 专门开连接）。
        public bool ConnOpened
        {
            get { return _conn != null; }
        }

        // 账套缺省值，一个请求只查一次（AccDefaults）。读的是本请求的 Conn。
        string _home;
        string _purchaseType;
        string _salePriceTaxed;
        string _purchaseTaxRate;
        int _priceDigits = -1;
        FiscalCalendar _fiscal;
        // SaleTaxFlag：最近一个表体 DOM 和它的 schema（每个 DOM 只读一次）；两类审计各记一次。
        internal object SaleTaxDom;
        internal List<string> SaleTaxSchema;
        internal bool SaleTaxNotedOption;
        internal bool SaleTaxNotedSchema;
        // 写后一致性校验在 warn 模式下收集的违规项（响应体的 parity_warnings，不进字符串数组 warnings）。
        internal List<object> ParityWarnings;
        // 提交后才跑的单据画像检查（SaleParity.QueueProfileCheck / RunDeferredProfileChecks）：(单据类型, 主键)。
        internal List<KeyValuePair<string, int>> ProfileChecks;

        // 销售报价是否含税（SA.bSalePrice）："1" / "0"，读不到空串。新增、生成销售行时写到行的 bsaleprice（SaleTaxFlag）。
        public string SalePriceTaxed
        {
            get
            {
                if (_salePriceTaxed == null)
                {
                    _salePriceTaxed = AccDefaults.SalePriceTaxed(Conn);
                }
                return _salePriceTaxed;
            }
        }

        public string HomeCurrency
        {
            get
            {
                if (_home == null)
                {
                    _home = AccDefaults.Home(Conn);
                }
                return _home;
            }
        }

        // 给了值用给的，空才取本位币（不给就不查库）。
        public string HomeCurrencyOr(string value)
        {
            return value != null && value.Length > 0 ? value : HomeCurrency;
        }

        // 本账套的会计期间是否自然月（FiscalCalendar），一个请求只查一次。
        public FiscalCalendar Fiscal
        {
            get
            {
                if (_fiscal == null)
                {
                    _fiscal = FiscalCalendar.Load(Conn, Item.Acc);
                }
                return _fiscal;
            }
            // --selftest 用。
            internal set
            {
                _fiscal = value;
            }
        }

        // 默认采购类型；账套没设时是空串。
        public string DefaultPurchaseType
        {
            get
            {
                if (_purchaseType == null)
                {
                    _purchaseType = AccDefaults.PurchaseType(Conn);
                }
                return _purchaseType;
            }
        }

        // 采购缺省税率（AccDefaults.PurchaseTaxRate）。
        public string PurchaseTaxRate
        {
            get
            {
                if (_purchaseTaxRate == null)
                {
                    _purchaseTaxRate = AccDefaults.PurchaseTaxRate(Conn);
                }
                return _purchaseTaxRate;
            }
        }

        // 存货单价小数位（AccDefaults.PriceDigits）。
        public int PriceDigits
        {
            get
            {
                if (_priceDigits < 0)
                {
                    _priceDigits = AccDefaults.PriceDigits(Conn);
                }
                return _priceDigits;
            }
        }

        // 采购 CO 会话 Init 用的采购类型（PuSession.InitType）：生单、新增时调用方在 Open 之前填来源单据或请求的 cPTCode；
        // 已有单据的读取、修改、删除、审核、关闭经 PuSession.UseStored 填该单存的 cPTCode。
        public string PuInitType;

        // 来源单据的采购类型；来源上为空时取默认采购类型（同 U8 与无来源采购入库），都没有返回空串。
        public string PurchaseTypeOr(string code)
        {
            string pt = code == null ? "" : code.Trim();
            return pt.Length > 0 ? pt : DefaultPurchaseType;
        }

        public object Conn
        {
            get
            {
                if (_conn == null)
                {
                    _conn = AdoXml.Open(ConnText());
                }
                return _conn;
            }
        }

        // 操作员姓名（cUserName）。有登录用登录对象上的，读线程用缓存里的。
        public string OperatorName
        {
            get
            {
                if (Session != null)
                {
                    return Session.OperatorName ?? "";
                }
                return AuthName ?? "";
            }
        }

        public object OpenFresh()
        {
            // 组合事务激活时复用请求连接，使步骤回读能看见外层未提交的写入（AdoXml.Close 与 LockWait 同步跳过）。
            object shared = Compose.SharedConn();
            if (shared != null)
            {
                return shared;
            }
            object conn = AdoXml.Open(ConnText());
            try
            {
                CoTrans.LockWait(conn);
                return conn;
            }
            catch
            {
                AdoXml.Close(conn);
                throw;
            }
        }

        string ConnText()
        {
            if (Session != null)
            {
                return AdoXml.ConnectionString(Session.Login, Config);
            }
            if (ConnString != null && ConnString.Length > 0)
            {
                return ConnString;
            }
            throw new BridgeException(500, "internal", "没有可用的数据库连接");
        }

        public void Dispose()
        {
            object conn = _conn;
            _conn = null;
            AdoXml.Close(conn);
        }

        public void Scrub(ApiResult result)
        {
            try
            {
                string token = TokenText();
                if (token.Length == 0)
                {
                    return;
                }
                if (Item != null && Item.Detail != null)
                {
                    Item.Detail = Item.Detail.Replace(token, "***");
                }
                ScrubResult(result, token);
            }
            catch (Exception)
            {
            }
        }

        public static Exception ScrubEx(WorkContext ctx, Exception ex)
        {
            if (ctx == null)
            {
                return ex;
            }
            return ScrubExWithToken(ex, ctx.TokenText());
        }

        internal static Exception ScrubExWithToken(Exception ex, string token)
        {
            if (ex == null || string.IsNullOrEmpty(token))
            {
                return ex;
            }
            BridgeException bridge = ex as BridgeException;
            bool keepDetail = KeepsDetail(bridge);
            if (keepDetail && bridge.Detail != null)
            {
                ScrubObject(bridge.Detail, token);
            }
            if (ex.Message == null || ex.Message.IndexOf(token, StringComparison.Ordinal) < 0)
            {
                return ex;
            }
            string message = ex.Message.Replace(token, "***");
            return bridge != null ? CopyBridgeEx(bridge, message, keepDetail) : new Exception(message);
        }

        static bool KeepsDetail(BridgeException bridge)
        {
            return bridge != null && (bridge.ComposeStep.HasValue || Compose.Active);
        }

        static BridgeException CopyBridgeEx(BridgeException bridge, string message, bool keepDetail)
        {
            BridgeException copy = new BridgeException(bridge.Status, bridge.Code, message, bridge.Field, bridge.Hint);
            if (!keepDetail)
            {
                return copy;
            }
            if (bridge.Detail != null)
            {
                copy.WithDetail(bridge.Detail);
            }
            if (bridge.ComposeStep.HasValue)
            {
                copy.WithCompose(bridge.ComposeStep.Value, bridge.ComposePath, bridge.RolledBack);
            }
            return copy;
        }

        string TokenText()
        {
            if (Session == null)
            {
                return "";
            }
            string token = Session.LoadedToken();
            return token ?? "";
        }

        static void ScrubResult(ApiResult result, string token)
        {
            if (result == null)
            {
                return;
            }
            if (result.AuditMessage != null)
            {
                result.AuditMessage = result.AuditMessage.Replace(token, "***");
            }
            ScrubObject(result.Body, token);
        }

        static void ScrubMap(Dictionary<string, object> map, string token)
        {
            string[] keys = new string[map.Count];
            map.Keys.CopyTo(keys, 0);
            for (int i = 0; i < keys.Length; i++)
            {
                string text = map[keys[i]] as string;
                if (text != null)
                {
                    map[keys[i]] = text.Replace(token, "***");
                    continue;
                }
                ScrubObject(map[keys[i]], token);
            }
        }

        static void ScrubObject(object value, string token)
        {
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                ScrubMap(map, token);
                return;
            }
            IList list = value as IList;
            if (list == null)
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                string text = list[i] as string;
                if (text != null)
                {
                    list[i] = text.Replace(token, "***");
                    continue;
                }
                ScrubObject(list[i], token);
            }
        }
    }
}
