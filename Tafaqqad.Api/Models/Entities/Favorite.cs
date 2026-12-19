namespace Tafaqqad.Api.Models.Entities;

/// A client's favourite office (the heart on the offices list).
public class Favorite
{
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    public Guid OfficeId { get; set; }
    public Office Office { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
