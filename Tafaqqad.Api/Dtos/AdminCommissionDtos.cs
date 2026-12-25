namespace Tafaqqad.Api.Dtos;

public class AdminCommissionDto
{
    public decimal CurrentPercent { get; set; }               // used for the next payments
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public CommissionTotalsDto Earned { get; set; } = new();  // the report was issued, or a cancel kept part of the price
    public CommissionTotalsDto Pending { get; set; } = new(); // paid, the report isn't issued yet (ignores from/to)
    public List<OfficeCommissionDto> Offices { get; set; } = new();   // Earned, per office, highest first
}

public class CommissionTotalsDto
{
    public int Bookings { get; set; }
    public decimal Collected { get; set; }                    // paid - refunded
    public decimal Commission { get; set; }                   // the platform's share
    public decimal OfficeNet { get; set; }                    // the offices' share
}

public class OfficeCommissionDto : CommissionTotalsDto
{
    public Guid OfficeId { get; set; }
    public string OfficeName { get; set; } = string.Empty;
}
