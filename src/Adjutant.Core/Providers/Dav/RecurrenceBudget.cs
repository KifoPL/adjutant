using Adjutant.Core.Services;
using Ical.Net;
using IcsCalendarEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace Adjutant.Core.Providers.Dav;

/// <summary>
/// What one calendar query may spend on expanding recurring events. The calendar is third-party
/// data, and Ical.Net 4.3.1 materializes every occurrence of an event before it returns the first
/// and can't be cancelled, so <see cref="Reserve"/> checks an event before it is expanded. Use one
/// instance for all events of a query: many events, each below the limit for one, add up as well.
/// </summary>
internal sealed class RecurrenceBudget
{
    /// <summary>Most occurrences one event may expand to.</summary>
    internal const int MaxOccurrencesPerEvent = 10_000;

    /// <summary>Most occurrences in the queried range over all events, which the caller may keep in memory.</summary>
    internal const int MaxOccurrences = 50_000;

    /// <summary>
    /// Most occurrences that Ical.Net may generate over all events, also outside the queried range:
    /// a few seconds of work. Higher than <see cref="MaxOccurrences"/>, because it limits an
    /// estimate that is often far above the real number.
    /// </summary>
    internal const double MaxGenerated = 500_000;

    /// <summary>
    /// Most periods that Ical.Net may step through over all events: about a second of work. It walks
    /// each rule from the start of the series, also when nothing falls in the queried range.
    /// </summary>
    internal const double MaxSteps = 200_000_000;

    private double _generated;
    private double _steps;
    private int _occurrences;

    /// <summary>
    /// Throws when expanding <paramref name="evt"/> between <paramref name="from"/> and
    /// <paramref name="to"/> could cost too much, alone or with the events before it. The estimate
    /// is an upper bound: each BY* list is assumed to multiply the occurrences in a period.
    /// </summary>
    public void Reserve(IcsCalendarEvent evt, DateTime from, DateTime to)
    {
        double estimate = evt.RecurrenceDates?.Sum(p => p.Count) ?? 0;
        // Ical.Net expands an EXRULE in full as well, to subtract its dates.
        foreach (var rule in (evt.RecurrenceRules ?? []).Concat(evt.ExceptionRules ?? []))
        {
            var step = rule.Frequency switch
            {
                FrequencyType.Secondly => TimeSpan.FromSeconds(1),
                FrequencyType.Minutely => TimeSpan.FromMinutes(1),
                FrequencyType.Hourly => TimeSpan.FromHours(1),
                FrequencyType.Weekly => TimeSpan.FromDays(7),
                FrequencyType.Monthly => TimeSpan.FromDays(28),
                FrequencyType.Yearly => TimeSpan.FromDays(365),
                _ => TimeSpan.FromDays(1)
            } * Math.Max(1, rule.Interval);

            var seriesStart = evt.DtStart?.AsUtc ?? from;
            var ruleEnd = rule.Until != DateTime.MinValue && rule.Until < to ? rule.Until : to;
            if (ruleEnd > seriesStart)
                _steps += (ruleEnd - seriesStart) / step;

            // A rule with COUNT is expanded from the start of the series, however long ago that is.
            var ruleStart = rule.Count > 0 || seriesStart > from ? seriesStart : from;
            if (ruleEnd <= ruleStart)
                continue;

            // In a longer period, one weekday matches more than one day.
            double perPeriod = rule.ByDay.Count == 0 ? 1
                : rule.Frequency switch { FrequencyType.Yearly => 53, FrequencyType.Monthly => 5, _ => 1 };
            foreach (var count in new[] { rule.BySecond.Count, rule.ByMinute.Count, rule.ByHour.Count, rule.ByDay.Count,
                         rule.ByMonthDay.Count, rule.ByYearDay.Count, rule.ByWeekNo.Count, rule.ByMonth.Count })
            {
                perPeriod *= Math.Max(1, count);
            }

            var ruleEstimate = (Math.Ceiling((ruleEnd - ruleStart) / step) + 1) * perPeriod;
            estimate += rule.Count > 0 ? Math.Min(ruleEstimate, rule.Count) : ruleEstimate;
        }

        if (estimate > MaxOccurrencesPerEvent)
        {
            throw new ProviderOperationException(
                $"A recurring event in this calendar repeats too often to list over this date range " +
                $"(more than {MaxOccurrencesPerEvent:N0} occurrences); narrow startDate and endDate.");
        }

        _generated += estimate;
        if (_generated > MaxGenerated || _steps > MaxSteps)
        {
            throw new ProviderOperationException(
                "The recurring events in this calendar repeat too often, or started too long ago, to list; " +
                "narrow startDate and endDate.");
        }
    }

    /// <summary>Counts one occurrence that Ical.Net returned, and throws when the query has too many.</summary>
    public void CountOccurrence()
    {
        if (++_occurrences > MaxOccurrences)
        {
            throw new ProviderOperationException(
                "The recurring events in this calendar repeat too often to list over this date range " +
                $"(more than {MaxOccurrences:N0} occurrences); narrow startDate and endDate.");
        }
    }
}
