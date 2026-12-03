using System;
using System.Globalization;
using System.Linq;

namespace MedLinkPortal.Helpers
{
    public enum AppointmentJoinState
    {
        Joinable,
        Upcoming,
        Expired,
        Completed,
        Cancelled,
        Physical
    }

    public readonly record struct AppointmentSlotWindow(
        DateTime? Start,
        DateTime? End,
        bool IsToday,
        bool IsPastDate,
        bool IsFutureDate,
        AppointmentJoinState State)
    {
        public bool CanJoin => State == AppointmentJoinState.Joinable;
        public bool IsFinished => State == AppointmentJoinState.Completed || State == AppointmentJoinState.Cancelled;
    }

    /// <summary>
    /// Centralizes telemedicine appointment slot window & timezone logic
    /// so all patient views and APIs behave identically.
    /// </summary>
    public static class AppointmentTimeHelper
    {
        public const int PreJoinMinutes = 10;
        public const int DefaultSlotDurationMinutes = 20;

        private static readonly TimeZoneInfo ClinicTimeZone = ResolveClinicTimeZone();

        private static TimeZoneInfo ResolveClinicTimeZone()
        {
            foreach (var id in new[] { "Asia/Karachi", "Pakistan Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch { }
            }
            return TimeZoneInfo.CreateCustomTimeZone("PKT", TimeSpan.FromHours(5), "Pakistan Standard Time", "PKT");
        }

        /// <summary>
        /// Current wall-clock time in the clinic's timezone (PKT, UTC+5),
        /// independent of whether the host server runs in UTC (e.g. Railway) or local dev.
        /// </summary>
        public static DateTime ClinicNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, ClinicTimeZone);

        /// <summary>
        /// Normalizes a stored AppointmentDate to its clinic calendar date.
        /// </summary>
        public static DateTime ToClinicDate(DateTime appointmentDate)
        {
            if (appointmentDate.Kind == DateTimeKind.Utc)
                return TimeZoneInfo.ConvertTimeFromUtc(appointmentDate, ClinicTimeZone).Date;
            return appointmentDate.Date;
        }

        public static AppointmentSlotWindow Evaluate(
            DateTime? rawDate,
            string? timeSlot,
            string? status,
            string? consultType,
            int slotDurationMinutes = DefaultSlotDurationMinutes,
            DateTime? nowOverride = null)
        {
            var now = nowOverride ?? ClinicNow;
            var today = now.Date;
            var duration = slotDurationMinutes > 0 ? slotDurationMinutes : DefaultSlotDurationMinutes;

            var normalizedStatus = (status ?? string.Empty).Trim();
            if (normalizedStatus.Equals("Cancelled", StringComparison.OrdinalIgnoreCase) ||
                normalizedStatus.Equals("Rejected", StringComparison.OrdinalIgnoreCase))
            {
                return new AppointmentSlotWindow(null, null, false, false, false, AppointmentJoinState.Cancelled);
            }

            if (normalizedStatus.Equals("Completed", StringComparison.OrdinalIgnoreCase))
            {
                return new AppointmentSlotWindow(null, null, false, false, false, AppointmentJoinState.Completed);
            }

            if (!rawDate.HasValue)
            {
                return new AppointmentSlotWindow(null, null, false, false, false, AppointmentJoinState.Upcoming);
            }

            var apptDate = ToClinicDate(rawDate.Value);
            bool isToday = apptDate == today;
            bool isPastDate = apptDate < today;
            bool isFutureDate = apptDate > today;

            var (slotStart, slotEnd) = ParseSlotWindow(apptDate, rawDate.Value, timeSlot, duration);

            var normalizedType = (consultType ?? string.Empty).Trim();
            if (normalizedType.Equals("Physical", StringComparison.OrdinalIgnoreCase) ||
                normalizedType.Equals("In-Person", StringComparison.OrdinalIgnoreCase))
            {
                return new AppointmentSlotWindow(slotStart, slotEnd, isToday, isPastDate, isFutureDate,
                    isPastDate ? AppointmentJoinState.Expired : AppointmentJoinState.Physical);
            }

            if (isPastDate)
            {
                return new AppointmentSlotWindow(slotStart, slotEnd, false, true, false, AppointmentJoinState.Expired);
            }

            if (isFutureDate)
            {
                return new AppointmentSlotWindow(slotStart, slotEnd, false, false, true, AppointmentJoinState.Upcoming);
            }

            // Same calendar day: enforce [slotStart - PreJoinMinutes, slotEnd]
            if (slotStart.HasValue && slotEnd.HasValue)
            {
                if (now < slotStart.Value.AddMinutes(-PreJoinMinutes))
                {
                    return new AppointmentSlotWindow(slotStart, slotEnd, true, false, false, AppointmentJoinState.Upcoming);
                }

                if (now > slotEnd.Value)
                {
                    return new AppointmentSlotWindow(slotStart, slotEnd, true, false, false, AppointmentJoinState.Expired);
                }
            }

            return new AppointmentSlotWindow(slotStart, slotEnd, true, false, false, AppointmentJoinState.Joinable);
        }

        public static (DateTime? Start, DateTime? End) ParseSlotWindow(
            DateTime clinicDate,
            DateTime rawDate,
            string? timeSlot,
            int slotDurationMinutes)
        {
            var slot = (timeSlot ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(slot))
            {
                var parts = slot.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length >= 2 &&
                    TryParseTimeOfDay(parts[0], out var startTod) &&
                    TryParseTimeOfDay(parts[^1], out var endTod))
                {
                    var start = clinicDate.Date.Add(startTod);
                    var end = clinicDate.Date.Add(endTod);
                    if (end <= start) end = start.AddMinutes(slotDurationMinutes);
                    return (start, end);
                }

                if (TryParseTimeOfDay(slot, out var singleTod))
                {
                    var start = clinicDate.Date.Add(singleTod);
                    return (start, start.AddMinutes(slotDurationMinutes));
                }
            }

            if (rawDate.TimeOfDay != TimeSpan.Zero)
            {
                var start = clinicDate.Date.Add(rawDate.TimeOfDay);
                return (start, start.AddMinutes(slotDurationMinutes));
            }

            return (null, null);
        }

        private static bool TryParseTimeOfDay(string input, out TimeSpan timeOfDay)
        {
            var formats = new[] { "h:mm tt", "hh:mm tt", "H:mm", "HH:mm", "h:mmtt", "hh:mmtt" };
            if (DateTime.TryParseExact(input.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed))
            {
                timeOfDay = parsed.TimeOfDay;
                return true;
            }
            if (DateTime.TryParse(input.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsed))
            {
                timeOfDay = parsed.TimeOfDay;
                return true;
            }
            timeOfDay = default;
            return false;
        }
    }
}

