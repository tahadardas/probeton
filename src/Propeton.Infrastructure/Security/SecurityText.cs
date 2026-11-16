namespace Propeton.Infrastructure.Security;

/// <summary>Arabic messages of the integrity, recovery and password-policy features (kept in one UTF-8 file).</summary>
public static class SecurityText
{
    public const string AlertTitle = "تنبيه سلامة البيانات";
    public const string UsersTampered = "تم اكتشاف تعديل خارجي على جدول المستخدمين، لذلك أُوقف تسجيل الدخول. استخدم رمز الاسترداد الموقّع من المطوّر مع رقم الجهاز المعروض.";
    public const string ControllerTampered = "تم اكتشاف تعديل خارجي على تفويض المتحكم؛ التحكم الحي معطّل حتى يُعاد التفويض برمز الاسترداد.";
    public const string SettingsTampered = "تم اكتشاف تعديل خارجي على الإعدادات؛ التحكم الحي معطّل حتى تُراجَع برمز الاسترداد.";
    public const string SealMissing = "ختم السلامة مفقود: ";
    public const string ChainBroken = "سلسلة التدقيق مكسورة أو مبتورة عند السجل رقم ";

    public const string PwTooShort = "كلمة المرور يجب أن تكون 8 أحرف على الأقل";
    public const string PwSame = "كلمة المرور لا يجوز أن تكون حرفاً واحداً مكرراً";
    public const string PwMix = "كلمة المرور يجب أن تجمع حروفاً وأرقاماً (أو رمزاً)";
    public const string PwCommon = "كلمة المرور شائعة وسهلة التخمين";
    public const string PwUser = "كلمة المرور لا يجوز أن تتضمن اسم المستخدم";

    public const string RecoveryTitle = "استرداد حساب المدير";
    public const string RecoveryPrompt = "رمز الاسترداد صحيح. أدخل كلمة مرور جديدة للمدير: ";
    public const string RecoveryDone = "تمت إعادة تعيين كلمة مرور المدير وإعادة اعتماد البيانات. التحكم الحي يحتاج إعادة تفويض من المهندس.";
    public const string RecoveryNoAdmin = "لا يوجد مدير بهذا الاسم";
    public const string TokenInvalid = "رمز الاسترداد غير صالح";
    public const string TokenWrongMachine = "رمز الاسترداد مخصّص لجهاز آخر";
    public const string TokenExpired = "انتهت صلاحية رمز الاسترداد";
    public const string TokenUsed = "رمز الاسترداد استُخدم من قبل";

    public const string StaleNote = " — تنبيه: الأرقام المعروضة قد تكون من الدفعة السابقة حتى يبدأ الوزن";
}
