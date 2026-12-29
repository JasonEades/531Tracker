using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public interface IExerciseLibraryService
{
    Task<List<ExerciseDefinition>> GetExercisesAsync(string? search = null, MuscleGroup? muscle = null, string? equipment = null);
    Task<ExerciseDefinition?> GetExerciseAsync(int id);
    Task UpdateHelpVideoAsync(int id, string? youtubeUrl);
    Task SaveDefaultsAsync(int id, int sets, int repsMin, int repsMax, bool updateActivePlan);
    Task ClearDefaultsAsync(int id);
    Task<ExerciseDefinition> CreateCustomExerciseAsync(
        string name,
        MuscleGroup primaryMuscle,
        string secondaryMuscles,
        string equipment,
        string movementType,
        string instructions,
        string? youtubeUrl = null);
}

public sealed class ExerciseLibraryService(AppDbContext db, ICurrentUserService userContext) : IExerciseLibraryService
{
    public async Task<List<ExerciseDefinition>> GetExercisesAsync(
        string? search = null,
        MuscleGroup? muscle = null,
        string? equipment = null)
    {
        var userId = await userContext.GetUserIdAsync();
        var query = VisibleExercises(userId);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(exercise =>
                exercise.Name.ToLower().Contains(term)
                || exercise.SecondaryMuscles.ToLower().Contains(term)
                || exercise.Equipment.ToLower().Contains(term)
                || exercise.MovementType.ToLower().Contains(term));
        }

        if (muscle is not null)
            query = query.Where(exercise => exercise.PrimaryMuscle == muscle);
        if (!string.IsNullOrWhiteSpace(equipment))
            query = query.Where(exercise => exercise.Equipment == equipment);

        return await query.OrderBy(exercise => exercise.Name).ToListAsync();
    }

    public async Task<ExerciseDefinition?> GetExerciseAsync(int id)
    {
        var userId = await userContext.GetUserIdAsync();
        return await VisibleExercises(userId).FirstOrDefaultAsync(exercise => exercise.Id == id);
    }

    public async Task SaveDefaultsAsync(int id, int sets, int repsMin, int repsMax, bool updateActivePlan)
    {
        if (sets is < 1 or > 20 || repsMin < 1 || repsMax < repsMin || repsMax > PplSessionService.MaxReps)
            throw new ArgumentException("Enter 1–20 sets and 1–100 reps with the minimum no higher than the maximum.");

        var userId = await userContext.GetUserIdAsync();
        if (!await VisibleExercises(userId).AnyAsync(e => e.Id == id))
            throw new ArgumentException("Exercise not found.");

        var target = await db.ExerciseDefaults.FindAsync(userId, id);
        if (target is null)
        {
            target = new ExerciseDefault { UserId = userId, ExerciseDefinitionId = id };
            db.ExerciseDefaults.Add(target);
        }
        target.Sets = sets;
        target.RepsMin = repsMin;
        target.RepsMax = repsMax;

        if (updateActivePlan)
        {
            var slots = await db.PplExerciseSlots
                .Where(s => s.ExerciseDefinitionId == id && s.DayTemplate.WeekNumber == null
                    && s.DayTemplate.Program.IsActive && s.DayTemplate.Program.UserId == userId)
                .ToListAsync();
            var ids = slots.Select(s => s.Id).ToList();
            var untouched = await db.PplSessionExercises.Include(e => e.Sets)
                .Where(e => e.PplExerciseSlotId != null && ids.Contains(e.PplExerciseSlotId.Value)
                    && e.Session.Program.UserId == userId && e.Session.Status == WorkoutStatus.NotStarted
                    && e.ExerciseName == e.ExerciseSlot!.ExerciseName
                    && !e.Sets.Any(s => s.IsCompleted || s.IsExtraVolume || s.ActualWeight != null || s.ActualReps != null))
                .ToListAsync();
            foreach (var slot in slots) target.ApplyTo(slot);
            foreach (var exercise in untouched) target.ApplyTo(exercise);
        }
        await db.SaveChangesAsync();
    }

    public async Task ClearDefaultsAsync(int id)
    {
        var userId = await userContext.GetUserIdAsync();
        if (await db.ExerciseDefaults.FindAsync(userId, id) is { } target)
        {
            db.ExerciseDefaults.Remove(target);
            await db.SaveChangesAsync();
        }
    }

    public async Task UpdateHelpVideoAsync(int id, string? youtubeUrl)
    {
        var userId = await userContext.GetUserIdAsync();
        if (!await db.ExerciseDefinitions.AnyAsync(exercise =>
            exercise.Id == id && (exercise.UserId == null || exercise.UserId == userId)))
            throw new ArgumentException("Exercise not found.");

        if (youtubeUrl is null)
        {
            await db.ExerciseHelpVideoOverrides
                .Where(video => video.UserId == userId && video.ExerciseDefinitionId == id)
                .ExecuteDeleteAsync();
            return;
        }

        var videoId = ExerciseHelpVideoLinks.ParseVideoId(youtubeUrl);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ExerciseHelpVideoOverrides" ("UserId", "ExerciseDefinitionId", "VideoId")
            VALUES ({userId}, {id}, {videoId})
            ON CONFLICT ("UserId", "ExerciseDefinitionId") DO UPDATE SET "VideoId" = excluded."VideoId"
            """);
    }

    public async Task<ExerciseDefinition> CreateCustomExerciseAsync(
        string name,
        MuscleGroup primaryMuscle,
        string secondaryMuscles,
        string equipment,
        string movementType,
        string instructions,
        string? youtubeUrl = null)
    {
        var userId = await userContext.GetUserIdAsync();
        name = name.Trim();
        secondaryMuscles = secondaryMuscles.Trim();
        equipment = equipment.Trim();
        movementType = movementType.Trim();
        instructions = instructions.Trim();

        if (name.Length is < 1 or > 100
            || secondaryMuscles.Length > 200
            || equipment.Length > 100
            || movementType.Length > 60
            || instructions.Length is < 1 or > 2000
            || !Enum.IsDefined(primaryMuscle))
            throw new ArgumentException("Enter an exercise name, valid muscle group, and instructions within the listed limits.");

        var exercise = new ExerciseDefinition
        {
            Name = name,
            PrimaryMuscle = primaryMuscle,
            SecondaryMuscles = secondaryMuscles,
            Equipment = equipment,
            MovementType = movementType,
            Instructions = instructions,
            UserId = userId
        };
        if (!string.IsNullOrWhiteSpace(youtubeUrl))
        {
            exercise.HelpVideoOverrides.Add(new ExerciseHelpVideoOverride
            {
                UserId = userId,
                VideoId = ExerciseHelpVideoLinks.ParseVideoId(youtubeUrl)
            });
        }
        db.ExerciseDefinitions.Add(exercise);
        await db.SaveChangesAsync();
        return exercise;
    }

    private IQueryable<ExerciseDefinition> VisibleExercises(string userId) => db.ExerciseDefinitions
        .AsNoTracking()
        .Where(exercise => exercise.UserId == null || exercise.UserId == userId)
        .Include(exercise => exercise.ExerciseDefaults.Where(d => d.UserId == userId))
        .AsSplitQuery()
        .Include(exercise => exercise.HelpVideoOverrides.Where(video => video.UserId == userId));
}
