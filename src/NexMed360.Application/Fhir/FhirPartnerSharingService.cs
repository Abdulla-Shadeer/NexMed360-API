using NexMed360.Application.Patients;
using NexMed360Api.Common;
using NexMed360Api.Common.ApplicationErrors;
using NexMed360Api.Entities;
using NexMed360Api.Interfaces.Services;

namespace NexMed360.Application.Fhir;

public sealed class FhirPartnerSharingService(FhirPartnerAccess partner, IRecordSharingRepository requests,
    IPatientRepository patients) : IFhirPartnerSharingService
{
    public async Task<Result<ExternalSharingRequestDto>> Create(CreatePartnerSharingRequestDto dto)
    {
        if (!partner.Has(FhirOperations.SharingRequest)) return Denied();
        var now = DateTime.UtcNow;
        var error = RecordSharingRequestRules.Validate(dto.Purpose, dto.RecordFromDate, dto.RecordToDate, dto.AccessExpiresOn, now);
        if (error != null) return error;
        error = RecordSharingRequestRules.ValidateRequester(dto.RequesterName, dto.RequesterRole, dto.RequesterContact);
        if (error != null) return error;
        if (!Guid.TryParse(dto.PatientId, out var patientId) || await patients.FindIdentity(patientId) == null)
            return ApiError.From(ErrorCode.USR_NotFound, "Patient not found.", 404);
        if (!await requests.PatientHasPortalAccess(patientId))
            return ApiError.From(ErrorCode.SYS_BadRequest, "This patient needs a portal account before they can approve sharing.", 409);

        // The recipient comes from the authenticated key, never from the caller's payload.
        var request = new RecordSharingRequest
        {
            PatientId = patientId, ReceivingPartnerId = partner.PartnerId,
            RequesterName = dto.RequesterName.Trim(), RequesterRole = dto.RequesterRole.Trim(),
            RequesterContact = dto.RequesterContact.Trim(), Purpose = dto.Purpose.Trim(),
            RecordFromDate = dto.RecordFromDate, RecordToDate = dto.RecordToDate,
            ExpiresAt = RecordSharingRequestRules.GetExpiresAt(dto.AccessExpiresOn, now)
        };
        await requests.Add(request);
        return View(request);
    }

    public async Task<Result<List<ExternalSharingRequestDto>>> List(Guid patientId)
    {
        if (!partner.Has(FhirOperations.SharingRequest)) return Denied();
        var rows = await requests.GetForPartner(partner.PartnerId!, new[] { patientId });
        var result = new List<ExternalSharingRequestDto>();
        foreach (var request in rows.OrderByDescending(request => request.CreatedDate))
            result.Add(View(request));
        return result;
    }

    private static ExternalSharingRequestDto View(RecordSharingRequest request)
    {
        var status = request.Status.ToString();
        if (request.ExpiresAt <= DateTime.UtcNow && (request.Status == RecordSharingStatus.Pending || request.Status == RecordSharingStatus.Approved))
            status = "Expired";
        return new ExternalSharingRequestDto
        {
            Id = request.Id, PatientId = request.PatientId.ToString(), Status = status,
            Purpose = request.Purpose, RequesterName = request.RequesterName!, RequesterRole = request.RequesterRole!,
            RequesterContact = request.RequesterContact!, RecordFromDate = request.RecordFromDate, RecordToDate = request.RecordToDate,
            ExpiresAt = DateTime.SpecifyKind(request.ExpiresAt, DateTimeKind.Utc), RequestedAt = Utc(request.CreatedDate),
            ApprovedAt = Utc(request.ApprovedAt), DecidedAt = Utc(request.DecidedAt), RevokedAt = Utc(request.RevokedAt)
        };
    }

    private static DateTime? Utc(DateTime? value)
    {
        if (!value.HasValue) return null;
        return DateTime.SpecifyKind(value.Value, DateTimeKind.Utc);
    }

    private static ApiError Denied() => ApiError.From(ErrorCode.SYS_Unauthorized, "This partner cannot manage sharing requests.", 403);
}
