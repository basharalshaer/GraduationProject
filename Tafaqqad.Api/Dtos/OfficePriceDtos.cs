using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

public class OfficePriceDto
{
    public Guid Id { get; set; }
    public string PropertyType { get; set; } = string.Empty;
    public decimal PricePerM2 { get; set; }
}

public class OfficePriceItem
{
    [Required] public string PropertyType { get; set; } = string.Empty;   // Apartment, Villa, Commercial, Land
    /// JOD per square metre (0.05 to 1000, two decimals).
    [Range(typeof(decimal), "0.05", "1000")] public decimal PricePerM2 { get; set; }
}

public class UpdateOfficePricesRequest
{
    [Required, MaxLength(20)]
    public List<OfficePriceItem> Items { get; set; } = new();
}