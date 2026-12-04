using NexMed360Api.Common;

namespace NexMed360.Application.Fhir;

public interface IFhirPartnerSharingService
{
    Task<Result<ExternalSharingRequestDto>> Create(CreatePartnerSharingRequestDto dto);
    Task<Result<List<ExternalSharingRequestDto>>> List(Guid patientId);
}
