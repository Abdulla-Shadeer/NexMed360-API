using Hl7.Fhir.Model;
using NexMed360.Application.Fhir;

namespace NexMed360.Infrastructure.Fhir;

public static class FhirCapabilities
{
    public static CapabilityStatement Create(FhirOptions settings) => new()
    {
        Status = PublicationStatus.Active,
        Date = "2026-11-24", Kind = CapabilityStatementKind.Instance,
        FhirVersion = FHIRVersion.N4_0_1, Format = [FhirJson.ContentType],
        Software = new() { Name = "NexMed360" },
        Implementation = new() { DescriptionString = "NexMed360 patient discovery and consent-based clinical reads", Url = settings.PublicBaseUrl.TrimEnd('/') },
        Rest = [new()
        {
            Mode = CapabilityStatement.RestfulCapabilityMode.Server,
            Security = new()
            {
                Service = [new() { Text = "Partner API key" }],
                Description = "Send X-Api-Key over HTTPS. Clinical reads require patient approval. SMART on FHIR is not supported."
            },
            Resource =
            [
                Resource("Patient", "Requires patients.search. Name uses case-insensitive prefix matching. Identifier accepts a GUID or system|GUID.",
                    Search("name", SearchParamType.String), Search("email", SearchParamType.Token),
                    Search("identifier", SearchParamType.Token), Search("_id", SearchParamType.Token)),
                Resource("Condition", "Requires records.read and current consent. A patient filter is required for search.", Search("patient", SearchParamType.Reference)),
                Resource("MedicationRequest", "Requires records.read and current consent. A patient filter is required for search.", Search("patient", SearchParamType.Reference)),
                Resource("Organization", "Readable only as the source of permitted clinical records."),
                Resource("Practitioner", "Readable only as the author of permitted clinical records."),
                Resource("PractitionerRole", "Readable only as the authoring role of permitted clinical records.")
            ]
        }]
    };

    private static CapabilityStatement.ResourceComponent Resource(string type, string description,
        params CapabilityStatement.SearchParamComponent[] searches)
    {
        var result = new CapabilityStatement.ResourceComponent
        {
            Type = type, Documentation = description,
            Interaction = [new() { Code = CapabilityStatement.TypeRestfulInteraction.Read }],
            SearchParam = searches.ToList()
        };
        if (searches.Length > 0)
        {
            result.Interaction.Add(new() { Code = CapabilityStatement.TypeRestfulInteraction.SearchType });
            result.SearchParam.Add(Search("_count", SearchParamType.Number));
            result.SearchParam.Add(Search("_offset", SearchParamType.Number));
            result.Documentation += $" GET search only; _count is 1-{FhirPagingRules.MaxPageSize} and _offset is 0-{FhirPagingRules.MaxOffset}. Repeated and unsupported parameters return 400.";
        }
        return result;
    }

    private static CapabilityStatement.SearchParamComponent Search(string name, SearchParamType type) => new() { Name = name, Type = type };
}
