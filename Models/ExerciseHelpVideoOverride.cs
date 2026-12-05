using System.ComponentModel.DataAnnotations;

namespace FiveThreeOneTracker.Models;

public class ExerciseHelpVideoOverride
{
    [StringLength(450)]
    public string UserId { get; set; } = string.Empty;

    public int ExerciseDefinitionId { get; set; }

    [StringLength(11)]
    public string VideoId { get; set; } = string.Empty;
}
