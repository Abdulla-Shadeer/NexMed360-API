using NexMed360Api.Common.ApplicationErrors;

namespace NexMed360.Application.Patients;

// Local and external requests use the same creation rules, before any persistence or HTTP call.
public static class RecordSharingRequestRules
{
    public static ApiError? Validate(string? purpose, DateOnly? fromDate, DateOnly? toDate,
        DateOnly? accessExpiresOn, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(purpose) || purpose.Trim().Length > 1000)
            return ApiError.From(ErrorCode.SYS_BadRequest, "Enter a purpose of up to 1000 characters.");
        if (fromDate.HasValue && toDate.HasValue && fromDate > toDate)
            return ApiError.From(ErrorCode.SYS_BadRequest, "The from date must be on or before the to date.");
        if (GetExpiresAt(accessExpiresOn, now) <= now)
            return ApiError.From(ErrorCode.SYS_BadRequest, "Choose an access expiry in the future.");
        return null;
    }

    public static ApiError? ValidateRequester(string? name, string? role, string? contact)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200
            || string.IsNullOrWhiteSpace(role) || role.Length > 150
            || string.IsNullOrWhiteSpace(contact) || contact.Length > 320)
            return ApiError.From(ErrorCode.SYS_BadRequest, "Provide the requester's name, role, and contact within the supported lengths.");
        return null;
    }

    public static DateTime GetExpiresAt(DateOnly? accessExpiresOn, DateTime now)
    {
        var expiry = accessExpiresOn ?? DateOnly.FromDateTime(now.AddDays(30));
        return expiry.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc);
    }
}
