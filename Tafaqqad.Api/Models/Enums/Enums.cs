namespace Tafaqqad.Api.Models.Enums;

public enum UserRole { Client, Office, Engineer, Admin }
public enum UserStatus { Active, PendingActivation, Suspended }
public enum TokenType { EmailVerify, SetPassword, ResetPassword, EmailOtp }
public enum RequestStatus { Pending, InfoRequested, Approved, Rejected }
public enum DocumentType { License, CommercialReg, Logo }
public enum OfficeStatus { Incomplete, Active, Suspended }
public enum EngineerStatus { Active, Deactivated }
public enum BookingStatus
{
    Requested, Accepted, PriceProposed, PriceApproved,
    Paid, InProgress, Completed, Rejected, Cancelled
}
public enum PaymentStatus { Pending, Paid, Released, Refunded }
public enum ReportStatus { Draft, Issued }
public enum AiExplanationStatus { None, Pending, Ready, Failed }   // E1: the AI explanation of an issued report
// NotApplicable only comes from the checklist: every item of the section was «غير موجود»
public enum SectionRating { Ok, NeedsMaintenance, Bad, NotApplicable }
public enum ItemRating { Ok, NeedsMaintenance, Bad, NotApplicable }   // NotApplicable = "غير موجود"
public enum PropertyType { Apartment, Villa, Commercial, Land }
// R1: why an office rejected a booking. The client sees a fixed Arabic text for each (RejectionReasons).
public enum RejectionReasonCode { DateUnavailable, ScheduleConflict, NoEngineerAvailable, Other, NoResponse }
// PC2: why an office cancelled a booking after accepting it (fixed texts in OfficeCancelReasons)
public enum OfficeCancelCode { EngineerUnavailable, OfficeEmergency, Other }
// Task 5: the part of the day the client chose (hours and Arabic text in TimeSlots)
public enum BookingTimeSlot { Morning, Afternoon }
// AD1: a maintenance company asks to advertise on the report page. No InfoRequested: it is a short form.
public enum AdRequestStatus { Pending, Approved, Rejected }