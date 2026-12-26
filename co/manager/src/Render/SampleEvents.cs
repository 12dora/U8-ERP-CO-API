namespace U8CoManager
{
    /// <summary>事件推送页的虚构数据，状态经与实际相同的解析得到。</summary>
    public sealed partial class Sample : IEventsCommands
    {
        const string PushSecret = "whsec_MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";

        public bool Events = true;
        public bool EventsStopped;
        public bool EventsRedis;

        /// <summary>等待发送的事件数。</summary>
        public int EventsWaiting;

        /// <summary>推送失败的原文；没有失败为 null。</summary>
        public string PushFails;
        public bool ReadFails;

        /// <summary>运行中的服务没有给出状态的原因；没有问题为 null。</summary>
        public string EventsSilent;

        public string EventsRevision = "r1";

        /// <summary>不能确定测试事件是否送达。</summary>
        public bool TestUnknown;

        EventSettings IEventsCommands.Settings()
        {
            Check();
            EventSettings settings = new EventSettings { Http = !EventsRedis, Url = EventsRedis ? null : "https://receiver.example.com/u8co-events", Revision = EventsRevision };
            settings.Accounts.Add(new EventAccount { Account = "801", Operator = "op001" });
            settings.Accounts.Add(new EventAccount { Account = "802", Operator = "op002" });
            return settings;
        }

        EventReport IEventsCommands.Report(bool running)
        {
            return EventsSilent == null ? EventsJson.Report(JsonMap.Parse(ReportText()))
                : EventsJson.Saved(ReportText(), null, running, new EventReport { Failure = EventsSilent });
        }

        string ReportText()
        {
            string head = EventsWaiting == 0 ? "null" : "{\"account\":\"801\",\"type\":\"sale_order\",\"code\":\"DEMO-001\",\"id\":1000123,\"kind\":\"verified\","
                + "\"created_at\":\"2026-01-15T02:20:00Z\",\"failures\":" + (PushFails == null ? "0" : "8") + ",\"error\":\"" + PushFails + "\"}";
            string error = ReadFails ? "\"U8CoError: 登录 U8 失败：操作员或密码不正确\"" : "null";
            return "{\"now\":\"2026-01-15T02:45:00Z\",\"outbox_size\":" + EventsWaiting + ",\"outbox_head\":" + head + ",\"problems\":[" + (ReadFails ? "\"802/sale_order 删除扫描失败：BridgeUnavailable\"" : "") + "],\"types\":["
                + Row("801", "sale_order", "2026-01-15T02:45:00Z", "null") + "," + Row("801", "dispatch", "2026-01-15T02:45:00Z", "null") + ","
                + Row("802", "sale_order", "2026-01-14T10:30:00Z", error) + "," + Row("802", "dispatch", "2026-01-14T10:30:00Z", error) + ","
                + Row("802", "purchase_order", "2026-01-14T10:30:00Z", error) + "]}";
        }

        static string Row(string account, string type, string read, string error)
        {
            return "{\"account\":\"" + account + "\",\"type\":\"" + type + "\",\"last_ok_at\":\"" + read + "\",\"last_poll_at\":\"2026-01-15T02:45:00Z\",\"last_error\":" + error + "}";
        }

        string IEventsCommands.Test()
        {
            Check();
            if (TestUnknown)
            {
                throw new ToolException("命令在 10 分 0 秒内没有完成，已停止等待。");
            }
            return PushFails == null ? null : EventTexts.Undelivered(PushFails);
        }

        string IEventsCommands.Secret()
        {
            Check();
            return PushSecret;
        }

        EventChange SavedEvents()
        {
            Check();
            string warning = EventsStopped ? "事件推送服务没有在运行，未启动" : null;
            return new EventChange(JsonMap.Parse("{\"restarted\":" + (EventsStopped ? "false" : "true") + ",\"warnings\":[" + (warning == null ? "" : "\"" + warning + "\"") + "]}"));
        }

        EventChange IEventsCommands.NewSecret()
        {
            return SavedEvents();
        }

        EventChange IEventsCommands.SaveUrl(string url)
        {
            return SavedEvents();
        }

        EventChange IEventsCommands.SaveAccount(EventLogin login)
        {
            return SavedEvents();
        }

        EventChange IEventsCommands.RemoveAccount(string account)
        {
            return SavedEvents();
        }

        string IEventsCommands.LogFolder()
        {
            return "C:\\ProgramData\\U8Co\\events\\logs";
        }
    }
}
