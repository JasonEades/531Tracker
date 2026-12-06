using System.Linq.Expressions;
using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public sealed record PplReminderEdit(int DayTemplateId, DayOfWeek? Day, TimeOnly Time);
public sealed record PplReminderDay(int Id, string Name, DayOfWeek? Day, TimeOnly Time,
    bool IsToday, int SentCount, bool Dismissed, bool KeepReminding);
public sealed record PplReminderSchedule(string ProgramName, bool IsActive, string? TimeZoneId,
    IReadOnlyList<PplReminderDay> Days);

public sealed class PplReminderService(
    IDbContextFactory<AppDbContext> dbFactory, ICurrentUserService currentUser, TimeProvider clock)
{
    public async Task<PplReminderSchedule?> GetAsync(int programId)
    {
        var userId = await currentUser.GetUserIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var program = await db.PplPrograms.AsNoTracking()
            .Include(program => program.DayTemplates.Where(day => day.WeekNumber == null).OrderBy(day => day.OrderInWeek))
            .SingleOrDefaultAsync(program => program.Id == programId && program.UserId == userId);
        if (program is null) return null;

        var reminders = await db.PplWorkoutReminders.AsNoTracking()
            .Where(reminder => reminder.DayTemplate.PplProgramId == programId)
            .ToDictionaryAsync(reminder => reminder.DayTemplateId);
        var now = clock.GetUtcNow().UtcDateTime;
        var days = program.DayTemplates.Select(day =>
        {
            if (!reminders.TryGetValue(day.Id, out var reminder))
                return new PplReminderDay(day.Id, day.Name, null, new TimeOnly(17, 0), false, 0, false, false);

            var local = reminder.LocalTime(now);
            var occurrence = reminder.ReminderDate == DateOnly.FromDateTime(local);
            return new PplReminderDay(day.Id, day.Name, reminder.Day, reminder.Time, local.DayOfWeek == reminder.Day,
                occurrence ? reminder.SentCount : 0, occurrence && reminder.Dismissed, occurrence && reminder.KeepReminding);
        }).ToList();
        return new PplReminderSchedule(program.Name, program.IsActive, reminders.Values.FirstOrDefault()?.TimeZoneId, days);
    }

    public async Task SaveAsync(int programId, string timeZoneId, IReadOnlyList<PplReminderEdit> edits)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId) || timeZoneId.Length > 100
            || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out _))
            throw new InvalidOperationException("Select a valid time zone.");

        var userId = await currentUser.GetUserIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var allowedIds = await db.PplDayTemplates
            .Where(day => day.PplProgramId == programId && day.Program.UserId == userId && day.WeekNumber == null)
            .Select(day => day.Id).ToListAsync();
        if (allowedIds.Count == 0 || allowedIds.Count != edits.Count
            || !allowedIds.ToHashSet().SetEquals(edits.Select(edit => edit.DayTemplateId))
            || edits.Any(edit => edit.Day is DayOfWeek day && !Enum.IsDefined(day)))
            throw new InvalidOperationException("Workout days do not match this program.");

        var reminders = await db.PplWorkoutReminders.Where(reminder => allowedIds.Contains(reminder.DayTemplateId))
            .ToDictionaryAsync(reminder => reminder.DayTemplateId);
        foreach (var edit in edits)
        {
            if (!reminders.TryGetValue(edit.DayTemplateId, out var reminder))
            {
                reminder = new PplWorkoutReminder { DayTemplateId = edit.DayTemplateId };
                db.PplWorkoutReminders.Add(reminder);
            }
            if (reminder.Day == edit.Day && reminder.Time == edit.Time && reminder.TimeZoneId == timeZoneId)
                continue;

            reminder.Day = edit.Day;
            reminder.Time = edit.Time;
            reminder.TimeZoneId = timeZoneId;
            reminder.Version = Guid.NewGuid();
        }
        await db.SaveChangesAsync();
    }

    public async Task<bool> ChangeTodayAsync(int dayTemplateId, bool keepReminding)
    {
        var userId = await currentUser.GetUserIdAsync();
        return await ChangeAsync(reminder => reminder.DayTemplateId == dayTemplateId
            && reminder.DayTemplate.Program.UserId == userId, keepReminding, requireOccurrence: false, default);
    }

    public Task<bool> ChangeFromPushAsync(Guid occurrenceId, bool keepReminding, CancellationToken cancellationToken) =>
        ChangeAsync(reminder => reminder.OccurrenceId == occurrenceId, keepReminding, requireOccurrence: true, cancellationToken);

    private async Task<bool> ChangeAsync(Expression<Func<PplWorkoutReminder, bool>> match,
        bool keepReminding, bool requireOccurrence, CancellationToken cancellationToken)
    {
        // A click can arrive while a background worker is claiming the next send.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var reminder = await db.PplWorkoutReminders.Where(match)
                .SingleOrDefaultAsync(reminder => reminder.DayTemplate.Program.IsActive, cancellationToken);
            if (reminder is null) return false;

            var local = reminder.LocalTime(clock.GetUtcNow().UtcDateTime);
            var date = DateOnly.FromDateTime(local);
            if (local.DayOfWeek != reminder.Day || (requireOccurrence && reminder.ReminderDate != date))
                return false;

            reminder.StartOccurrence(date);
            if (reminder.Dismissed) return true;

            reminder.Dismissed = !keepReminding;
            reminder.KeepReminding = keepReminding;
            reminder.Version = Guid.NewGuid();
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Reapply the action against the latest occurrence state.
            }
        }
        return false;
    }
}
