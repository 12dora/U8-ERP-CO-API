using System;
using System.Collections.Generic;

namespace U8Co
{
    // archives/person_salesperson 的读取：人员档案当前状态、部门、写后回读（hr_hi_person.bPsnPerson 与 Person 行是否存在）。
    internal static class ArcSalespersonSql
    {
        internal const string CurrentSql = "SELECT ISNULL(CONVERT(varchar(1), bPsnPerson),'0') AS flag,"
            + " LTRIM(RTRIM(ISNULL(cDept_num,''))) AS dept FROM hr_hi_person WHERE cPsn_Num=?";
        internal const string PersonSql = "SELECT LTRIM(RTRIM(cDepCode)) AS dept FROM Person WHERE cPersonCode=?";
        internal const string DeptSql = "SELECT LTRIM(RTRIM(cDepCode)) AS code FROM Department WHERE cDepCode=? AND bDepEnd=1";

        // 在新连接上回读：是否业务员标志、Person 行（设为业务员时部门也要对上）都等于请求才算成功，否则 504。
        public static void Confirm(WorkContext ctx, ArcSalespersonAsk ask, string dept)
        {
            object conn = null;
            Dictionary<string, object> hr;
            Dictionary<string, object> person;
            try
            {
                conn = ctx.OpenFresh();
                hr = Rows.One(conn, CurrentSql, new object[] { ask.Code });
                person = Rows.One(conn, PersonSql, new object[] { ask.Code });
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "arc salesperson readback " + ex.Message);
                throw Unknown(ask);
            }
            finally
            {
                AdoXml.Close(conn);
            }
            if (!Landed(ask, dept, hr, person))
            {
                throw Unknown(ask);
            }
        }

        internal static bool Landed(
            ArcSalespersonAsk ask, string dept, Dictionary<string, object> hr, Dictionary<string, object> person)
        {
            if (hr == null || (ArcCustomerRow.Cell(hr, "flag") == "1") != ask.Salesperson)
            {
                return false;
            }
            if ((person != null) != ask.Salesperson)
            {
                return false;
            }
            return !ask.Salesperson || ArcCustomerRow.Same(ArcCustomerRow.Cell(person, "dept"), dept);
        }

        static BridgeException Unknown(ArcSalespersonAsk ask)
        {
            return new BridgeException(504, "outcome_unknown",
                "U8 已处理人员 " + ask.Code + " 的业务员设置，但回读与请求不一致，结果未知");
        }
    }
}
