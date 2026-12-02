using System.Globalization;
using Asp.Versioning;
using Hl7.Fhir.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using NexMed360.Application.Fhir;
using NexMed360.Application.Patients;
using NexMed360.Infrastructure.Fhir;
using NexMed360Api.Common.ApplicationErrors;
using NexMed360Api.Entities;

namespace NexMed360Api.Controllers;

[ApiController]
[ApiVersionNeutral]
[Route("fhir")]
[Authorize(Policy = FhirPartnerAuthentication.Policy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FhirController : ControllerBase
{
    private const int MaxPageSize = 30;
    private const int MaxOffset = 10000;

    private readonly IFhirSourceService sourceService;
    private readonly FhirOptions settings;
    private readonly FhirResourceMapper resourceMapper;

    public FhirController(IFhirSourceService source, IOptionsSnapshot<FhirOptions> options)
    {
        sourceService = source;
        settings = options.Value;
        resourceMapper = new FhirResourceMapper(settings);
    }

    [AllowAnonymous]
    [HttpGet("metadata")]
    public IActionResult Metadata()
    {
        var queryError = ValidateQuery();
        if (queryError != null)
            return CreateErrorResponse(400, queryError);

        var capabilities = FhirCapabilities.Create(settings);
        return CreateFhirResponse(capabilities);
    }

    [HttpGet("Patient/{id}")]
    public async Task<IActionResult> GetPatient(string id)
    {
        var requestError = GetReadRequestError(id, out var patientId);
        if (requestError != null)
            return requestError;

        var result = await sourceService.GetPatient(patientId);
        if (!result.IsSuccess)
            return CreateErrorResponse(result.Error!);

        var patient = resourceMapper.Patient(result.Data!);
        return CreateFhirResponse(patient);
    }

    [HttpGet("Patient")]
    public async Task<IActionResult> SearchPatients()
    {
        var queryError = ValidateQuery("name", "email", "identifier", "_id", "_count", "_offset");
        if (queryError != null)
            return CreateErrorResponse(400, queryError);

        if (!TryGetPaging(out var offset, out var pageSize))
            return CreateErrorResponse(400, "Choose _count from 1 to 30 and _offset from 0 to 10000.");

        Guid? patientId = null;
        var idValue = GetQueryValue("_id");
        if (idValue != null)
        {
            if (!Guid.TryParse(idValue, out var parsedId))
                return CreateErrorResponse(400, "Use a patient GUID for _id.");

            patientId = parsedId;
        }

        var identityFiltersDoNotMatch = false;
        var identifier = GetQueryValue("identifier");
        if (identifier != null)
        {
            var identifierParts = identifier.Split('|');
            var identifierValue = identifierParts[identifierParts.Length - 1];
            if (identifierParts.Length > 2 || !Guid.TryParse(identifierValue, out var identifierPatientId))
                return CreateErrorResponse(400, "Use a patient GUID or system|GUID for identifier.");

            if (identifierParts.Length == 2)
            {
                var identifierSystem = identifierParts[0];
                if (identifierSystem.Length > 0 && identifierSystem != settings.IdentifierSystem)
                    identityFiltersDoNotMatch = true;
            }

            if (patientId.HasValue && patientId.Value != identifierPatientId)
                identityFiltersDoNotMatch = true;

            patientId = identifierPatientId;
        }

        var filter = new PatientIdentityFilter(
            Name: GetQueryValue("name"),
            Email: GetQueryValue("email"),
            PatientId: patientId,
            Offset: offset,
            Count: pageSize,
            NameStartsWith: true);

        var result = await sourceService.SearchPatients(filter);
        if (!result.IsSuccess)
            return CreateErrorResponse(result.Error!);

        // Check partner access before returning an empty result for conflicting identity filters.
        var patients = new List<Resource>();
        if (identityFiltersDoNotMatch)
            return CreateSearchBundle("Patient", patients, offset, pageSize, hasNextPage: false);

        foreach (var patient in result.Data!)
            patients.Add(resourceMapper.Patient(patient));

        // If this page is full, check for one more patient before adding a next-page link.
        var hasNextPage = false;
        var nextOffset = offset + pageSize;
        if (patients.Count == pageSize && nextOffset <= MaxOffset)
        {
            var nextPageFilter = new PatientIdentityFilter(
                Name: filter.Name,
                Email: filter.Email,
                PatientId: filter.PatientId,
                Offset: nextOffset,
                Count: 1,
                NameStartsWith: true);

            var nextPage = await sourceService.SearchPatients(nextPageFilter);
            if (!nextPage.IsSuccess)
                return CreateErrorResponse(nextPage.Error!);

            hasNextPage = nextPage.Data!.Count > 0;
        }

        return CreateSearchBundle("Patient", patients, offset, pageSize, hasNextPage);
    }

    [HttpGet("Condition/{id}")]
    public async Task<IActionResult> GetCondition(string id)
    {
        var requestError = GetReadRequestError(id, out var recordId);
        if (requestError != null)
            return requestError;

        var result = await sourceService.GetRecord(recordId);
        if (!result.IsSuccess)
            return CreateErrorResponse(result.Error!);

        var condition = resourceMapper.Condition(result.Data!);
        return CreateFhirResponse(condition);
    }

    [HttpGet("Condition")]
    public Task<IActionResult> SearchConditions()
    {
        return SearchClinicalRecords(returnPrescriptions: false);
    }

    [HttpGet("MedicationRequest/{id}")]
    public async Task<IActionResult> GetMedicationRequest(string id)
    {
        var requestError = GetReadRequestError(id, out var prescriptionId);
        if (requestError != null)
            return requestError;

        var result = await sourceService.GetPrescription(prescriptionId);
        if (!result.IsSuccess)
            return CreateErrorResponse(result.Error!);

        var prescription = resourceMapper.MedicationRequest(result.Data!);
        return CreateFhirResponse(prescription);
    }

    [HttpGet("MedicationRequest")]
    public Task<IActionResult> SearchMedicationRequests()
    {
        return SearchClinicalRecords(returnPrescriptions: true);
    }

    [HttpGet("Organization/{id}")]
    public async Task<IActionResult> GetOrganization(string id)
    {
        var requestError = GetReadRequestError(id, out var organizationId);
        if (requestError != null)
            return requestError;

        var result = await sourceService.GetOrganization(organizationId);
        if (!result.IsSuccess)
            return CreateErrorResponse(result.Error!);

        var organization = resourceMapper.Organization(result.Data!);
        return CreateFhirResponse(organization);
    }

    [HttpGet("Practitioner/{id}")]
    public async Task<IActionResult> GetPractitioner(string id)
    {
        var requestError = GetReadRequestError(id, out var practitionerId);
        if (requestError != null)
            return requestError;

        var result = await sourceService.GetPractitioner(practitionerId);
        if (!result.IsSuccess)
            return CreateErrorResponse(result.Error!);

        var practitioner = resourceMapper.Practitioner(result.Data!);
        return CreateFhirResponse(practitioner);
    }

    [HttpGet("PractitionerRole/{id}")]
    public async Task<IActionResult> GetPractitionerRole(string id)
    {
        var requestError = GetReadRequestError(id, out var practitionerRoleId);
        if (requestError != null)
            return requestError;

        var result = await sourceService.GetPractitionerRole(practitionerRoleId);
        if (!result.IsSuccess)
            return CreateErrorResponse(result.Error!);

        var role = resourceMapper.PractitionerRole(result.Data!);
        return CreateFhirResponse(role);
    }

    private ContentResult? GetReadRequestError(string id, out Guid resourceId)
    {
        resourceId = Guid.Empty;
        var queryError = ValidateQuery();
        if (queryError != null)
            return CreateErrorResponse(400, queryError);

        if (!Guid.TryParse(id, out resourceId))
            return CreateErrorResponse(404, "The requested resource was not found.");

        return null;
    }

    private async Task<IActionResult> SearchClinicalRecords(bool returnPrescriptions)
    {
        var queryError = ValidateQuery("patient", "_count", "_offset");
        if (queryError != null)
            return CreateErrorResponse(400, queryError);

        if (!TryGetPaging(out var offset, out var pageSize))
            return CreateErrorResponse(400, "Choose _count from 1 to 30 and _offset from 0 to 10000.");

        var patientReference = GetQueryValue("patient");
        if (!TryParsePatientReference(patientReference, out var patientId))
            return CreateErrorResponse(400, "Provide patient as a GUID, Patient/GUID, or a patient URL from this FHIR server.");

        var result = await sourceService.GetRecords(patientId);
        if (!result.IsSuccess)
            return CreateErrorResponse(result.Error!);

        // The service checks consent before we select a page or count the results.
        var resources = new List<Resource>();
        if (returnPrescriptions)
        {
            var prescriptions = new List<Prescription>();
            foreach (var record in result.Data!)
            {
                if (record.Prescriptions != null)
                    prescriptions.AddRange(record.Prescriptions);
            }

            var prescriptionPage = prescriptions.OrderBy(prescription => prescription.Id).Skip(offset).Take(pageSize);
            foreach (var prescription in prescriptionPage)
                resources.Add(resourceMapper.MedicationRequest(prescription));

            var hasNextPage = offset + pageSize < prescriptions.Count;
            return CreateSearchBundle("MedicationRequest", resources, offset, pageSize, hasNextPage, prescriptions.Count);
        }

        var records = result.Data!;
        var recordPage = records.OrderBy(record => record.Id).Skip(offset).Take(pageSize);
        foreach (var record in recordPage)
            resources.Add(resourceMapper.Condition(record));

        var hasMoreRecords = offset + pageSize < records.Count;
        return CreateSearchBundle("Condition", resources, offset, pageSize, hasMoreRecords, records.Count);
    }

    private IActionResult CreateSearchBundle(string resourceType, List<Resource> resources,
        int offset, int pageSize, bool hasNextPage, int? total = null)
    {
        var queryParameters = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var parameter in Request.Query)
            queryParameters.Add(parameter.Key, parameter.Value.ToString());

        queryParameters["_count"] = pageSize.ToString(CultureInfo.InvariantCulture);
        queryParameters["_offset"] = offset.ToString(CultureInfo.InvariantCulture);
        var searchUrl = settings.PublicBaseUrl.TrimEnd('/') + "/" + resourceType;

        var bundle = new Bundle
        {
            Type = Bundle.BundleType.Searchset,
            Total = total
        };

        // Use the configured server URL, so request headers cannot change paging or resource links.
        var selfLink = new Bundle.LinkComponent
        {
            RelationString = "self",
            Url = QueryHelpers.AddQueryString(searchUrl, queryParameters)
        };
        bundle.Link.Add(selfLink);

        foreach (var resource in resources)
        {
            var entry = new Bundle.EntryComponent
            {
                FullUrl = resourceMapper.Url(resourceType, resource.Id),
                Resource = resource,
                Search = new Bundle.SearchComponent { Mode = Bundle.SearchEntryMode.Match }
            };
            bundle.Entry.Add(entry);
        }

        var nextOffset = offset + pageSize;
        if (hasNextPage && nextOffset <= MaxOffset)
        {
            queryParameters["_offset"] = nextOffset.ToString(CultureInfo.InvariantCulture);
            var nextLink = new Bundle.LinkComponent
            {
                RelationString = "next",
                Url = QueryHelpers.AddQueryString(searchUrl, queryParameters)
            };
            bundle.Link.Add(nextLink);
        }

        return CreateFhirResponse(bundle);
    }

    private bool TryParsePatientReference(string? reference, out Guid patientId)
    {
        var patientUrlPrefix = settings.PublicBaseUrl.TrimEnd('/') + "/Patient/";
        if (reference != null && reference.StartsWith(patientUrlPrefix, StringComparison.Ordinal))
            reference = reference.Substring(patientUrlPrefix.Length);
        else if (reference != null && reference.StartsWith("Patient/", StringComparison.Ordinal))
            reference = reference.Substring("Patient/".Length);

        return Guid.TryParse(reference, out patientId) && patientId != Guid.Empty;
    }

    private string? ValidateQuery(params string[] allowedParameters)
    {
        foreach (var parameter in Request.Query)
        {
            if (parameter.Key != "_format" && !allowedParameters.Contains(parameter.Key, StringComparer.Ordinal))
                return "This query contains an unsupported parameter.";

            if (parameter.Value.Count != 1 || string.IsNullOrWhiteSpace(parameter.Value[0]))
                return "Provide one non-empty value for each parameter.";
        }

        return null;
    }

    private string? GetQueryValue(string name)
    {
        if (!Request.Query.TryGetValue(name, out var values))
            return null;

        return values[0]?.Trim();
    }

    private bool TryGetPaging(out int offset, out int pageSize)
    {
        offset = 0;
        pageSize = 20;

        var offsetValue = GetQueryValue("_offset");
        if (offsetValue != null && !int.TryParse(offsetValue, out offset))
            return false;

        if (offset < 0 || offset > MaxOffset)
            return false;

        var countValue = GetQueryValue("_count");
        if (countValue != null && !int.TryParse(countValue, out pageSize))
            return false;

        if (pageSize < 1 || pageSize > MaxPageSize)
            return false;

        return true;
    }

    private ContentResult CreateFhirResponse(Resource resource)
    {
        var json = FhirJson.Serialize(resource);
        return Content(json, FhirJson.ContentType);
    }

    private ContentResult CreateErrorResponse(ApiError error)
    {
        var message = error.Description ?? error.Title;
        return CreateErrorResponse(error.HttpStatus, message);
    }

    private ContentResult CreateErrorResponse(int status, string message)
    {
        var outcome = FhirJson.Outcome(status, message);
        return new ContentResult
        {
            StatusCode = status,
            ContentType = FhirJson.ContentType,
            Content = FhirJson.Serialize(outcome)
        };
    }
}
