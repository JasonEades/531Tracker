using System.ComponentModel.DataAnnotations;

namespace FiveThreeOneTracker.Models;

public sealed class PplWorkoutReminder
{
    public const int DefaultCount = 3;
    public const int MaxCount = 5;
    public static readonly TimeSpan RepeatInterval = TimeSpan.FromHours(1);

    public int DayTemplateId { get; set; }
    public PplDayTemplate DayTemplate { get; set; } = null!;
    public DayOfWeek? Day { get; set; }
    public TimeOnly Time { get; set; }
    [MaxLength(100)] public string TimeZoneId { get; set; } = "UTC";

    public DateOnly? ReminderDate { get; set; }
    public Guid? OccurrenceId { get; set; }
    public DateTime? LastSentUtc { get; set; }
    public int SentCount { get; set; }
    public bool Dismissed { get; set; }
    public bool KeepReminding { get; set; }
    [ConcurrencyCheck] public Guid Version { get; set; } = Guid.NewGuid();

    public DateTime LocalTime(DateTime nowUtc) =>
        TimeZoneInfo.ConvertTimeFromUtc(nowUtc, TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId));

    public bool IsDue(DateTime nowUtc, DateTime localTime)
    {
        if (localTime.DayOfWeek != Day || TimeOnly.FromDateTime(localTime) < Time)
            return false;

        if (ReminderDate != DateOnly.FromDateTime(localTime))
            return true;

        return !Dismissed && SentCount < (KeepReminding ? MaxCount : DefaultCount)
            && (LastSentUtc is null || nowUtc - LastSentUtc.Value >= RepeatInterval);
    }

    public void StartOccurrence(DateOnly date)
    {
        if (ReminderDate == date) return;

        ReminderDate = date;
        OccurrenceId = Guid.NewGuid();
        LastSentUtc = null;
        SentCount = 0;
        Dismissed = false;
        KeepReminding = false;
    }
}
