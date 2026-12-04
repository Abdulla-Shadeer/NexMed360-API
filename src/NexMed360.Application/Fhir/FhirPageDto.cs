namespace NexMed360.Application.Fhir;

// The adapter returns page data; application services decide whether to accept or follow it.
public sealed class FhirPageDto<T>
{
    public List<T> Items { get; set; } = new();
    public int? Total { get; set; }
    public int? NextOffset { get; set; }
    public string? NextPatientId { get; set; }
}

public sealed class FhirOrganizationDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class FhirPractitionerDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class FhirPractitionerRoleDto
{
    public string Id { get; set; } = "";
    public string OrganizationId { get; set; } = "";
    public string PractitionerId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Specialty { get; set; }
}
