using Microsoft.EntityFrameworkCore;
using Npgsql;
using NexMed360.Application.Fhir;
using NexMed360Api.Data;
using NexMed360Api.Entities;

namespace NexMed360.Infrastructure.Repositories;

public sealed class ExternalPatientLinkRepository(ApplicationDbContext context) : IExternalPatientLinkRepository
{
    public Task<ExternalPatientLink?> Find(string partnerId, Guid localPatientId)
    {
        return context.ExternalPatientLinks.AsNoTracking()
            .FirstOrDefaultAsync(link => link.PartnerId == partnerId && link.LocalPatientId == localPatientId);
    }

    public Task<ExternalPatientLink?> FindByExternalId(string partnerId, string externalPatientId)
    {
        return context.ExternalPatientLinks.AsNoTracking()
            .FirstOrDefaultAsync(link => link.PartnerId == partnerId && link.ExternalPatientId == externalPatientId);
    }

    public async Task<bool> Add(ExternalPatientLink link)
    {
        context.ExternalPatientLinks.Add(link);
        try
        {
            await context.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // The unique indexes also protect against two confirmations arriving together.
            context.Entry(link).State = EntityState.Detached;
            return false;
        }
    }
}
