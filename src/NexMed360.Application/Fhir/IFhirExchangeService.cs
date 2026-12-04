using NexMed360Api.Common;

namespace NexMed360.Application.Fhir;

public interface IFhirExchangeService
{
    Result<List<FhirPartnerDto>> ListPartners(string? userId);
    Task<Result<FhirPatientSearchPageDto>> SearchPatients(string partnerId, FhirPatientSearchDto filter, string? userId);
    Task<Result<ExternalPatientLinkDto?>> GetLink(string partnerId, Guid patientId, string? userId);
    Task<Result<ExternalPatientLinkDto>> ConfirmLink(string partnerId, Guid patientId, ConfirmExternalPatientLinkDto dto, string? userId);
    Task<Result<ExternalSharingRequestDto>> CreateSharingRequest(string partnerId, Guid patientId, CreateExternalSharingRequestDto dto, string? userId);
    Task<Result<List<ExternalSharingRequestDto>>> GetSharingRequests(string partnerId, Guid patientId, string? userId);
    Task<Result<FhirPatientHistoryDto>> GetHistory(string partnerId, Guid patientId, string? userId);
}
