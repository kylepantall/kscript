namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>Examples for the calendar helpers on dates.</summary>
        private static void RegisterDateExamples(PackageBuilder p)
        {
            p.Examples(
                ("date.quarter", "'2026-11-19'->to_date().quarter"),
                ("date.day_of_year", "'2026-11-19'->to_date().day_of_year"),
                ("date.week", "'2026-11-19'->to_date().week"),
                ("date.days_in_month", "'2028-02-10'->to_date().days_in_month"),
                ("date.is_past", "'2000-01-01'->to_date().is_past"),
                ("date.is_future", "@now()->add_days(1).is_future"),
                ("date.is_today", "@now().is_today"),
                ("date.is_weekend", "'2026-11-21'->to_date().is_weekend"),
                ("date->start_of", "'2026-11-19 14:30'->to_date()->start_of(month)->format('yyyy-MM-dd HH:mm')"),
                ("date->end_of", "'2026-11-19 14:30'->to_date()->end_of(week, week_start: monday)->format('yyyy-MM-dd HH:mm')"),
                ("date->add_years", "'2028-02-29'->to_date()->add_years(1)->format()"),
                ("date->months_since", "'2026-11-19'->to_date()->months_since('2026-01-31'->to_date())"),
                ("date->years_since", "'2026-11-19'->to_date()->years_since('1990-12-01'->to_date())"),
                ("date->is_same", "'2026-11-19 09:00'->to_date()->is_same('2026-11-30'->to_date(), month)"));
        }
    }
}
