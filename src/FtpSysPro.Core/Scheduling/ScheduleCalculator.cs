using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FtpSysPro.Core.Models;

namespace FtpSysPro.Core.Scheduling
{
    public static class ScheduleCalculator
    {
        private static readonly string[] ValidTimeFormats = { @"hh\:mm", @"h\:mm", @"hh\:mm\:ss", @"h\:mm\:ss" };

        public static DateTime? GetNextRun(ScheduleDefinition schedule, DateTime fromLocalTime)
        {
            if (schedule == null || !schedule.Enabled)
                return null;

            // Normalize to Local kind consistently so ToUniversalTime() never misinterprets Unspecified as UTC
            var localFrom = fromLocalTime.Kind == DateTimeKind.Utc
                ? fromLocalTime.ToLocalTime()
                : DateTime.SpecifyKind(fromLocalTime, DateTimeKind.Local);

            DateTime? candidate;
            switch (schedule.IntervalType)
            {
                case ScheduleIntervalType.Once:
                    if (schedule.RunOnceLocalTime.HasValue)
                    {
                        var onceLocal = schedule.RunOnceLocalTime.Value.Kind == DateTimeKind.Utc
                            ? schedule.RunOnceLocalTime.Value.ToLocalTime()
                            : DateTime.SpecifyKind(schedule.RunOnceLocalTime.Value, DateTimeKind.Local);
                        candidate = onceLocal > localFrom ? onceLocal : (DateTime?)null;
                    }
                    else
                    {
                        candidate = null;
                    }
                    break;

                case ScheduleIntervalType.Daily:
                    candidate = GetNextDaily(schedule, localFrom);
                    break;

                case ScheduleIntervalType.Weekly:
                    candidate = GetNextWeekly(schedule, localFrom);
                    break;

                case ScheduleIntervalType.Monthly:
                    candidate = GetNextMonthly(schedule, localFrom);
                    break;

                case ScheduleIntervalType.RepeatEvery:
                    candidate = GetNextRepeatEvery(schedule, localFrom);
                    break;

                default:
                    candidate = null;
                    break;
            }

            if (candidate.HasValue)
            {
                return AdjustForInvalidDstTime(DateTime.SpecifyKind(candidate.Value, DateTimeKind.Local));
            }

            return null;
        }

        public static DateTime? GetNextJobRun(BackupJob job, DateTime fromLocalTime)
        {
            if (job == null || !job.Enabled || job.Schedules == null || job.Schedules.Count == 0)
                return null;

            DateTime? earliest = null;
            foreach (var s in job.Schedules)
            {
                var next = GetNextRun(s, fromLocalTime);
                if (next.HasValue)
                {
                    if (!earliest.HasValue || next.Value < earliest.Value)
                    {
                        earliest = next.Value;
                    }
                }
            }
            return earliest;
        }

        private static DateTime? GetNextDaily(ScheduleDefinition schedule, DateTime fromLocalTime)
        {
            var tod = ParseTimeOfDay(schedule.TimeOfDay);
            var todayTarget = DateTime.SpecifyKind(fromLocalTime.Date.Add(tod), DateTimeKind.Local);

            if (todayTarget > fromLocalTime)
                return todayTarget;

            return DateTime.SpecifyKind(todayTarget.AddDays(1), DateTimeKind.Local);
        }

        private static DateTime? GetNextWeekly(ScheduleDefinition schedule, DateTime fromLocalTime)
        {
            if (schedule.DaysOfWeek == null || schedule.DaysOfWeek.Count == 0)
                return null;

            var validDays = schedule.DaysOfWeek
                .Where(d => d >= 0 && d <= 6)
                .Distinct()
                .OrderBy(d => d)
                .ToList();

            if (validDays.Count == 0)
                return null;

            var tod = ParseTimeOfDay(schedule.TimeOfDay);

            for (int i = 0; i < 14; i++)
            {
                var checkDate = fromLocalTime.Date.AddDays(i);
                int dayOfWeekInt = (int)checkDate.DayOfWeek;

                if (validDays.Contains(dayOfWeekInt))
                {
                    var targetTime = DateTime.SpecifyKind(checkDate.Add(tod), DateTimeKind.Local);
                    if (targetTime > fromLocalTime)
                        return targetTime;
                }
            }
            return null;
        }

        private static DateTime? GetNextMonthly(ScheduleDefinition schedule, DateTime fromLocalTime)
        {
            var tod = ParseTimeOfDay(schedule.TimeOfDay);
            int targetDay = Math.Max(1, Math.Min(31, schedule.DayOfMonth));

            for (int monthOffset = 0; monthOffset < 3; monthOffset++)
            {
                var refMonth = fromLocalTime.Date.AddMonths(monthOffset);
                int daysInMonth = DateTime.DaysInMonth(refMonth.Year, refMonth.Month);
                int clampedDay = Math.Min(targetDay, daysInMonth);

                var targetTime = new DateTime(refMonth.Year, refMonth.Month, clampedDay, 0, 0, 0, DateTimeKind.Local).Add(tod);
                if (targetTime > fromLocalTime)
                    return targetTime;
            }
            return null;
        }

