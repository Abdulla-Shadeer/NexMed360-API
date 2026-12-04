using NexMed360Api.Common;
using NexMed360Api.Common.ApplicationErrors;

namespace NexMed360.Application.Fhir;

// Called after the exchange service checks the workspace, partner and confirmed patient link.
public sealed class FhirHistoryService(IFhirPartnerClient client) : IFhirHistoryService
{
    public async Task<Result<FhirPatientHistoryDto>> GetHistory(FhirPartnerDto partner, string patientId)
    {
        var conditions = await ReadConditions(partner.Id, patientId);
        if (!conditions.IsSuccess) return conditions.Error!;
        var prescriptions = await ReadPrescriptions(partner.Id, patientId);
        if (!prescriptions.IsSuccess) return prescriptions.Error!;

        var history = new FhirPatientHistoryDto
        {
            PartnerId = partner.Id, PartnerName = partner.Name, ExternalPatientId = patientId,
            OrganizationId = partner.RemoteOrganizationId.ToString(), OrganizationName = partner.Name
        };
        if (conditions.Data!.Count == 0 && prescriptions.Data!.Count == 0) return history;

        var organization = await client.GetOrganization(partner.Id, history.OrganizationId);
        if (!organization.IsSuccess) return organization.Error!;
        history.OrganizationName = organization.Data!.Name;

        foreach (var record in conditions.Data)
        {
            var role = await client.GetPractitionerRole(partner.Id, record.PractitionerRoleId);
            if (!role.IsSuccess) return role.Error!;
            // Source ownership is an application rule, not a FHIR parsing rule.
            if (role.Data!.OrganizationId != history.OrganizationId) return InvalidResponse();

            var practitioner = await client.GetPractitioner(partner.Id, role.Data.PractitionerId);
            if (!practitioner.IsSuccess) return practitioner.Error!;
            record.PractitionerId = role.Data.PractitionerId;
            record.PractitionerName = practitioner.Data!.Name;
            record.PractitionerRole = role.Data.Name;
            record.Specialty = role.Data.Specialty;
            history.Records.Add(record);
        }

        foreach (var prescription in prescriptions.Data!)
        {
            if (prescription.ClinicalRecordIds.Count != 1) return InvalidResponse();
            var conditionId = prescription.ClinicalRecordIds[0];
            var record = history.Records.FirstOrDefault(item => item.Id == conditionId);
            if (record == null || prescription.PractitionerRoleId != record.PractitionerRoleId) return InvalidResponse();
            record.Prescriptions.Add(prescription);
        }
        return history;
    }

    // Only this layer follows pages and decides how many results the use case accepts.
    private async Task<Result<List<FhirClinicalRecordDto>>> ReadConditions(string partnerId, string patientId)
    {
        var records = new List<FhirClinicalRecordDto>();
        var offset = 0;
        for (var page = 0; page < FhirPagingRules.MaxHistoryPages; page++)
        {
            var result = await client.GetConditionsPage(partnerId, patientId, offset, FhirPagingRules.MaxPageSize);
            if (!result.IsSuccess) return result.Error!;
            foreach (var record in result.Data!.Items)
            {
                if (record.PatientId != patientId) return InvalidResponse();
                if (records.Any(existing => existing.Id == record.Id)) continue;
                if (records.Count >= FhirPagingRules.MaxResults) return TooManyResults();
                records.Add(record);
            }
            if (!result.Data.NextOffset.HasValue) return records;
            if (result.Data.NextPatientId != patientId
                || !FhirPagingRules.IsValidNextOffset(result.Data.NextOffset.Value, offset, FhirPagingRules.MaxPageSize))
                return InvalidResponse();
            offset = result.Data.NextOffset.Value;
        }
        return TooManyResults();
    }

    private async Task<Result<List<FhirPrescriptionDto>>> ReadPrescriptions(string partnerId, string patientId)
    {
        var prescriptions = new List<FhirPrescriptionDto>();
        var offset = 0;
        for (var page = 0; page < FhirPagingRules.MaxHistoryPages; page++)
        {
            var result = await client.GetPrescriptionsPage(partnerId, patientId, offset, FhirPagingRules.MaxPageSize);
            if (!result.IsSuccess) return result.Error!;
            foreach (var prescription in result.Data!.Items)
            {
                if (prescription.PatientId != patientId || string.IsNullOrWhiteSpace(prescription.MedicineName)) return InvalidResponse();
                if (prescriptions.Any(existing => existing.Id == prescription.Id)) continue;
                if (prescriptions.Count >= FhirPagingRules.MaxResults) return TooManyResults();
                prescriptions.Add(prescription);
            }
            if (!result.Data.NextOffset.HasValue) return prescriptions;
            if (result.Data.NextPatientId != patientId
                || !FhirPagingRules.IsValidNextOffset(result.Data.NextOffset.Value, offset, FhirPagingRules.MaxPageSize))
                return InvalidResponse();
            offset = result.Data.NextOffset.Value;
        }
        return TooManyResults();
    }

    private static ApiError InvalidResponse() => ApiError.From(ErrorCode.SYS_BadRequest, "The partner returned inconsistent patient or source data.", 502);
    private static ApiError TooManyResults() => ApiError.From(ErrorCode.SYS_BadRequest, "Too many records were returned. Narrow the sharing date range.", 502);
}
