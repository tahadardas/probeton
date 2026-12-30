using System.Globalization;
namespace Propeton.Domain;

/// <summary>One titled block of settings inside a section. <see cref="Match"/> says which catalog keys belong to it.</summary>
public sealed record SettingsGroup(string Title, string Note, Func<SettingDefinition, bool> Match);
public sealed record SettingsSection(string Icon, string Title, string Note, IReadOnlyList<SettingsGroup> Groups);

/// <summary>
/// How the settings page is organised (presentation only; the catalog keys and their stored values are unchanged).
/// الأزمنة = how long something lasts or how long to wait (PLC time words + program time-outs + link timing);
/// المواقيت = periods and schedules (backup schedule, retention, popup lifetime, refresh timers).
/// Every setting is placed in exactly one group; anything unplaced lands in the last section so nothing can disappear.
/// </summary>
public static class SettingsLayout
{
    private static Func<SettingDefinition, bool> K(params string[] keys) => d => keys.Contains(d.Key);
    private static Func<SettingDefinition, bool> P(params string[] prefixes) => d => prefixes.Any(p => d.Key.StartsWith(p, StringComparison.Ordinal));
    private static Func<SettingDefinition, bool> W(int from, int to) => d => d.Key.StartsWith("plc.time.d", StringComparison.Ordinal)
        && int.TryParse(d.Key.AsSpan(10), NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) && w >= from && w <= to;
    private static Func<SettingDefinition, bool> Or(params Func<SettingDefinition, bool>[] f) => d => f.Any(x => x(d));
    private static SettingsGroup G(string t, Func<SettingDefinition, bool> m, string n = "") => new(t, n, m);

