using NexMed360Api.Entities;

namespace NexMed360.Application.Fhir;

public interface IExternalPatientLinkRepository
{
    Task<ExternalPatientLink?> Find(string partnerId, Guid localPatientId);
    Task<ExternalPatientLink?> FindByExternalId(string partnerId, string externalPatientId);
    Task<bool> Add(ExternalPatientLink link);
}
