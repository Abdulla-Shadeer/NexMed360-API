using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Hl7.Fhir.Utility;
using Microsoft.AspNetCore.WebUtilities;
using NexMed360.Application.Fhir;

namespace NexMed360.Infrastructure.Fhir;

// Firely reads the FHIR data. This class maps our fields and checks links before they are used.
internal sealed class FhirResponseMapper(string partnerBaseUrl)
{
    public Uri FhirBaseUrl { get; } = new(partnerBaseUrl.TrimEnd('/') + "/fhir/");

    public static bool IsResourceId(string? id)
    {
        return id != null && id != "." && id != ".." && Regex.IsMatch(id, "^[A-Za-z0-9.-]{1,64}$");
    }

    public T Read<T>(string json, string? expectedId = null) where T : Resource
    {
        Resource resource;
        try
        {
            // Firely already checks required fields and FHIR value types while reading.
            resource = FhirJsonDeserializer.DEFAULT.DeserializeResource(json);
        }
        catch (Exception error) when (error is DeserializationFailedException or JsonException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("The partner returned invalid FHIR data.");
        }

        // Confirm the resource type and ID match what we requested.
        if (resource is not T typed) throw new InvalidDataException("The partner returned an unexpected resource type.");
        if (expectedId != null && resource.Id != expectedId) throw new InvalidDataException("The resource ID does not match the request.");
        // Stop if modifier extensions contain clinical meaning this demo cannot interpret.
        if (resource is DomainResource domainResource && domainResource.ModifierExtension.Count > 0)
            throw new InvalidDataException("The resource has unsupported modifier extensions.");
        return typed;
    }

    public Bundle ReadBundle(string json, string resourceType)
    {
        var bundle = Read<Bundle>(json);
        if (bundle.Type != Bundle.BundleType.Searchset)
            throw new InvalidDataException("The partner returned an unsupported search result.");
        // Each search entry needs the expected resource type and a usable ID.
        foreach (var entry in bundle.Entry)
        {
            var resource = entry.Resource;
            if (resource == null || resource.TypeName != resourceType || !IsResourceId(resource.Id))
                throw new InvalidDataException("The search result contains an unexpected resource.");
            if (resource is DomainResource domainResource && domainResource.ModifierExtension.Count > 0)
                throw new InvalidDataException("The resource has unsupported modifier extensions.");
        }
        return bundle;
    }

    // Extract "123" from "Patient/123" or the configured partner's full Patient URL.
    public string ReferenceId(string? reference, string resourceType)
    {
        var resourcePath = resourceType + "/";
        var resourceUrl = new Uri(FhirBaseUrl, resourcePath).AbsoluteUri;

        // Remove the trusted URL or resource-type prefix, leaving only the ID.
        if (Uri.TryCreate(reference, UriKind.Absolute, out var uri)
            && uri.AbsoluteUri.StartsWith(resourceUrl, StringComparison.Ordinal))
            reference = Uri.UnescapeDataString(uri.AbsoluteUri.Substring(resourceUrl.Length));
        else if (reference != null && reference.StartsWith(resourcePath, StringComparison.Ordinal))
            reference = reference.Substring(resourcePath.Length);
        else
            throw new InvalidDataException("The resource reference is outside the expected partner resource.");

        if (!IsResourceId(reference)) throw new InvalidDataException("The resource ID is invalid.");
        return reference!;

    }

    // Parse paging metadata only. Application decides whether this page may be followed.
    public FhirPageDto<T> CreatePage<T>(Bundle bundle, string resourceType)
    {
        var page = new FhirPageDto<T> { Total = bundle.Total };
        var nextLink = bundle.Link.FirstOrDefault(link => link.RelationString == "next");
        if (nextLink == null) return page;

        var searchUrl = new Uri(FhirBaseUrl, resourceType).AbsoluteUri;
        if (!Uri.TryCreate(nextLink.Url, UriKind.Absolute, out var uri)
            || uri.GetLeftPart(UriPartial.Path) != searchUrl || uri.Fragment.Length > 0)
            throw new InvalidDataException("The next page is outside the expected partner search.");

        var query = QueryHelpers.ParseQuery(uri.Query);
        if (!query.TryGetValue("_offset", out var offset) || offset.Count != 1 || !int.TryParse(offset[0], out var nextOffset))
            throw new InvalidDataException("The next-page offset is not a valid number.");
        page.NextOffset = nextOffset;
        if (query.TryGetValue("patient", out var patient))
        {
            if (patient.Count != 1) throw new InvalidDataException("The next page has an invalid patient parameter.");
            page.NextPatientId = patient[0];
            if (!IsResourceId(page.NextPatientId)) page.NextPatientId = ReferenceId(page.NextPatientId, "Patient");
        }
        return page;
    }

