using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Models.Entities;

public class OfficePrice
{
    public Guid Id { get; set; }
    public Guid OfficeId { get; set; }
    public Office Office { get; set; } = null!;

    public PropertyType PropertyType { get; set; }
    /// JOD per square metre. One row per property type and office; the booking total is PricePerM2 x area.
    public decimal PricePerM2 { get; set; }
}