using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// R1: the fixed reasons an office can pick when it rejects a booking.
/// The client sees TextAr; a date-related reason lets the client book the same office on another day.
public static class RejectionReasons
{
    public record Reason(RejectionReasonCode Code, string TextAr, bool AllowsRebook);

    /// Task 2: set by the system when the office doesn't reply in time. Not in All: an office can't pick it.
    public static readonly Reason NoResponse = new(RejectionReasonCode.NoResponse,
        "لم يردّ المكتب على الطلب خلال المهلة المحددة.", AllowsRebook: true);

    /// The reasons an office can pick.
    public static readonly IReadOnlyList<Reason> All = new[]
    {
        new Reason(RejectionReasonCode.DateUnavailable,
            "الموعد المختار غير متاح لدى المكتب.", AllowsRebook: true),
        new Reason(RejectionReasonCode.ScheduleConflict,
            "يتعارض الموعد المختار مع مواعيد أخرى لدى المكتب في هذا اليوم.", AllowsRebook: true),
        new Reason(RejectionReasonCode.NoEngineerAvailable,
            "لا يتوفر مهندس لدى المكتب في هذا اليوم.", AllowsRebook: true),
        new Reason(RejectionReasonCode.Other,
            "تعذّر على المكتب قبول الطلب.", AllowsRebook: false)
    };

    public static Reason? Find(RejectionReasonCode? code) =>
        code is null ? null
        : code == RejectionReasonCode.NoResponse ? NoResponse
        : All.FirstOrDefault(r => r.Code == code);
}