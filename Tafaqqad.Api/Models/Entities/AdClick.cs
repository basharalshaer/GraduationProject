namespace Tafaqqad.Api.Models.Entities;

/// AD4: one click on an ad. Only the ad and the time are stored: no user, no IP, no report,
/// so the platform never knows who clicked or which report the client was reading.
public class AdClick
{
    public Guid Id { get; set; }

    public Guid AdId { get; set; }
    public MaintenanceAd Ad { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}