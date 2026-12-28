using System;
using System.Data;
using System.Reflection;

namespace U8Co
{
    // 生产订单 .NET 组件（MoOrderU8）缓存的反射成员：MOMExecutor、U8MCommonExecutor、BASExecutor、SFExecutor、
    // MOrderDs、AutoDocNoGenerateParam、BASReferenceObject、MParameters。只在 U8Resolve.Enter 期间加载，成功后缓存。
    internal sealed class MoOrderU8Net
    {
        internal const string Common = "UFSoft.U8.U8M.Common";
        internal const string DoSchema = "UFSoft.U8.U8M.DOSchema";
        internal const string GSetup = "UFSoft.U8.U8MCommon.GSetup";
        internal const string Bas = "UFSoft.U8.BAS.BE";

        public MethodInfo LoadData;
        public MethodInfo LoadAudit;
        public MethodInfo LoadAllocs;
        public MethodInfo LoadSubs;
        public MethodInfo Merge;
        public MethodInfo StFlag;
        public MethodInfo StApply;
        public MethodInfo Save;
        public MethodInfo ExPortSave;
        public MethodInfo AuditSave;
        public MethodInfo StatusProcess;
        public MethodInfo SaveVariation;
        public MethodInfo IsExistVariation;
        public MethodInfo MoToRouting;
        public MethodInfo GetVoucherId;
        public MethodInfo ClearRefs;
        public Type OrderDs;
        public ConstructorInfo DocNoCtor;
        public object DocNoHandAuto;
        public object VarModify;
        public object VarDelete;
        public object VarManual;
        public PropertyInfo ParamsInstance;

        public static MoOrderU8Net Build()
        {
            Assembly bf = MoU8Refl.Asm(MoU8Ctx.Dispatcher);
            Assembly common = MoU8Refl.Asm(Common);
            Type mom = MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".MOMExecutor");
            MoOrderU8Net n = new MoOrderU8Net();
            BindMom(n, mom);
            BindOther(n, bf, common);
            return n;
        }

        static void BindMom(MoOrderU8Net n, Type mom)
        {
            n.LoadData = MoU8Refl.Proxy(mom, "BFMOrder_LoadData", 3);
            n.LoadAudit = MoU8Refl.Proxy(mom, "BFMOrder_LoadAuditData", 3);
            n.LoadAllocs = MoU8Refl.Proxy(mom, "BFMOrder_LoadMoAllocates", 3);
            n.LoadSubs = MoU8Refl.Proxy(mom, "BFMOrder_LoadMoAllocateSubs", 3);
            n.StFlag = MoU8Refl.Proxy(mom, "BFMomProcess_GetSTFlag", 2);
            n.StApply = MoU8Refl.Proxy(mom, "BFMomProcess_GetSTApplyFlag", 2);
            n.Save = MoU8Refl.Proxy(mom, "BFMomProcess_HMOSaveWithDocNoPara", 3);
            n.ExPortSave = MoU8Refl.Proxy(mom, "BFMomProcess_ExPortMOSave", 3);
            n.AuditSave = MoU8Refl.Proxy(mom, "BFMomProcess_AuditdMoSave", 3);
            n.StatusProcess = MoU8Refl.Proxy(mom, "BFMomProcess_MOStatusProcess", 4);
            n.SaveVariation = MoU8Refl.Proxy(mom, "BFMomProcess_SaveVariation", 8);
        }

        static void BindOther(MoOrderU8Net n, Assembly bf, Assembly common)
        {
            Type rebuild = MoU8Refl.Need(common, Common + ".DataObjectReBuilder");
            n.Merge = MoU8Refl.Method(rebuild, "MergeWithExclude", new Type[] { typeof(DataSet), typeof(DataSet), typeof(string[]) });
            n.IsExistVariation = MoU8Refl.Proxy(MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".BASExecutor"), "BFBasProcess_IsExistVariation", 2);
            n.MoToRouting = MoU8Refl.Proxy(MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".SFExecutor"), "BFSfcProcess_MoToMoRouting", 3);
            n.GetVoucherId = MoU8Refl.Proxy(MoU8Refl.Need(bf, MoU8Ctx.Dispatcher + ".U8MCommonExecutor"), "BFVoucher_GetVoucherID", 4);
            n.ClearRefs = MoU8Refl.Method(MoU8Refl.Need(MoU8Refl.Asm(Bas), Bas + ".BASReferenceObject"), "ClearAll", Type.EmptyTypes);
            n.OrderDs = MoU8Refl.Need(MoU8Refl.Asm(DoSchema), DoSchema + ".MO.MOrderDs");
            Type docType = MoU8Refl.Need(common, Common + ".EnumAutoDocNoType");
            Type docParam = MoU8Refl.Need(common, Common + ".AutoDocNoGenerateParam");
            n.DocNoCtor = docParam.GetConstructor(new Type[] { docType, typeof(string) });
            if (n.DocNoCtor == null)
            {
                throw MoU8Refl.Missing("AutoDocNoGenerateParam(EnumAutoDocNoType, string)");
            }
            n.DocNoHandAuto = Enum.ToObject(docType, 1);
            Type varStatus = MoU8Refl.Need(common, Common + ".EnumVariationStatus");
            Type varMode = MoU8Refl.Need(common, Common + ".EnumVariationMode");
            n.VarModify = Enum.ToObject(varStatus, 2);
            n.VarDelete = Enum.ToObject(varStatus, 3);
            n.VarManual = Enum.ToObject(varMode, 1);
            n.ParamsInstance = MoU8Refl.Prop(MoU8Refl.Need(MoU8Refl.Asm(GSetup), GSetup + ".MParameters"), "Instance");
        }
    }

    // 待保存的新增生产订单（数据集、业务对象和编号参数）。
    internal sealed class MoOrderNew
    {
        public DataSet Ds;
        public MoOrderBe Order;
        public object DocNoParam;
    }
}
