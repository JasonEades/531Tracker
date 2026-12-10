using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public interface IPlateCalculatorService
{
    Task<UserEquipment> GetEquipmentAsync();
    Task UpdatePlateAsync(int plateId, int pairs);
    Task<List<PlateLoadingResult>> CalculatePlates(double targetWeight, double? barWeightOverride = null);

    Task<List<Bar>> GetBarsAsync();
    Task<Bar> GetDefaultBarAsync();
    Task<Bar> AddBarAsync(string name, double weight);
    Task UpdateBarAsync(int barId, string name, double weight);
    Task DeleteBarAsync(int barId);
    Task SetDefaultBarAsync(int barId);
}

public class PlateLoadingResult
{
    public double PlateWeight { get; set; }
    public int CountPerSide { get; set; }
}

public class PlateCalculatorService(AppDbContext db, ICurrentUserService userContext) : IPlateCalculatorService
{
    private static readonly double[] DefaultPlateSizes = [45, 35, 25, 15, 10, 5, 2.5];
    private static readonly Dictionary<double, int> DefaultPairs = new()
    {
        [45] = 4, [35] = 2, [25] = 4, [15] = 2, [10] = 4, [5] = 4, [2.5] = 2
    };
    private static readonly (LoadingType Type, string Name)[] EquipmentPresets =
    [
        (LoadingType.Dumbbell, "Dumbell"),
        (LoadingType.TwoHornMachine, "Machine - 0lbs - 2 weight horns"),
        (LoadingType.OneHornMachine, "Machine - 0lbs - 1 weight horn")
    ];

    public async Task<UserEquipment> GetEquipmentAsync()
    {
        var userId = await userContext.GetUserIdAsync();
        var equipment = await db.UserEquipment
            .Include(e => e.Plates.OrderByDescending(p => p.Weight))
            .FirstOrDefaultAsync(e => e.UserId == userId);

        if (equipment is null)
        {
            equipment = new UserEquipment { UserId = userId };
            db.UserEquipment.Add(equipment);
            await db.SaveChangesAsync();

            var defaultPlates = DefaultPlateSizes.Select(w => new PlateInventory
            {
                UserEquipmentId = equipment.Id,
                Weight = w,
                PairsAvailable = DefaultPairs[w]
            }).ToList();

            db.PlateInventory.AddRange(defaultPlates);
            await db.SaveChangesAsync();

            equipment.Plates = defaultPlates;
        }
        else
        {
            var existingWeights = equipment.Plates.Select(p => p.Weight).ToHashSet();
            var missing = DefaultPlateSizes.Where(w => !existingWeights.Contains(w)).ToList();

            if (missing.Count > 0)
            {
                foreach (var w in missing)
                {
                    var plate = new PlateInventory
                    {
                        UserEquipmentId = equipment.Id,
                        Weight = w,
                        PairsAvailable = 0
                    };
                    db.PlateInventory.Add(plate);
                    equipment.Plates.Add(plate);
                }
                await db.SaveChangesAsync();
            }
        }

        return equipment;
    }

    public async Task UpdatePlateAsync(int plateId, int pairs)
    {
        var userId = await userContext.GetUserIdAsync();
        var plate = await db.PlateInventory
            .Include(p => p.UserEquipment)
            .FirstOrDefaultAsync(p => p.Id == plateId && p.UserEquipment.UserId == userId);
        if (plate is not null)
        {
            plate.PairsAvailable = Math.Max(0, pairs);
            await db.SaveChangesAsync();
        }
    }

    public async Task<List<Bar>> GetBarsAsync() => await GetBarsForUserAsync(db, await userContext.GetUserIdAsync());

