using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using FiveThreeOneTracker.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FiveThreeOneTracker.Tests;

public sealed class ExerciseLibraryTests
{
    [Fact]
    public async Task CustomMachinesAndSelectionsSurviveReloadPerUser()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var services = new ServiceCollection()
            .AddDbContextFactory<AppDbContext>(options => options.UseSqlite(connection)
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)))
            .BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261210213324_AddEquipmentLoadingPresets");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "AspNetUsers" ("Id", "GymEquipment", "EmailConfirmed", "PhoneNumberConfirmed",
                "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "IsEnabled")
            VALUES ('a', 'Barbell;Cable station', FALSE, FALSE, FALSE, FALSE, 0, TRUE)
            """);
        await migrator.MigrateAsync();
        db.Users.Add(new ApplicationUser { Id = "b" });
        await db.SaveChangesAsync();

        GymEquipmentService Open(string id) => new(factory, new TestCurrentUserService(id));
        var original = (await Open("a").GetAsync())!;
        await Open("a").SaveAsync(new GymEquipmentProfile([.. original.Equipment, "  Lever Row  ", "lever row"]));
        await Open("b").SaveAsync(new GymEquipmentProfile(["Leg press machine"]));
        var saved = (await Open("a").GetAsync())!;
        Assert.True(saved.CanPerform("barbell, cable, Lever row"));
        Assert.Single(saved.CustomMachines);
        Assert.False(saved.CanPerform("Leg press machine"));
        Assert.Equal(GymExerciseAvailability.Unknown, (await Open("b").GetAsync())!.Check("Lever Row"));
        await Open("a").SaveAsync(new GymEquipmentProfile(["Barbell"], saved.CustomMachines));
        var uncheckedMachine = (await Open("a").GetAsync())!;
        Assert.Equal(GymExerciseAvailability.MissingEquipment, uncheckedMachine.Check("Lever Row"));
        Assert.False(uncheckedMachine.CanPerform("Cable"));
        await Open("a").SaveAsync(null);
        Assert.Null(await Open("a").GetAsync());
        Assert.Single((await Open("a").GetSettingsAsync()).Profile.CustomMachines);
        await Open("a").SaveSettingsAsync(new GymEquipmentProfile([]), false);
        Assert.Empty((await Open("a").GetSettingsAsync()).Profile.CustomMachines);
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("machine;barbell")]
    [InlineData("Leg press, rack")]
    [InlineData("Cable or pulley")]
    [InlineData("Harness optional")]
    [InlineData("CHEST-SUPPORTED ROW MACHINE")]
    public void InvalidMachineNamesAreRejected(string name) =>
        Assert.Throws<ArgumentException>(() => GymEquipmentProfile.ValidateMachineName(name));

    [Fact]
    public async Task ExerciseDefaultsArePrivateValidatedAndCanBeCleared()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Users.AddRange(new ApplicationUser { Id = "a" }, new ApplicationUser { Id = "b" });
        await db.SaveChangesAsync();
        var a = new ExerciseLibraryService(db, new TestCurrentUserService("a"));
        var b = new ExerciseLibraryService(db, new TestCurrentUserService("b"));
        var custom = await a.CreateCustomExerciseAsync("Custom row", MuscleGroup.Back, "", "Lever Row", "", "Grip 1");
        await Assert.ThrowsAsync<ArgumentException>(() => b.SaveDefaultsAsync(custom.Id, 4, 6, 10, true));
        await Assert.ThrowsAsync<ArgumentException>(() => a.SaveDefaultsAsync(-1, 0, 6, 10, true));
        await Assert.ThrowsAsync<ArgumentException>(() => a.SaveDefaultsAsync(-1, 21, 6, 10, true));
        await Assert.ThrowsAsync<ArgumentException>(() => a.SaveDefaultsAsync(-1, 3, 12, 8, true));
        await Assert.ThrowsAsync<ArgumentException>(() => a.SaveDefaultsAsync(-1, 3, 0, 8, true));
        await Assert.ThrowsAsync<ArgumentException>(() => a.SaveDefaultsAsync(-1, 3, 8, 101, true));
        await a.SaveDefaultsAsync(-1, 5, 5, 5, false);
        await b.SaveDefaultsAsync(-1, 2, 10, 15, false);
        db.ChangeTracker.Clear();
        Assert.Equal(5, (await a.GetExerciseAsync(-1))!.ExerciseDefaults.Single().Sets);
        Assert.Equal(2, (await b.GetExercisesAsync()).Single(e => e.Id == -1).ExerciseDefaults.Single().Sets);
        await a.ClearDefaultsAsync(-1);
        Assert.Empty((await a.GetExerciseAsync(-1))!.ExerciseDefaults);
        Assert.Equal(2, (await b.GetExerciseAsync(-1))!.ExerciseDefaults.Single().Sets);
    }

    [Fact]
    public async Task GymEquipmentIsPrivateAndAnEmptyProfileStillMatchesBodyweightExercises()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var services = new ServiceCollection()
            .AddDbContextFactory<AppDbContext>(options => options.UseSqlite(connection))
            .BuildServiceProvider();
        var dbFactory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        db.Users.AddRange(new ApplicationUser { Id = "home" }, new ApplicationUser { Id = "commercial" });
        await db.SaveChangesAsync();

        var homeGym = new GymEquipmentService(dbFactory, new TestCurrentUserService("home"));
        var commercialGym = new GymEquipmentService(dbFactory, new TestCurrentUserService("commercial"));
        await homeGym.SaveAsync(new GymEquipmentProfile(["Dumbbells", "Flat bench", "Chest supported row machine"]));

        var profile = Assert.IsType<GymEquipmentProfile>(await homeGym.GetAsync());
        Assert.True(profile.CanPerform("Dumbbell, flat bench"));
        Assert.True(profile.CanPerform("Dumbbell or kettlebell"));
        Assert.True(profile.CanPerform("Bench or box, dumbbells optional"));
        Assert.True(profile.CanPerform("Chest Supported Row Machine"));
        Assert.True(profile.CanPerform("Chest-Supported Row Machine"));
        Assert.False(profile.CanPerform("T-bar row machine"));
        Assert.False(profile.CanPerform("Dumbbell, incline bench"));
        Assert.False(profile.CanPerform("Barbell, flat bench, rack"));
        Assert.Equal(GymExerciseAvailability.Unknown, profile.Check("Custom machine"));
        Assert.Null(await commercialGym.GetAsync());

        await homeGym.SaveAsync(new GymEquipmentProfile([]));
        await commercialGym.SaveAsync(new GymEquipmentProfile(GymEquipmentProfile.Options));
        var bodyweight = Assert.IsType<GymEquipmentProfile>(await homeGym.GetAsync());
        Assert.True(bodyweight.CanPerform("Bodyweight or dumbbells"));
        Assert.False(bodyweight.CanPerform("Pull-up bar"));
        Assert.Equal(GymExerciseAvailability.MissingEquipment, bodyweight.Check("Chest Supported Row Machine"));
        Assert.True((await commercialGym.GetAsync())!.CanPerform("Lat pulldown station, close-grip handle"));
        Assert.False(new GymEquipmentProfile(["Cable station"]).CanPerform("Cable, rope attachment"));
        Assert.False(new GymEquipmentProfile(["Cable station"]).CanPerform("Lat pulldown station"));

        await homeGym.SaveAsync(null);
        Assert.Null(await homeGym.GetAsync());
    }

    [Fact]
    public async Task LibrarySearchFiltersAndCustomExercisesArePrivateToTheirOwner()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Users.AddRange(
            new ApplicationUser { Id = "owner", UserName = "owner", NormalizedUserName = "OWNER" },
            new ApplicationUser { Id = "other", UserName = "other", NormalizedUserName = "OTHER" });
        await context.SaveChangesAsync();

        var ownerService = new ExerciseLibraryService(context, new TestCurrentUserService("owner"));
        var otherService = new ExerciseLibraryService(context, new TestCurrentUserService("other"));
        var custom = await ownerService.CreateCustomExerciseAsync(
            "Cable Y Raise", MuscleGroup.Shoulders, "Traps", "Cable", "Shoulder isolation", "Raise the handles in a controlled Y path.");

        var ownerExercises = await ownerService.GetExercisesAsync(search: "cable", muscle: MuscleGroup.Shoulders, equipment: "Cable");
        var otherExercises = await otherService.GetExercisesAsync();

        Assert.Contains(ownerExercises, exercise => exercise.Id == custom.Id);
        Assert.DoesNotContain(ownerExercises, exercise => exercise.Name == "Cable Fly");
        Assert.DoesNotContain(otherExercises, exercise => exercise.Id == custom.Id);
        Assert.Null(await otherService.GetExerciseAsync(custom.Id));
        Assert.NotNull(await ownerService.GetExerciseAsync(custom.Id));
        Assert.Contains(otherExercises, exercise => exercise.Name == "Cable Fly");
    }

    [Fact]
    public async Task HelpVideoUpdatesArePrivateAndCanBeReplacedOrReset()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Users.AddRange(new ApplicationUser { Id = "owner" }, new ApplicationUser { Id = "other" });
        await context.SaveChangesAsync();

        var owner = new ExerciseLibraryService(context, new TestCurrentUserService("owner"));
        var other = new ExerciseLibraryService(context, new TestCurrentUserService("other"));
        const int benchPressId = -1;
        var defaultUrl = ExerciseHelpVideoLinks.GetWatchUrl((await owner.GetExerciseAsync(benchPressId))!);
        Assert.NotNull(defaultUrl);

        await owner.UpdateHelpVideoAsync(benchPressId, "https://youtu.be/CayG6UYqL8g?si=share");
        Assert.Equal("https://www.youtube.com/watch?v=CayG6UYqL8g",
            ExerciseHelpVideoLinks.GetWatchUrl((await owner.GetExerciseAsync(benchPressId))!));
        Assert.Equal(defaultUrl, ExerciseHelpVideoLinks.GetWatchUrl((await other.GetExerciseAsync(benchPressId))!));

        await owner.UpdateHelpVideoAsync(benchPressId, "https://www.youtube.com/shorts/3VcKaXpzqRo");
        Assert.Equal("https://www.youtube.com/watch?v=3VcKaXpzqRo",
            ExerciseHelpVideoLinks.GetWatchUrl((await owner.GetExercisesAsync(search: "Barbell Bench Press"))
                .Single(exercise => exercise.Id == benchPressId)));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            owner.UpdateHelpVideoAsync(benchPressId, "https://www.youtube.com.example.org/watch?v=CayG6UYqL8g"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            owner.UpdateHelpVideoAsync(benchPressId, "https://www.youtube.com/results?search_query=bench"));
        await owner.UpdateHelpVideoAsync(benchPressId, null);
        Assert.Equal(defaultUrl, ExerciseHelpVideoLinks.GetWatchUrl((await owner.GetExerciseAsync(benchPressId))!));

        var custom = await owner.CreateCustomExerciseAsync(
            "Private Bench Press", MuscleGroup.Chest, "Triceps", "Barbell", "Horizontal push", "Press.",
            "https://m.youtube.com/watch?v=CayG6UYqL8g");
        Assert.Equal("https://www.youtube.com/watch?v=CayG6UYqL8g",
            ExerciseHelpVideoLinks.GetWatchUrl((await owner.GetExerciseAsync(custom.Id))!));
        await Assert.ThrowsAsync<ArgumentException>(() => other.UpdateHelpVideoAsync(custom.Id, "https://youtu.be/hWbUlkb5Ms4"));
        await owner.UpdateHelpVideoAsync(custom.Id, null);
        Assert.Null(ExerciseHelpVideoLinks.GetWatchUrl((await owner.GetExerciseAsync(custom.Id))!));
        Assert.Contains("Private%20Bench%20Press", ExerciseHelpVideoLinks.GetSearchUrl(custom));
    }

    [Fact]
    public async Task PplWorkoutCanSelectCatalogExerciseAndGeneratedSessionKeepsNameSnapshot()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Users.Add(new ApplicationUser { Id = "owner", UserName = "owner", NormalizedUserName = "OWNER" });
        await context.SaveChangesAsync();

        var user = new TestCurrentUserService("owner");
        var calculator = new WeightCalculator();
        var programService = new PplProgramService(
            context, user, new EstimatedStrengthService(context, calculator), calculator);
        var libraryService = new ExerciseLibraryService(context, user);
        var program = await programService.CreateProgramAsync("Library PPL", 3);
        var defaultDays = await programService.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        var custom = await libraryService.CreateCustomExerciseAsync(
            "Private Pec Fly", MuscleGroup.Chest, "Shoulders", "Cable", "Horizontal adduction", "Bring the handles together with control.");
        var drafts = defaultDays.Select((day, dayIndex) => new PplWorkoutDayDraft(
            day.Id,
            day.Name,
            day.ExerciseSlots.OrderBy(slot => slot.OrderInDay).Select((slot, slotIndex) =>
            {
                var useCustom = dayIndex == 0 && slotIndex == 0;
                return new PplWorkoutExerciseDraft(
                    slot.Id,
                    useCustom ? custom.Name : slot.ExerciseName,
                    useCustom ? custom.PrimaryMuscle : slot.MuscleGroup,
                    slot.TargetSets,
                    slot.RepsMin,
                    slot.RepsMax,
                    slot.IsBodyweight,
                    slot.ProgressionIncrement,
                    slot.StartingWeight,
                    slot.CurrentWeight,
                    useCustom ? custom.Id : slot.ExerciseDefinitionId);
            }).ToList())).ToList();

        await programService.ConfigureWeekWorkoutsAsync(program.Id, 1, drafts);
        var configured = await programService.GetWeekWorkoutTemplatesAsync(program.Id, 1);
        var selectedSlot = configured[0].ExerciseSlots.OrderBy(slot => slot.OrderInDay).First();
        Assert.Equal(custom.Id, selectedSlot.ExerciseDefinitionId);
        Assert.Equal(custom.Name, selectedSlot.ExerciseName);

        var session = await programService.GetOrCreateNextSessionAsync(program.Id);
        var sessionExercise = await context.PplSessionExercises
            .SingleAsync(exercise => exercise.PplSessionId == session.Id && exercise.PplExerciseSlotId == selectedSlot.Id);
        selectedSlot.ExerciseName = "Renamed later";
        await context.SaveChangesAsync();

        Assert.Equal(custom.Name, sessionExercise.ExerciseName);
    }

    [Fact]
    public async Task MigrationsCreateCuratedExerciseCatalog()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;

        await using var context = new AppDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261011152626_AddPplWeeklyWorkoutTemplates");

        await InsertLegacyPplProgramAsync(context);
        var day = new PplDayTemplate
        {
            PplProgramId = LegacyProgramId,
            DayType = PplDayType.Push,
            OrderInWeek = 1,
            Name = "Legacy Push"
        };
        context.PplDayTemplates.Add(day);
        await context.SaveChangesAsync();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PplExerciseSlots"
                ("PplDayTemplateId", "OrderInDay", "ExerciseName", "MuscleGroup", "TargetSets",
                 "RepsMin", "RepsMax", "UsePercentageOfTm", "TmPercentage", "LiftId",
                 "StartingWeight", "CurrentWeight", "ProgressionIncrement", "IsBodyweight")
            VALUES
                ({day.Id}, 1, 'Barbell Bench Press', 'Chest', 3, 8, 12, 0, 0, NULL,
                 NULL, NULL, 5, 0),
                ({day.Id}, 2, 'DB Shoulder Press', 'Shoulders', 3, 8, 12, 0, 0, NULL,
                 NULL, NULL, 5, 0)
            """);

        await migrator.MigrateAsync();

        var catalog = await new ExerciseLibraryService(context, new TestCurrentUserService("owner")).GetExercisesAsync();
        Assert.Equal(77, catalog.Count(exercise => exercise.UserId == null));
        var fullGym = new GymEquipmentProfile(GymEquipmentProfile.Options);
        Assert.All(catalog, exercise => Assert.True(fullGym.CanPerform(exercise.Equipment), exercise.Name));
        Assert.Equal("Barbell, flat bench, rack", catalog.Single(exercise => exercise.Id == -1).Equipment);
        Assert.All(catalog.Where(exercise => exercise.UserId == null), exercise =>
            Assert.StartsWith("https://www.youtube.com/watch?v=", ExerciseHelpVideoLinks.GetWatchUrl(exercise)));
        var legacySlots = await context.PplExerciseSlots.OrderBy(slot => slot.OrderInDay).ToListAsync();
        Assert.Equal("Barbell Bench Press", legacySlots[0].ExerciseName);
        Assert.Equal(-1, legacySlots[0].ExerciseDefinitionId);
        Assert.Equal("DB Shoulder Press", legacySlots[1].ExerciseName);
        Assert.Equal(-37, legacySlots[1].ExerciseDefinitionId);
        var migrations = await context.Database.GetAppliedMigrationsAsync();
        Assert.Contains(migrations, migration => migration.EndsWith("_AddExerciseLibrary", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MergeMigrationRepointsDuplicateSlotsAndLinksAccessoriesWithoutTouchingHistory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;

        await using var context = new AppDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261027211549_AddPplExerciseBars");

        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO "AspNetUsers" ("Id", "UserName", "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "IsEnabled")
            VALUES ('owner', 'owner', 0, 0, 0, 0, 0, 1), ('other', 'other', 0, 0, 0, 0, 0, 1);
            INSERT INTO "ExerciseDefinitions" ("Id", "Name", "PrimaryMuscle", "SecondaryMuscles", "Equipment", "MovementType", "Instructions", "UserId")
            VALUES (500, 'Sled Push', 'Quads', '', '', '', 'Push it.', 'owner');
            INSERT INTO "Accessories" ("Id", "Name", "Category", "IsActive", "UserId")
            VALUES (100, 'Face Pull', 'Strength', 1, 'owner'),
                   (101, 'sled push', 'Strength', 1, 'owner'),
                   (102, 'Sled Push', 'Strength', 1, 'other'),
                   (103, 'Lat Pulldown', 'Strength', 1, 'owner'),
                   (104, 'Zercher Carry Thing', 'Strength', 1, 'owner'),
                   (105, 'Rowing', 'Cardio', 1, 'owner');
            """);
        await InsertLegacyPplProgramAsync(context);
        var day = new PplDayTemplate { PplProgramId = LegacyProgramId, DayType = PplDayType.Pull, OrderInWeek = 1, Name = "Pull" };
        day.ExerciseSlots.Add(new PplExerciseSlot { OrderInDay = 1, ExerciseName = "Face Pull", ExerciseDefinitionId = -33 });
        day.ExerciseSlots.Add(new PplExerciseSlot { OrderInDay = 2, ExerciseName = "Seated Cable Row", ExerciseDefinitionId = -55 });
        context.PplDayTemplates.Add(day);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await migrator.MigrateAsync();

        var slots = await context.PplExerciseSlots.AsNoTracking().OrderBy(slot => slot.OrderInDay).ToListAsync();
        Assert.Equal(("Face Pull", (int?)-13), (slots[0].ExerciseName, slots[0].ExerciseDefinitionId));
        Assert.Equal(("Seated Cable Row", (int?)-10), (slots[1].ExerciseName, slots[1].ExerciseDefinitionId));

        var links = await context.Accessories.AsNoTracking()
            .Where(accessory => accessory.Id >= 100 || accessory.Id <= 4)
            .ToDictionaryAsync(accessory => accessory.Id, accessory => accessory.ExerciseDefinitionId);
        Assert.Equal(-13, links[4]);
        Assert.Equal(-13, links[100]);
        Assert.Equal(500, links[101]);
        Assert.Null(links[102]);
        Assert.NotNull(links[103]);
        Assert.Null(links[104]);
        Assert.Null(links[105]);
        Assert.Equal("Face Pull", (await context.Accessories.AsNoTracking().SingleAsync(a => a.Id == 100)).Name);
    }
    private const int LegacyProgramId = 1;

    // Raw SQL so the insert does not depend on PplProgram columns added by later migrations.
    private static Task InsertLegacyPplProgramAsync(AppDbContext context) =>
        context.Database.ExecuteSqlRawAsync("""
            INSERT INTO "PplPrograms" ("Id", "Name", "CreatedAt", "DaysPerWeek", "IsActive")
            VALUES (1, 'Legacy PPL', '2026-01-01 00:00:00', 3, 1);
            """);

    private sealed class TestCurrentUserService(string userId) : ICurrentUserService
    {
        public Task<string> GetUserIdAsync() => Task.FromResult(userId);
        public Task<string?> GetUserIdOrNullAsync() => Task.FromResult<string?>(userId);
    }
}
