namespace NexMed360.Application.Fhir;

public sealed class FhirPartnerDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Contact { get; set; } = "";
    public Guid LocalOrganizationId { get; set; }
    public Guid RemoteOrganizationId { get; set; }
}

public sealed class FhirPatientSearchDto
{
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Identifier { get; set; }
    public int Offset { get; set; }
    public int Count { get; set; } = FhirPagingRules.DefaultPageSize;
}

public sealed class FhirPatientDto
{
    public string Id { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? BirthDate { get; set; }
    public string Gender { get; set; } = "unknown";
    public string? Email { get; set; }
}

public sealed class FhirPatientSearchPageDto
{
    public List<FhirPatientDto> Patients { get; set; } = new();
    public int? NextOffset { get; set; }
}

public sealed class ConfirmExternalPatientLinkDto
{
    public string ExternalPatientId { get; set; } = "";
}

public sealed class ExternalPatientLinkDto
{
    public Guid LocalPatientId { get; set; }
    public string PartnerId { get; set; } = "";
    public string ExternalPatientId { get; set; } = "";
    public DateTime ConfirmedAt { get; set; }
}

public sealed class CreateExternalSharingRequestDto
{
    public Guid PractitionerRoleId { get; set; }
    public string Purpose { get; set; } = "";
    public DateOnly? RecordFromDate { get; set; }
    public DateOnly? RecordToDate { get; set; }
    public DateOnly? AccessExpiresOn { get; set; }
}

// Only the requesting backend fills the requester details, after checking its signed-in practitioner.
public sealed class CreatePartnerSharingRequestDto
{
    public string PatientId { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string RequesterRole { get; set; } = "";
    public string RequesterContact { get; set; } = "";
    public string Purpose { get; set; } = "";
    public DateOnly? RecordFromDate { get; set; }
    public DateOnly? RecordToDate { get; set; }
    public DateOnly? AccessExpiresOn { get; set; }
}

public sealed class ExternalSharingRequestDto
{
    public Guid Id { get; set; }
    public string PatientId { get; set; } = "";
    public string Status { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string RequesterRole { get; set; } = "";
    public string RequesterContact { get; set; } = "";
    public DateOnly? RecordFromDate { get; set; }
    public DateOnly? RecordToDate { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RequestedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? DecidedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public sealed class FhirPatientHistoryDto
{
    public string PartnerId { get; set; } = "";
    public string PartnerName { get; set; } = "";
    public string ExternalPatientId { get; set; } = "";
    public string OrganizationId { get; set; } = "";
    public string OrganizationName { get; set; } = "";
    public List<FhirClinicalRecordDto> Records { get; set; } = new();
}

public sealed class FhirClinicalRecordDto
{
    public string PatientId { get; set; } = "";
    public string Id { get; set; } = "";
    public string Diagnosis { get; set; } = "";
    public string? Notes { get; set; }
    public DateTime? VisitDate { get; set; }
    public DateTime? FollowUpDate { get; set; }
    public DateTime? RecordedAt { get; set; }
    public string PractitionerId { get; set; } = "";
    public string PractitionerName { get; set; } = "";
    public string PractitionerRoleId { get; set; } = "";
    public string PractitionerRole { get; set; } = "";
    public string? Specialty { get; set; }
    public List<FhirPrescriptionDto> Prescriptions { get; set; } = new();
}

public sealed class FhirPrescriptionDto
{
    public string PatientId { get; set; } = "";
    public string PractitionerRoleId { get; set; } = "";
    public List<string> ClinicalRecordIds { get; set; } = new();
    public string Id { get; set; } = "";
    public string MedicineName { get; set; } = "";
    public string? DosageText { get; set; }
    public int? TimesPerDay { get; set; }
    public string Status { get; set; } = "";
    public string Intent { get; set; } = "";
    public string? Notes { get; set; }
    public DateTime? AuthoredOn { get; set; }
    public bool? IsLongTermUse { get; set; }
}