    internal static async Task<List<Bar>> GetBarsForUserAsync(AppDbContext db, string userId)
    {
        var userBars = db.Bars.Where(b => b.UserId == userId)
            .OrderBy(b => b.LoadingType).ThenByDescending(b => b.IsDefault).ThenBy(b => b.Weight).ThenBy(b => b.Id);
        var bars = await userBars.ToListAsync();

        if (bars.All(b => b.IsPreset))
        {
            var defaultBar = new Bar { UserId = userId, Name = "Standard Olympic", Weight = 45, IsDefault = true };
            db.Bars.Add(defaultBar);
            await db.SaveChangesAsync();
            bars.Insert(0, defaultBar);
        }

        var missingPresets = EquipmentPresets.Where(preset => bars.All(b => b.LoadingType != preset.Type)).ToList();
        foreach (var (type, name) in missingPresets)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Bars" ("UserId", "Name", "Weight", "IsDefault", "LoadingType")
                VALUES ({userId}, {name}, 0, FALSE, {(int)type})
                ON CONFLICT ("UserId", "LoadingType") WHERE "LoadingType" <> 0 DO NOTHING
                """);
        }

        return missingPresets.Count > 0 ? await userBars.ToListAsync() : bars;
    }

    public async Task<Bar> GetDefaultBarAsync()
    {
        var bars = await GetBarsAsync();
        return bars.FirstOrDefault(b => b.IsDefault) ?? bars[0];
    }

    public async Task<Bar> AddBarAsync(string name, double weight)
    {
        var userId = await userContext.GetUserIdAsync();
        var hasAny = await db.Bars.AnyAsync(b => b.UserId == userId && b.LoadingType == LoadingType.Barbell);
        var bar = new Bar { UserId = userId, Name = name, Weight = weight, IsDefault = !hasAny };
        db.Bars.Add(bar);
        await db.SaveChangesAsync();
        return bar;
    }

    public async Task UpdateBarAsync(int barId, string name, double weight)
    {
        var userId = await userContext.GetUserIdAsync();
        var bar = await db.Bars
            .FirstOrDefaultAsync(b => b.Id == barId && b.UserId == userId && b.LoadingType == LoadingType.Barbell);
        if (bar is not null)
        {
            bar.Name = name;
            bar.Weight = weight;
            await db.SaveChangesAsync();
        }
    }

    public async Task DeleteBarAsync(int barId)
    {
        var userId = await userContext.GetUserIdAsync();
        var bar = await db.Bars
            .FirstOrDefaultAsync(b => b.Id == barId && b.UserId == userId && b.LoadingType == LoadingType.Barbell);
        if (bar is null) return;

        var wasDefault = bar.IsDefault;
        db.Bars.Remove(bar);
        await db.SaveChangesAsync();

        if (wasDefault)
        {
            var remaining = await db.Bars.Where(b => b.UserId == userId && b.LoadingType == LoadingType.Barbell)
                .OrderBy(b => b.Id).FirstOrDefaultAsync();
            if (remaining is not null)
            {
                remaining.IsDefault = true;
                await db.SaveChangesAsync();
            }
        }
    }

    public async Task SetDefaultBarAsync(int barId)
    {
        var userId = await userContext.GetUserIdAsync();
        var requestedBar = await db.Bars
            .FirstOrDefaultAsync(b => b.Id == barId && b.UserId == userId && b.LoadingType == LoadingType.Barbell);
        if (requestedBar is null) return;

        var bars = await db.Bars.Where(b => b.UserId == userId && b.LoadingType == LoadingType.Barbell).ToListAsync();
        foreach (var bar in bars)
            bar.IsDefault = bar.Id == requestedBar.Id;
        await db.SaveChangesAsync();
    }

    public async Task<List<PlateLoadingResult>> CalculatePlates(double targetWeight, double? barWeightOverride = null)
    {
        var equipment = await GetEquipmentAsync();
        var barWeight = barWeightOverride ?? (await GetDefaultBarAsync()).Weight;
        return CalculatePlates(targetWeight, barWeight, equipment.Plates);
    }

    public static List<PlateLoadingResult> CalculatePlates(double targetWeight, double barWeight, IEnumerable<PlateInventory> inventory)
        => CalculatePlates(targetWeight, new Bar { Weight = barWeight }, inventory);

    public static List<PlateLoadingResult> CalculatePlates(double targetWeight, Bar bar, IEnumerable<PlateInventory> inventory)
    {
        var results = new List<PlateLoadingResult>();

        var sides = bar.LoadingSides;
        var remaining = targetWeight - bar.Weight;
        if (sides == 0 || remaining <= 0 || !double.IsFinite(remaining))
            return results;

        var perSide = remaining / sides;

        foreach (var plate in inventory.OrderByDescending(p => p.Weight))
        {
            if (plate.PairsAvailable <= 0 || plate.Weight <= 0 || plate.Weight > perSide)
                continue;

            var available = plate.PairsAvailable * 2L / sides;
            var count = (int)Math.Min(perSide / plate.Weight, Math.Min(available, int.MaxValue));

            if (count > 0)
            {
                results.Add(new PlateLoadingResult
                {
                    PlateWeight = plate.Weight,
                    CountPerSide = count
                });
                perSide -= count * plate.Weight;
            }
        }

        return results;
    }

    public static double GetLoadedWeight(Bar bar, IEnumerable<PlateLoadingResult> plates)
        => bar.Weight + bar.LoadingSides * plates.Sum(plate => plate.PlateWeight * plate.CountPerSide);
}
