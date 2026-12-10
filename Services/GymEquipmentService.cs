using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public sealed class GymEquipmentService(IDbContextFactory<AppDbContext> dbFactory, ICurrentUserService userContext)
{
    public async Task<GymEquipmentProfile?> GetAsync()
    {
        var userId = await userContext.GetUserIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var equipment = await db.Users.AsNoTracking().Where(user => user.Id == userId)
            .Select(user => user.GymEquipment).SingleAsync();
        return equipment is null ? null : new GymEquipmentProfile(equipment.Split(';', StringSplitOptions.RemoveEmptyEntries));
    }

    public async Task SaveAsync(GymEquipmentProfile? profile)
    {
        var userId = await userContext.GetUserIdAsync();
        var equipment = profile is null ? null : string.Join(';', GymEquipmentProfile.Options.Where(profile.Equipment.Contains));
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Users.Where(user => user.Id == userId)
            .ExecuteUpdateAsync(update => update.SetProperty(user => user.GymEquipment, equipment));
    }
}
