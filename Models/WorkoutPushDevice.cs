using System.ComponentModel.DataAnnotations;

namespace FiveThreeOneTracker.Models;

public sealed class WorkoutPushDevice
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    [MaxLength(2048)] public string Endpoint { get; set; } = string.Empty;
    [MaxLength(87)] public string PublicKey { get; set; } = string.Empty;
    [MaxLength(22)] public string AuthSecret { get; set; } = string.Empty;
}

public sealed class WorkoutPushKey
{
    public int Id { get; set; }
    public string PublicKey { get; set; } = string.Empty;
    public string ProtectedPrivateKey { get; set; } = string.Empty;
}
