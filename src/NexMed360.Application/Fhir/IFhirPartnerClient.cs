using NexMed360Api.Common;

namespace NexMed360.Application.Fhir;

// Fetch one page or resource. Application services own filtering, paging limits and history assembly.
public interface IFhirPartnerClient
{
    Result<List<FhirPartnerDto>> ListPartners();
    Task<Result<FhirPageDto<FhirPatientDto>>> SearchPatients(string partnerId, FhirPatientSearchDto filter);
    Task<Result<FhirPatientDto>> GetPatient(string partnerId, string patientId);
    Task<Result<FhirPageDto<FhirClinicalRecordDto>>> GetConditionsPage(string partnerId, string patientId, int offset, int count);
    Task<Result<FhirPageDto<FhirPrescriptionDto>>> GetPrescriptionsPage(string partnerId, string patientId, int offset, int count);
    Task<Result<FhirOrganizationDto>> GetOrganization(string partnerId, string organizationId);
    Task<Result<FhirPractitionerRoleDto>> GetPractitionerRole(string partnerId, string roleId);
    Task<Result<FhirPractitionerDto>> GetPractitioner(string partnerId, string practitionerId);
    Task<Result<ExternalSharingRequestDto>> CreateSharingRequest(string partnerId, CreatePartnerSharingRequestDto request);
    Task<Result<List<ExternalSharingRequestDto>>> GetSharingRequests(string partnerId, string patientId);
}