        private static DateTime? GetNextRepeatEvery(ScheduleDefinition schedule, DateTime fromLocalTime)
        {
            long intervalMinutes = Math.Max(1, Math.Min(1440, schedule.RepeatIntervalMinutes));
            var startTime = ParseTimeOfDay(schedule.RepeatStartTime);
            var endTime = ParseTimeOfDay(schedule.RepeatEndTime);
            var today = fromLocalTime.Date;

            if (endTime > startTime)
            {
                // Standard daytime window (e.g. 08:00 -> 18:00)
                var windowStart = DateTime.SpecifyKind(today.Add(startTime), DateTimeKind.Local);
                var windowEnd = DateTime.SpecifyKind(today.Add(endTime), DateTimeKind.Local);

                if (fromLocalTime < windowStart)
                    return windowStart;

                if (fromLocalTime <= windowEnd)
                {
                    var elapsedMinutes = (fromLocalTime - windowStart).TotalMinutes;
                    long intervalsPassed = (long)Math.Floor(elapsedMinutes / intervalMinutes);
                    var nextCandidate = windowStart.AddMinutes((intervalsPassed + 1L) * intervalMinutes);

                    if (nextCandidate <= windowEnd)
                        return nextCandidate;
                }

                return DateTime.SpecifyKind(today.AddDays(1).Add(startTime), DateTimeKind.Local);
            }
            else if (endTime < startTime)
            {
                // Overnight window crossing midnight (e.g. 22:00 -> 06:00)
                // Check yesterday's active overnight window first (yesterday startTime -> today endTime)
                var prevWindowStart = DateTime.SpecifyKind(today.AddDays(-1).Add(startTime), DateTimeKind.Local);
                var prevWindowEnd = DateTime.SpecifyKind(today.Add(endTime), DateTimeKind.Local);

                if (fromLocalTime <= prevWindowEnd)
                {
                    var elapsedMinutes = (fromLocalTime - prevWindowStart).TotalMinutes;
                    long intervalsPassed = (long)Math.Floor(elapsedMinutes / intervalMinutes);
                    var nextCandidate = prevWindowStart.AddMinutes((intervalsPassed + 1L) * intervalMinutes);
                    if (nextCandidate <= prevWindowEnd)
                        return nextCandidate;
                }

                // Otherwise today's overnight window (today startTime -> tomorrow endTime)
                var todayWindowStart = DateTime.SpecifyKind(today.Add(startTime), DateTimeKind.Local);
                var todayWindowEnd = DateTime.SpecifyKind(today.AddDays(1).Add(endTime), DateTimeKind.Local);

                if (fromLocalTime < todayWindowStart)
                    return todayWindowStart;

                var elapsedToday = (fromLocalTime - todayWindowStart).TotalMinutes;
                long passedToday = (long)Math.Floor(elapsedToday / intervalMinutes);
                var nextToday = todayWindowStart.AddMinutes((passedToday + 1L) * intervalMinutes);
                if (nextToday <= todayWindowEnd)
                    return nextToday;

                return DateTime.SpecifyKind(today.AddDays(1).Add(startTime), DateTimeKind.Local);
            }
            else
            {
                // startTime == endTime -> treat as continuous 24h repeat anchored at startTime
                var anchor = DateTime.SpecifyKind(today.Add(startTime), DateTimeKind.Local);
                if (fromLocalTime < anchor)
                    anchor = anchor.AddDays(-1);

                var elapsed = (fromLocalTime - anchor).TotalMinutes;
                long passed = (long)Math.Floor(elapsed / intervalMinutes);
                return anchor.AddMinutes((passed + 1L) * intervalMinutes);
            }
        }

        private static DateTime AdjustForInvalidDstTime(DateTime localTime)
        {
            try
            {
                if (TimeZoneInfo.Local.IsInvalidTime(localTime))
                {
                    // Advance past the spring-forward DST gap (typically 1 hour)
                    return localTime.AddHours(1);
                }
            }
            catch { }
            return localTime;
        }

        internal static TimeSpan ParseTimeOfDay(string timeStr)
        {
            if (string.IsNullOrWhiteSpace(timeStr))
                return TimeSpan.FromHours(2); // default 02:00

            var trimmed = timeStr.Trim();
            if (TimeSpan.TryParseExact(trimmed, ValidTimeFormats, CultureInfo.InvariantCulture, out var ts))
            {
                if (ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1))
                    return ts;
            }

            return TimeSpan.FromHours(2);
        }
    }
}