    public FhirPatientDto Patient(Patient resource)
    {
        var name = resource.Name.FirstOrDefault();
        return new FhirPatientDto
        {
            Id = resource.Id!,
            FirstName = name == null ? "" : string.Join(" ", name.Given),
            LastName = name?.Family ?? "",
            BirthDate = resource.BirthDate,
            Gender = resource.Gender?.GetLiteral() ?? "unknown",
            Email = resource.Telecom.FirstOrDefault(contact => contact.System == ContactPoint.ContactPointSystem.Email)?.Value
        };
    }

    public FhirClinicalRecordDto Condition(Condition resource)
    {
        return new FhirClinicalRecordDto
        {
            Id = resource.Id!,
            PatientId = ReferenceId(resource.Subject?.Reference, "Patient"),
            PractitionerRoleId = resource.Recorder == null ? "" : ReferenceId(resource.Recorder.Reference, "PractitionerRole"),
            Diagnosis = ConceptText(resource.Code), Notes = Notes(resource.Note),
            RecordedAt = Timestamp(resource.RecordedDate),
            VisitDate = DateExtension(resource, FhirResourceMapper.VisitDateExtension),
            FollowUpDate = DateExtension(resource, FhirResourceMapper.FollowUpDateExtension)
        };
    }

    public FhirOrganizationDto Organization(Organization resource)
    {
        return new FhirOrganizationDto { Id = resource.Id!, Name = resource.Name ?? "" };
    }

    public FhirPractitionerRoleDto PractitionerRole(PractitionerRole resource)
    {
        return new FhirPractitionerRoleDto
        {
            Id = resource.Id!, Name = ConceptText(resource.Code.FirstOrDefault()),
            Specialty = ConceptText(resource.Specialty.FirstOrDefault()),
            OrganizationId = resource.Organization == null ? "" : ReferenceId(resource.Organization.Reference, "Organization"),
            PractitionerId = resource.Practitioner == null ? "" : ReferenceId(resource.Practitioner.Reference, "Practitioner")
        };
    }

    public FhirPractitionerDto Practitioner(Practitioner resource)
    {
        var name = resource.Name.FirstOrDefault();
        return new FhirPractitionerDto
        {
            Id = resource.Id!, Name = name == null ? "" : (string.Join(" ", name.Given) + " " + name.Family).Trim()
        };
    }

    public FhirPrescriptionDto Prescription(MedicationRequest resource)
    {
        if (resource.Medication is not CodeableConcept medication)
            throw new InvalidDataException("The prescription has an unsupported medication reference.");
        var medicineName = ConceptText(medication);
        var longTerm = resource.GetExtension(FhirResourceMapper.LongTermUseExtension);
        if (longTerm != null && longTerm.Value is not FhirBoolean)
            throw new InvalidDataException("The long-term-use extension has an invalid value type.");
        // Use the daily repeat frequency as doses per day.
        int? timesPerDay = null;
        var timing = resource.DosageInstruction.FirstOrDefault()?.Timing?.Repeat;
        if (timing != null && timing.Period == 1 && timing.PeriodUnit == Timing.UnitsOfTime.D && timing.Frequency > 0)
            timesPerDay = timing.Frequency;
        var conditionIds = new List<string>();
        foreach (var reference in resource.ReasonReference)
            conditionIds.Add(ReferenceId(reference.Reference, "Condition"));
        return new FhirPrescriptionDto
        {
            PatientId = ReferenceId(resource.Subject?.Reference, "Patient"),
            PractitionerRoleId = resource.Requester == null ? "" : ReferenceId(resource.Requester.Reference, "PractitionerRole"),
            ClinicalRecordIds = conditionIds,
            Id = resource.Id!,
            MedicineName = medicineName,
            DosageText = string.Join("; ", resource.DosageInstruction.Select(dosage => dosage.Text)),
            TimesPerDay = timesPerDay,
            Status = resource.Status!.Value.GetLiteral(),
            Intent = resource.Intent!.Value.GetLiteral(),
            Notes = Notes(resource.Note),
            AuthoredOn = Timestamp(resource.AuthoredOn),
            IsLongTermUse = (longTerm?.Value as FhirBoolean)?.Value
        };
    }

    // Use readable text first, then the coding display or code.
    private static string ConceptText(CodeableConcept? concept)
    {
        if (!string.IsNullOrWhiteSpace(concept?.Text)) return concept.Text;
        var coding = concept?.Coding.FirstOrDefault();
        return coding?.Display ?? coding?.Code ?? "";
    }

    private static string? Notes(List<Annotation> annotations)
    {
        if (annotations.Count == 0) return null;
        return string.Join("\n", annotations.Select(note => note.Text));
    }

    private static DateTime? DateExtension(DomainResource resource, string url)
    {
        var extension = resource.GetExtension(url);
        if (extension == null) return null;
        if (extension.Value is not FhirDateTime date) throw new InvalidDataException("The date extension has an invalid value type.");
        return Timestamp(date.Value);
    }

    // Convert partner dates to UTC so both instances use the same time basis.
    private static DateTime? Timestamp(string? value)
    {
        if (value == null) return null;
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            throw new InvalidDataException("The partner returned an invalid date.");
        return date.UtcDateTime;
    }
}
