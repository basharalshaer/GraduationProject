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
    /// Returns null when nothing is rated yet.
    public static int? Calculate(IEnumerable<(decimal Weight, SectionRating Rating)> rated)
    {
        var list = rated.ToList();
        var totalWeight = list.Sum(x => x.Weight);
        if (list.Count == 0 || totalWeight <= 0) return null;

        var weighted = list.Sum(x => x.Weight * PointsFor(x.Rating)) / totalWeight;
        return (int)Math.Round(weighted, MidpointRounding.AwayFromZero);
    }
}