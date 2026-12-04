using NexMed360.Application.Access;
using NexMed360.Application.Practitioners;
using NexMed360.Application.Patients;
using NexMed360Api.Common;
using NexMed360Api.Common.ApplicationErrors;
using NexMed360Api.Common.Auth;
using NexMed360Api.Entities;
using NexMed360Api.Interfaces.Services;

namespace NexMed360.Application.Fhir;

public sealed class FhirExchangeService(IFhirPartnerClient client, IFhirHistoryService history, IExternalPatientLinkRepository links,
    IPatientRepository patients, IPractitionerRoleRepository roles, IPractitionerRepository practitioners,
    WorkspaceAccess workspace) : IFhirExchangeService
{
    public Result<List<FhirPartnerDto>> ListPartners(string? userId)
    {
        if (!CanUseExchange(userId)) return Denied();
        var configured = client.ListPartners();
        if (!configured.IsSuccess) return configured.Error!;

        var available = new List<FhirPartnerDto>();
        foreach (var partner in configured.Data!)
        {
            if (partner.LocalOrganizationId == workspace.OrganizationId)
                available.Add(partner);
        }
        return available;
    }

    public async Task<Result<FhirPatientSearchPageDto>> SearchPatients(string partnerId, FhirPatientSearchDto filter, string? userId)
    {
        var partner = GetPartner(partnerId, userId);
        if (!partner.IsSuccess) return partner.Error!;
        if (!FhirPagingRules.IsValidPage(filter.Offset, filter.Count))
            return BadRequest(FhirPagingRules.InvalidPageMessage);
        if (string.IsNullOrWhiteSpace(filter.Name) && string.IsNullOrWhiteSpace(filter.Email) && string.IsNullOrWhiteSpace(filter.Identifier))
            return BadRequest("Enter a patient name, email, or identifier.");
        if (filter.Name?.Length > 200 || filter.Email?.Length > 320 || filter.Identifier?.Length > 1000)
            return BadRequest("The patient search values are too long.");
        var page = await client.SearchPatients(partnerId, filter);
        if (!page.IsSuccess) return page.Error!;
        if (page.Data!.NextOffset.HasValue
            && !FhirPagingRules.IsValidNextOffset(page.Data.NextOffset.Value, filter.Offset, filter.Count))
            return InvalidResponse();
        var result = new FhirPatientSearchPageDto { NextOffset = page.Data.NextOffset };
        foreach (var patient in page.Data.Items)
        {
            if (!result.Patients.Any(existing => existing.Id == patient.Id)) result.Patients.Add(patient);
        }
        return result;
    }

    public async Task<Result<ExternalPatientLinkDto?>> GetLink(string partnerId, Guid patientId, string? userId)
    {
        var partner = GetPartner(partnerId, userId);
        if (!partner.IsSuccess) return partner.Error!;
        if (await patients.FindIdentity(patientId) == null) return PatientNotFound();
        var link = await links.Find(partnerId, patientId);
        if (link == null) return Result<ExternalPatientLinkDto?>.Success(null);
        return LinkView(link);
    }

    public async Task<Result<ExternalPatientLinkDto>> ConfirmLink(string partnerId, Guid patientId,
        ConfirmExternalPatientLinkDto dto, string? userId)
    {
        var partner = GetPartner(partnerId, userId);
        if (!partner.IsSuccess) return partner.Error!;
        if (await patients.FindIdentity(patientId) == null) return PatientNotFound();

        // Reuse the same confirmation and reject a link to a different patient.
        var existing = await links.Find(partnerId, patientId);
        if (existing != null)
        {
            if (existing.ExternalPatientId == dto.ExternalPatientId) return LinkView(existing);
            return LinkConflict();
        }
        if (await links.FindByExternalId(partnerId, dto.ExternalPatientId) != null) return LinkConflict();

        var remote = await client.GetPatient(partnerId, dto.ExternalPatientId);
        if (!remote.IsSuccess) return remote.Error!;

        // Confirmation records the user's selection; matching names or emails never creates a link.
        var link = new ExternalPatientLink
        {
            PartnerId = partnerId,
            LocalPatientId = patientId,
            ExternalPatientId = dto.ExternalPatientId,
            ConfirmedByUserId = userId!,
            ConfirmedAt = DateTime.UtcNow
        };
        if (!await links.Add(link)) return LinkConflict();
        return LinkView(link);
    }

    public async Task<Result<ExternalSharingRequestDto>> CreateSharingRequest(string partnerId, Guid patientId,
        CreateExternalSharingRequestDto dto, string? userId)
    {
        var partner = GetPartner(partnerId, userId);
        if (!partner.IsSuccess) return partner.Error!;
        var link = await GetConfirmedLink(partnerId, patientId);
        if (!link.IsSuccess) return link.Error!;

        // The selected practitioner role must belong to this caller and workspace.
        var role = await roles.FindActiveForUser(dto.PractitionerRoleId, userId!);
        if (role == null || role.OrganizationId != workspace.OrganizationId || !workspace.CanUseAssignment(role.Id))
            return ApiError.From(ErrorCode.SYS_Unauthorized, "Choose one of your active practitioner assignments.", 403);
        var practitioner = await practitioners.FindProfile(role.PractitionerId);
        if (practitioner == null) return BadRequest("The practitioner profile was not found.");
        var contact = practitioner.Email;
        if (string.IsNullOrWhiteSpace(contact)) contact = practitioner.PhoneNumber;
        if (string.IsNullOrWhiteSpace(contact))
            return BadRequest("Add an email or phone number to your practitioner profile before requesting records.");

        // Build requester details from the verified profile instead of browser-supplied names.
        var request = new CreatePartnerSharingRequestDto
        {
            PatientId = link.Data!.ExternalPatientId,
            RequesterName = (practitioner.FirstName + " " + practitioner.LastName).Trim(),
            RequesterRole = role.RoleName,
            RequesterContact = contact,
            Purpose = dto.Purpose,
            RecordFromDate = dto.RecordFromDate,
            RecordToDate = dto.RecordToDate,
            AccessExpiresOn = dto.AccessExpiresOn
        };
        var error = RecordSharingRequestRules.Validate(request.Purpose, request.RecordFromDate, request.RecordToDate,
            request.AccessExpiresOn, DateTime.UtcNow);
        if (error != null) return error;
        error = RecordSharingRequestRules.ValidateRequester(request.RequesterName, request.RequesterRole, request.RequesterContact);
        if (error != null) return error;
        var result = await client.CreateSharingRequest(partnerId, request);
        if (!result.IsSuccess) return result.Error!;
        if (!MatchesSharingRequest(result.Data!, request.PatientId)) return InvalidResponse();
        return result.Data!;
    }

    public async Task<Result<List<ExternalSharingRequestDto>>> GetSharingRequests(string partnerId, Guid patientId, string? userId)
    {
        var partner = GetPartner(partnerId, userId);
        if (!partner.IsSuccess) return partner.Error!;
        var link = await GetConfirmedLink(partnerId, patientId);
        if (!link.IsSuccess) return link.Error!;
        var result = await client.GetSharingRequests(partnerId, link.Data!.ExternalPatientId);
        if (!result.IsSuccess) return result.Error!;
        if (result.Data!.Count > FhirPagingRules.MaxResults) return InvalidResponse();
        foreach (var request in result.Data)
        {
            if (!MatchesSharingRequest(request, link.Data.ExternalPatientId)) return InvalidResponse();
        }
        return result.Data;
    }

    public async Task<Result<FhirPatientHistoryDto>> GetHistory(string partnerId, Guid patientId, string? userId)
    {
        var partner = GetPartner(partnerId, userId);
        if (!partner.IsSuccess) return partner.Error!;
        var link = await GetConfirmedLink(partnerId, patientId);
        if (!link.IsSuccess) return link.Error!;
        return await history.GetHistory(partner.Data!, link.Data!.ExternalPatientId);
    }

    // A link is required for sharing and history reads, but it does not grant clinical access.
    private async Task<Result<ExternalPatientLink>> GetConfirmedLink(string partnerId, Guid patientId)
    {
        // The link's foreign key already guarantees that the local patient exists.
        var link = await links.Find(partnerId, patientId);
        if (link == null)
            return ApiError.From(ErrorCode.SYS_BadRequest, "Confirm the patient link before requesting records.", 409);
        return link;
    }

    private Result<FhirPartnerDto> GetPartner(string partnerId, string? userId)
    {
        var available = ListPartners(userId);
        if (!available.IsSuccess) return available.Error!;
        foreach (var partner in available.Data!)
        {
            if (partner.Id == partnerId) return partner;
        }
        return ApiError.From(ErrorCode.SYS_Unauthorized, "This partner is not available in your organization workspace.", 403);
    }

    private static bool MatchesSharingRequest(ExternalSharingRequestDto? request, string patientId)
    {
        return request != null && request.PatientId == patientId && request.Id != Guid.Empty
            && request.ExpiresAt != default && !string.IsNullOrWhiteSpace(request.Status);
    }

    private static ApiError InvalidResponse() => ApiError.From(ErrorCode.SYS_BadRequest, "The partner returned inconsistent patient data.", 502);

    private bool CanUseExchange(string? userId) => !string.IsNullOrWhiteSpace(userId)
        && workspace.Mode == WorkspaceModes.Work && workspace.OrganizationId.HasValue
        && workspace.Has(Permissions.ClinicalRecordsRead);

    private static ExternalPatientLinkDto LinkView(ExternalPatientLink link) => new()
    {
        LocalPatientId = link.LocalPatientId,
        PartnerId = link.PartnerId,
        ExternalPatientId = link.ExternalPatientId,
        ConfirmedAt = DateTime.SpecifyKind(link.ConfirmedAt, DateTimeKind.Utc)
    };

    private static ApiError Denied() => ApiError.From(ErrorCode.SYS_Unauthorized, "You do not have access in this workspace.", 403);
    private static ApiError BadRequest(string message) => ApiError.From(ErrorCode.SYS_BadRequest, message);
    private static ApiError PatientNotFound() => ApiError.From(ErrorCode.USR_NotFound, "Patient not found.", 404);
    private static ApiError LinkConflict() => ApiError.From(ErrorCode.SYS_DuplicateEntry, "A different patient link already exists for this partner.", 409);
}
