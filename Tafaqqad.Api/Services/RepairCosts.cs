using Tafaqqad.Api.Dtos;

namespace Tafaqqad.Api.Services;

/// K3: adds up the engineer's rough repair costs. The numbers are only his: the AI never sees or makes any.
public static class RepairCosts
{
    public const string Notice = "تقدير تقريبي من المهندس، وليس عرض سعر.";
    public const string PartialNotice = "المجموع لا يشمل كل الأقسام التي فيها مشكلة، لأن المهندس لم يقدّر كلفة بعضها.";

    /// The total of the report, or null when the engineer gave no cost at all.
    public static RepairCostSummaryDto? Summarize(IReadOnlyCollection<ReportSectionDto> sections)
    {
        var priced = sections.Where(s => s.RepairCostMin is not null && s.RepairCostMax is not null).ToList();
        if (priced.Count == 0) return null;

        // A problem without a cost: the total must not look like the whole cost
        var isPartial = sections.Any(s => s.Rating is "NeedsMaintenance" or "Bad" && s.RepairCostMin is null);
        return new RepairCostSummaryDto
        {
            Min = priced.Sum(s => s.RepairCostMin!.Value),
            Max = priced.Sum(s => s.RepairCostMax!.Value),
            IsPartial = isPartial,
            Notice = isPartial ? $"{Notice} {PartialNotice}" : Notice
        };
    }
}