using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public sealed class GymEquipmentService(IDbContextFactory<AppDbContext> dbFactory, ICurrentUserService userContext)
{
    public async Task<GymEquipmentProfile?> GetAsync()
    {
        var (profile, enabled) = await GetSettingsAsync();
        return enabled ? profile : null;
    }

    public async Task<(GymEquipmentProfile Profile, bool Enabled)> GetSettingsAsync()
    {
        var userId = await userContext.GetUserIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var settings = await db.Users.AsNoTracking().Where(user => user.Id == userId)
            .Select(user => new { user.GymEquipment, user.CustomGymMachines }).SingleAsync();
        static string[] Read(string? list) =>
            list?.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
        return (new GymEquipmentProfile(Read(settings.GymEquipment), Read(settings.CustomGymMachines)),
            settings.GymEquipment is not null);
    }

    public Task SaveAsync(GymEquipmentProfile? profile) => SaveSettingsAsync(profile, profile is not null);

    public async Task SaveSettingsAsync(GymEquipmentProfile? profile, bool enabled)
    {
        var userId = await userContext.GetUserIdAsync();
        var equipment = !enabled || profile is null ? null : string.Join(';', profile.Equipment.Order(StringComparer.OrdinalIgnoreCase));
        var machines = profile is null ? null : string.Join(';', profile.CustomMachines
            .Select(GymEquipmentProfile.ValidateMachineName).Order(StringComparer.OrdinalIgnoreCase));
        await using var db = await dbFactory.CreateDbContextAsync();
        var count = await db.Users.Where(user => user.Id == userId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(user => user.GymEquipment, equipment)
                .SetProperty(user => user.CustomGymMachines, user => machines ?? user.CustomGymMachines));
        if (count != 1) throw new InvalidOperationException("Account not found.");
    }
}
