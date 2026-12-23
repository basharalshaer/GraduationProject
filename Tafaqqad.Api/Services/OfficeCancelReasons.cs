using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// PC2: the fixed reasons an office can pick when it cancels a booking it already accepted.
/// The client sees TextAr.
public static class OfficeCancelReasons
{
    public record Reason(OfficeCancelCode Code, string TextAr);

    public static readonly IReadOnlyList<Reason> All = new[]
    {
        new Reason(OfficeCancelCode.EngineerUnavailable, "المهندس المكلّف لم يعد متاحاً في هذا اليوم."),
        new Reason(OfficeCancelCode.OfficeEmergency, "حدث ظرف طارئ لدى المكتب."),
        new Reason(OfficeCancelCode.Other, "اضطر المكتب إلى إلغاء الموعد.")
    };

    public static Reason Find(OfficeCancelCode code) => All.First(r => r.Code == code);
}