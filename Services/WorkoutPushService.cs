using System.Security.Cryptography;
using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace FiveThreeOneTracker.Services;

public sealed record WorkoutPushRegistration(string Endpoint, string PublicKey, string AuthSecret);
public sealed record WorkoutPushAction(Guid OccurrenceId, string Action);

public sealed class WorkoutPushService(IDbContextFactory<AppDbContext> dbFactory,
    ICurrentUserService currentUser, IDataProtectionProvider dataProtection, IConfiguration configuration)
{
    private const int KeyId = 1;
    private readonly IDataProtector privateKeyProtector = dataProtection.CreateProtector("WorkoutPush.PrivateKey");

    public async Task<string> GetPublicKeyAsync() => (await GetKeyAsync()).PublicKey;

    public async Task<VapidAuthentication> GetAuthenticationAsync(CancellationToken cancellationToken)
    {
        var key = await GetKeyAsync(cancellationToken);
        var subject = configuration["Seo:BaseUrl"];
        return new VapidAuthentication(key.PublicKey, privateKeyProtector.Unprotect(key.ProtectedPrivateKey))
        {
            Subject = Uri.TryCreate(subject, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                ? uri.GetLeftPart(UriPartial.Authority) : null
        };
    }

    public async Task<bool> IsEnabledAsync(string endpoint)
    {
        var userId = await currentUser.GetUserIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.WorkoutPushDevices.AnyAsync(device => device.UserId == userId && device.Endpoint == endpoint);
    }

    public async Task EnableAsync(WorkoutPushRegistration registration)
    {
        if (!IsSupportedEndpoint(registration.Endpoint) || !IsValidKey(registration.PublicKey, 65)
            || !IsValidKey(registration.AuthSecret, 16))
            throw new InvalidOperationException("This browser returned an unsupported push subscription.");

        var userId = await currentUser.GetUserIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WorkoutPushDevices" ("UserId", "Endpoint", "PublicKey", "AuthSecret")
            VALUES ({userId}, {registration.Endpoint}, {registration.PublicKey}, {registration.AuthSecret})
            ON CONFLICT ("Endpoint") DO UPDATE SET
                "UserId" = excluded."UserId", "PublicKey" = excluded."PublicKey", "AuthSecret" = excluded."AuthSecret"
            """);
    }

    public async Task DisableAsync(string endpoint)
    {
        var userId = await currentUser.GetUserIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.WorkoutPushDevices.Where(device => device.UserId == userId && device.Endpoint == endpoint).ExecuteDeleteAsync();
    }

    internal static bool IsSupportedEndpoint(string? endpoint)
    {
        if (endpoint is null || endpoint.Length > 2048 || !Uri.IsWellFormedUriString(endpoint, UriKind.Absolute)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            return false;

        var host = uri.IdnHost;
        return host is "fcm.googleapis.com" or "updates.push.services.mozilla.com"
            || host.EndsWith(".push.apple.com", StringComparison.Ordinal)
            || host.EndsWith(".notify.windows.com", StringComparison.Ordinal);
    }

    private async Task<WorkoutPushKey> GetKeyAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.WorkoutPushKeys.AsNoTracking().SingleOrDefaultAsync(key => key.Id == KeyId, cancellationToken);
        if (existing is not null) return existing;

        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPair = signingKey.ExportParameters(true);
        var publicKey = WebEncoders.Base64UrlEncode([0x04, ..keyPair.Q.X!, ..keyPair.Q.Y!]);
        var protectedPrivateKey = privateKeyProtector.Protect(WebEncoders.Base64UrlEncode(keyPair.D!));
        CryptographicOperations.ZeroMemory(keyPair.D!);

        // Both supported databases can create the singleton atomically across app instances.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WorkoutPushKeys" ("Id", "PublicKey", "ProtectedPrivateKey")
            VALUES ({KeyId}, {publicKey}, {protectedPrivateKey}) ON CONFLICT ("Id") DO NOTHING
            """, cancellationToken);
        return await db.WorkoutPushKeys.AsNoTracking().SingleAsync(key => key.Id == KeyId, cancellationToken);
    }

    private static bool IsValidKey(string? key, int expectedLength)
    {
        var encodedLength = (expectedLength * 8 + 5) / 6;
        if (key is null || key.Length != encodedLength) return false;
        try
        {
            var decoded = WebEncoders.Base64UrlDecode(key);
            return decoded.Length == expectedLength && (expectedLength != 65 || decoded[0] == 0x04);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