    public static readonly IReadOnlyList<SettingsSection> Sections = new SettingsSection[]
    {
        new("⏱", "الأزمنة", "مدد التشغيل والانتظار: كلمات أزمنة الـPLC ومهل البرنامج وتوقيت الاتصال.", new[]
        {
            G("وحدة الزمن وأدوات الـPLC", K("plc.time_words_per_second"), "قراءة الأزمنة والحدود من الـPLC وإرسالها وحفظ القيم الأصلية."),
            G("الخلط والتفريغ والفتح التدريجي", Or(W(208, 211), K("production.mix_time_s", "production.discharge_time_s"))),
            G("الانتظار قبل وبعد الوزن", W(212, 219)),
            G("الانتظار قبل وبعد التفريغ", W(220, 227)),
            G("التفريغ الجزئي", W(228, 231)),
            G("الاهتزاز والسيور والكوفا", W(232, 243)),
            G("الضخ (ركام / إسمنت / ماء / مضاف)", W(244, 261)),
            G("خزان الإسمنت والمضاف والصفارة وفلتر الخباطة", W(262, 271)),
            G("سماحيات وتأخيرات السيور والحلزون", W(272, 282)),
            G("مهل البرنامج", K("weighing.stable_time_ms", "safety.gate_stuck_seconds", "mixer.door_timeout_s", "production.auto_reset_delay_s", "notify.link_loss_s"), "كم ينتظر البرنامج قبل أن يقرّر أو ينبّه."),
            G("توقيت الاتصال التسلسلي", K("plc.timeout_ms", "plc.poll_ms", "plc.check_freq_ms", "plc.delay_before_start_ms", "plc.seq_delay_ms", "plc.wait_incoming_delay")),
        }),
        new("🗓", "المواقيت والجدولة", "فترات دورية وجداول: النسخ الاحتياطي، الاحتفاظ، مدة ظهور الإشعارات، مؤقتات الواجهة.", new[]
        {
            G("النسخ الاحتياطي", P("backup.")),
            G("الاحتفاظ والصلاحية", K("notify.retention_days", "notify.backup_age_days", "security.session_timeout_min")),
            G("مدة ظهور الإشعارات", K("notify.info_popup_seconds", "notify.warning_popup_seconds")),
            G("مؤقتات الواجهة", Or(K("ui.animation_ms", "ui.show_clock"), P("timer."))),
        }),
        new("🏭", "الإنتاج", "الطلبية والخلطة والتشغيل المتتالي والصوامع.", new[]
        {
            G("الطلبية والخلطة", K("production.confirm_before_discharge", "production.max_batch_m3", "production.batch_capacity_m3", "recipe.weights_basis")),
            G("التشغيل المتتالي والتصفير", K("production.auto_next_batch", "production.multi_cycle", "production.max_cycles_per_run", "production.auto_reset_at_end", "production.completion_chime", "production.keep_cement_compensation", "production.cement_comp_max_raise_kg")),
            G("نسب الركام", P("production.agg_split_")),
            G("الصوامع والإسمنت", P("silo.")),
        }),
        new("⚖", "الوزن والسلامة", "التفاوتات وحماية زيادة الوزن وكشف البوابة العالقة وحدود الوزن في الـPLC.", new[]
        {
            G("تفاوت الأوزان", K("weighing.tol_aggregate_pct", "weighing.tol_cement_pct", "weighing.tol_water_pct", "weighing.tol_additive_pct", "weighing.decimals")),
            G("التنبيه من زيادة الوزن", K("safety.agg_excess_kg", "safety.agg_excess_hold", "safety.pause_over_kg", "safety.alarm_over_kg", "safety.tol_agg1_kg", "safety.tol_agg2_kg", "safety.tol_agg3_kg", "safety.tol_agg4_kg", "safety.tol_cem_kg", "safety.tol_wat_kg", "safety.tol_add_kg", "safety.guard_panel_runs", "safety.siren"), "تنبيه فقط: البرنامج لا يوقف المجبل من تلقاء نفسه."),
            G("كشف بوابة الركام العالقة", K("safety.gate_watch", "safety.gate_stuck_seconds", "safety.gate_min_rise_kg", "safety.gate_leak_kg")),
            G("الأقفال والتأكيدات", K("safety.lock_unresolved_start", "safety.realarm_on_escalation", "safety.hold_next_until_saved", "safety.confirm_close_during_batch", "safety.confirm_recovery_physical", "safety.confirm_cancel_order", "safety.auth_plc_times", "safety.require_control_actions", "safety.restore_requires_control", "safety.resume_after_restart", "safety.auto_recover_stuck_start", "safety.stuck_start_seconds"), "كلها مطفأة افتراضياً عدا «قفل البدء غير المحسوم»؛ فعّل ما تريده."),
            G("توقف نزول الإسمنت", K("safety.cement_stall_seconds", "safety.cement_stall_kg", "cement.airshock.enabled", "cement.airshock.only_when_stuck", "cement.airshock.saved_word")),
            G("الوزن الدقيق للركام (إغلاق البوابة الأولى قبل الهدف)", Or(K("weighing.auto_fine_tune"), P("recipe.fine_kg.")), "يُرسل مع كل بدء إنتاج. زِد القيمة إذا زاد وزن الركام عن المطلوب، وأنقصها إذا صار الوزن بطيئاً جداً."),
            G("حدود الوزن في الـPLC", P("plc.limit."), "BASAG / SONAG / VKNAG — تُرسل بزر «إرسال إلى PLC» في قسم الأزمنة."),
        }),
        new("🔌", "الاتصال بالـPLC", "المنفذ والبروتوكول، معايرة الوزن، الوسوم، وتنزيل الوصفة.", new[]
        {
            G("المنفذ والبروتوكول", K("plc.mode", "plc.com_port", "plc.baud", "plc.parity", "plc.data_bits", "plc.stop_bits", "plc.unit_no", "plc.in_buffer", "plc.out_buffer", "plc.dhigh", "plc.dlow")),
            G("معايرة الوزن", Or(K("plc.weight_divisor", "recipe.plc_weight_scale"), P("plc.weight_div_", "plc.gain_"))),
            G("وسوم الوزن", P("plc.tag.")),
            G("تنزيل الوصفة", Or(K("recipe.plc_passes"), P("recipe.plc_param."))),
            G("المرجع والبصمة", K("plc.reference_profile", "plc.live_program_sha")),
            G("التشخيص", K("plc.start_abort_samples")),
        }),
        new("🔔", "الإشعارات والصوت", "", new[]
        {
            G("الإشعارات", K("notify.enabled", "notify.health_alarms", "notify.popup_min_severity")),
            G("الصوت", K("notify.sound", "notify.critical_siren", "sound.volume")),
        }),
        new("🧰", "الخلاط والمخزون والصيانة والربط", "", new[]
        {
            G("الخلاط", P("mixer.")),
            G("المخزون والصيانة", P("stock.", "maint.")),
            G("الربط الخارجي (قراءة فقط)", P("api.")),
        }),
        new("🖥", "العام والعرض والأمان", "", new[]
        {
            G("عام", P("general.", "startup.")),
            G("العرض", K("ui.font_scale")),
            G("الأمان", P("security.")),
        }),
        new("•", "أخرى", "أي إعداد لم يُصنَّف يظهر هنا حتى لا يضيع.", new[] { G("غير مصنّف", _ => true) }),
    };

    /// <summary>Settings never shown as fields (internal storage).</summary>
    public static bool IsHidden(SettingDefinition d) => d.Key == SettingsCatalog.PlcBaselineKey || d.Key == SettingsCatalog.CementCapOriginalKey || d.Key == PlcTimeTable.LegacyTimesMigrationKey;

    /// <summary>(section index, group index) of the first group that claims the setting; the last section catches the rest. Null for hidden settings.</summary>
    public static (int Section, int Group)? Place(SettingDefinition d)
    {
        if (IsHidden(d)) return null;
        for (int s = 0; s < Sections.Count - 1; s++)
            for (int g = 0; g < Sections[s].Groups.Count; g++) if (Sections[s].Groups[g].Match(d)) return (s, g);
        return (Sections.Count - 1, 0);
    }

    /// <summary>Section that holds the old category name (used by the menu links such as «settings:الإنتاج»).</summary>
    public static int SectionOfCategory(string category)
    {
        var d = SettingsCatalog.All.FirstOrDefault(x => x.Category == category && !IsHidden(x));
        if (d is null) { int i = Sections.ToList().FindIndex(s => s.Title == category); return i; }
        return Place(d)?.Section ?? -1;
    }
}
