namespace Tafaqqad.Api.Dtos;

/// The AI's plain-Arabic explanation of an issued report (E1). It is built only from the engineer's
/// ratings, notes and summary; the engineer's own text is never replaced, only explained.
public class AiExplanationDto
{
    /// 3-5 sentences about the overall condition, consistent with the overall score.
    public string Overview { get; set; } = string.Empty;

    /// One entry per section the AI explained (the same SectionTypeId as the report's sections).
    public List<AiSectionExplanationDto> Sections { get; set; } = new();

    /// The sections that need action, most urgent first (empty when every section is Ok).
    public List<AiPriorityDto> Priorities { get; set; } = new();
}

public class AiSectionExplanationDto
{
    public Guid SectionTypeId { get; set; }
    public string Explanation { get; set; } = string.Empty;   // what the engineer found, in plain words
    public string Meaning { get; set; } = string.Empty;       // what it means for the owner
    public string Action { get; set; } = string.Empty;        // the recommended next step (no costs)
    public string Urgency { get; set; } = "None";             // None, Monitor, Soon or Immediate
}

public class AiPriorityDto
{
    public Guid SectionTypeId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Urgency { get; set; } = "Monitor";
}
