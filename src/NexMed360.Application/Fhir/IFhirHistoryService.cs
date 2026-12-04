using NexMed360Api.Common;

namespace NexMed360.Application.Fhir;

public interface IFhirHistoryService
{
    Task<Result<FhirPatientHistoryDto>> GetHistory(FhirPartnerDto partner, string patientId);
}
