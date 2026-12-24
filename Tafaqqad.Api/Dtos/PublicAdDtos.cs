namespace Tafaqqad.Api.Dtos;

/// AD4: what the client's report page needs to draw one ad.
public class PublicAdDto
{
    public Guid SectionTypeId { get; set; }          // the report section this ad is shown under
    public Guid AdId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;   // plain text: the page must not treat it as HTML
    public string? Phone { get; set; }
    public string? WebsiteUrl { get; set; }
    public string ImageUrl { get; set; } = string.Empty;
}