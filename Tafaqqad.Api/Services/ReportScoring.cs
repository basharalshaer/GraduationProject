using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// The single place that turns section ratings into the report's 0–100 score.
public static class ReportScoring
{
    public static int PointsFor(SectionRating rating) => rating switch
    {
        SectionRating.Ok => 100,
        SectionRating.NeedsMaintenance => 50,
        SectionRating.Bad => 0,
        _ => 0
    };

    /// Weighted average of the rated sections (weights come from SectionType.Weight).
    /// Returns null when there is nothing to score.
    public static int? Calculate(IEnumerable<(decimal Weight, SectionRating? Rating)> sections)
    {
        // Unrated and «غير موجود» sections are left out: the other weights share the score
        var list = sections
            .Where(x => x.Rating is not null && x.Rating != SectionRating.NotApplicable)
            .Select(x => (x.Weight, Rating: x.Rating!.Value))
            .ToList();
        var totalWeight = list.Sum(x => x.Weight);
        if (list.Count == 0 || totalWeight <= 0) return null;

        var weighted = list.Sum(x => x.Weight * PointsFor(x.Rating)) / totalWeight;
        return (int)Math.Round(weighted, MidpointRounding.AwayFromZero);
    }
}