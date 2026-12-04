using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Hl7.Fhir.Model;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using NexMed360.Application.Fhir;
using NexMed360Api.Common;
using NexMed360Api.Common.ApplicationErrors;

namespace NexMed360.Infrastructure.Fhir;

// HTTP, FHIR parsing and mapping only. Application owns paging and patient/source rules.
public sealed class FhirPartnerClient : IFhirPartnerClient
{
    private readonly HttpClient http;
    private readonly IOptionsSnapshot<FhirOptions> options;
    private readonly IConfiguration configuration;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public FhirPartnerClient(HttpClient http, IOptionsSnapshot<FhirOptions> options, IConfiguration configuration)
    {
        this.http = http;
        this.options = options;
        this.configuration = configuration;
        http.Timeout = TimeSpan.FromSeconds(20);
        http.MaxResponseContentBufferSize = 2 * 1024 * 1024;
    }

    public Result<List<FhirPartnerDto>> ListPartners()
    {
        FhirOptions settings;
        try { settings = options.Value; }
        catch (OptionsValidationException) { return Error(503, "FHIR connections are not available. Check the server settings."); }
        var result = new List<FhirPartnerDto>();
        if (!settings.Enabled) return result;
        foreach (var partner in settings.Partners)
        {
            if (!partner.Enabled) continue;
            result.Add(new FhirPartnerDto
            {
                Id = partner.Id, Name = partner.Name, Contact = partner.Contact,
                LocalOrganizationId = partner.LocalOrganizationId, RemoteOrganizationId = partner.RemoteOrganizationId
            });
        }
        return result;
    }

    public async Task<Result<FhirPageDto<FhirPatientDto>>> SearchPatients(string partnerId, FhirPatientSearchDto filter)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var partner = config.Data!;
        var mapper = new FhirResponseMapper(partner.BaseUrl);
        var query = PageQuery(filter.Offset, filter.Count);
        if (!string.IsNullOrWhiteSpace(filter.Name)) query["name"] = filter.Name.Trim();
        if (!string.IsNullOrWhiteSpace(filter.Email)) query["email"] = filter.Email.Trim();
        if (!string.IsNullOrWhiteSpace(filter.Identifier)) query["identifier"] = filter.Identifier.Trim();
        var response = await Search(partner, mapper, "Patient", query);
        if (!response.IsSuccess) return response.Error!;
        try
        {
            var page = mapper.CreatePage<FhirPatientDto>(response.Data!, "Patient");
            foreach (var entry in response.Data!.Entry) page.Items.Add(mapper.Patient((Patient)entry.Resource!));
            return page;
        }
        catch (InvalidDataException) { return InvalidResponse(); }
    }

    public async Task<Result<FhirPageDto<FhirClinicalRecordDto>>> GetConditionsPage(string partnerId, string patientId, int offset, int count)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var partner = config.Data!;
        var mapper = new FhirResponseMapper(partner.BaseUrl);
        var query = PageQuery(offset, count);
        query["patient"] = "Patient/" + patientId;
        var response = await Search(partner, mapper, "Condition", query);
        if (!response.IsSuccess) return response.Error!;
        try
        {
            var page = mapper.CreatePage<FhirClinicalRecordDto>(response.Data!, "Condition");
            foreach (var entry in response.Data!.Entry) page.Items.Add(mapper.Condition((Condition)entry.Resource!));
            return page;
        }
        catch (InvalidDataException) { return InvalidResponse(); }
    }

    public async Task<Result<FhirPageDto<FhirPrescriptionDto>>> GetPrescriptionsPage(string partnerId, string patientId, int offset, int count)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var partner = config.Data!;
        var mapper = new FhirResponseMapper(partner.BaseUrl);
        var query = PageQuery(offset, count);
        query["patient"] = "Patient/" + patientId;
        var response = await Search(partner, mapper, "MedicationRequest", query);
        if (!response.IsSuccess) return response.Error!;
        try
        {
            var page = mapper.CreatePage<FhirPrescriptionDto>(response.Data!, "MedicationRequest");
            foreach (var entry in response.Data!.Entry) page.Items.Add(mapper.Prescription((MedicationRequest)entry.Resource!));
            return page;
        }
        catch (InvalidDataException) { return InvalidResponse(); }
    }

    public async Task<Result<FhirPatientDto>> GetPatient(string partnerId, string patientId)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var response = await GetResource<Patient>(config.Data!, "Patient", patientId);
        if (!response.IsSuccess) return response.Error!;
        return new FhirResponseMapper(config.Data!.BaseUrl).Patient(response.Data!);
    }

    public async Task<Result<FhirOrganizationDto>> GetOrganization(string partnerId, string organizationId)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var response = await GetResource<Organization>(config.Data!, "Organization", organizationId);
        if (!response.IsSuccess) return response.Error!;
        return new FhirResponseMapper(config.Data!.BaseUrl).Organization(response.Data!);
    }

    public async Task<Result<FhirPractitionerRoleDto>> GetPractitionerRole(string partnerId, string roleId)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var response = await GetResource<PractitionerRole>(config.Data!, "PractitionerRole", roleId);
        if (!response.IsSuccess) return response.Error!;
        try { return new FhirResponseMapper(config.Data!.BaseUrl).PractitionerRole(response.Data!); }
        catch (InvalidDataException) { return InvalidResponse(); }
    }

    public async Task<Result<FhirPractitionerDto>> GetPractitioner(string partnerId, string practitionerId)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var response = await GetResource<Practitioner>(config.Data!, "Practitioner", practitionerId);
        if (!response.IsSuccess) return response.Error!;
        return new FhirResponseMapper(config.Data!.BaseUrl).Practitioner(response.Data!);
    }

    public async Task<Result<ExternalSharingRequestDto>> CreateSharingRequest(string partnerId, CreatePartnerSharingRequestDto request)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var partner = config.Data!;
        var url = new Uri(partner.BaseUrl.TrimEnd('/') + "/api/partner/record-sharing");
        var response = await Send(partner, HttpMethod.Post, url, request);
        if (!response.IsSuccess) return response.Error!;
        return ReadApplicationResponse<ExternalSharingRequestDto>(response.Data!);
    }

    public async Task<Result<List<ExternalSharingRequestDto>>> GetSharingRequests(string partnerId, string patientId)
    {
        var config = GetPartnerConfig(partnerId);
        if (!config.IsSuccess) return config.Error!;
        var partner = config.Data!;
        var url = new Uri(partner.BaseUrl.TrimEnd('/') + "/api/partner/record-sharing/Patients/" + Uri.EscapeDataString(patientId));
        var response = await Send(partner, HttpMethod.Get, url);
        if (!response.IsSuccess) return response.Error!;
        return ReadApplicationResponse<List<ExternalSharingRequestDto>>(response.Data!);
    }

    private static Dictionary<string, string?> PageQuery(int offset, int count)
    {
        return new Dictionary<string, string?>
        {
            ["_offset"] = offset.ToString(CultureInfo.InvariantCulture),
            ["_count"] = count.ToString(CultureInfo.InvariantCulture)
        };
    }

    private async Task<Result<Bundle>> Search(FhirPartnerOptions partner, FhirResponseMapper mapper,
        string resourceType, Dictionary<string, string?> query)
    {
        var url = QueryHelpers.AddQueryString(new Uri(mapper.FhirBaseUrl, resourceType).AbsoluteUri, query);
        var response = await Send(partner, HttpMethod.Get, new Uri(url));
        if (!response.IsSuccess) return response.Error!;
        try { return mapper.ReadBundle(response.Data!, resourceType); }
        catch (InvalidDataException) { return InvalidResponse(); }
    }

    private async Task<Result<T>> GetResource<T>(FhirPartnerOptions partner, string resourceType, string id) where T : Resource
    {
        // ID syntax and safe URL construction are protocol responsibilities.
        if (!FhirResponseMapper.IsResourceId(id)) return Error(400, "Choose a valid external resource ID.");
        var mapper = new FhirResponseMapper(partner.BaseUrl);
        var url = new Uri(mapper.FhirBaseUrl, resourceType + "/" + Uri.EscapeDataString(id));
        var response = await Send(partner, HttpMethod.Get, url);
        if (!response.IsSuccess) return response.Error!;
        try { return mapper.Read<T>(response.Data!, id); }
        catch (InvalidDataException) { return InvalidResponse(); }
    }

    private Result<FhirPartnerOptions> GetPartnerConfig(string partnerId)
    {
        FhirOptions settings;
        try { settings = options.Value; }
        catch (OptionsValidationException) { return Error(503, "FHIR connections are not available. Check the server settings."); }

        if (settings.Enabled)
        {
            foreach (var partner in settings.Partners)
            {
                if (partner.Enabled && partner.Id == partnerId) return partner;
            }
        }
        return Error(503, "This FHIR partner is not available.");
    }

    private async Task<Result<string>> Send(FhirPartnerOptions partner, HttpMethod method, Uri url, object? body = null)
    {
        // Read this partner's outgoing key from backend settings for each call.
        var key = configuration[partner.OutgoingApiKeySecretName];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32 || key.Length > 512 || key.Any(char.IsControl))
            return Error(503, "Outgoing access for this partner is not configured.");

        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add(FhirPartnerAuthentication.KeyHeader, key);
        request.Headers.CacheControl = new() { NoStore = true };
        var fhirPath = new Uri(partner.BaseUrl.TrimEnd('/') + "/fhir/").AbsolutePath;
        var isFhir = url.AbsolutePath.StartsWith(fhirPath, StringComparison.Ordinal);
        request.Headers.Accept.ParseAdd(isFhir ? FhirJson.ContentType : "application/json");
        if (body != null) request.Content = JsonContent.Create(body, options: JsonOptions);

        try
        {
            using var response = await http.SendAsync(request);
            if (!response.IsSuccessStatusCode) return StatusError((int)response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }
        catch (TaskCanceledException) { return Error(504, "The partner took too long to respond. Please try again."); }
        catch (HttpRequestException) { return Error(503, "Could not reach the partner. Please try again later."); }
        catch (IOException) { return Error(503, "Could not read the partner response. Please try again later."); }
    }

    // Sharing calls return our API result format; clinical calls return FHIR resources.
    private static Result<T> ReadApplicationResponse<T>(string json)
    {
        try
        {
            var result = JsonSerializer.Deserialize<Result<T>>(json, JsonOptions);
            if (result == null || !result.IsSuccess || result.Data == null) return InvalidResponse();
            return result.Data;
        }
        catch (JsonException) { return InvalidResponse(); }
    }

    private static ApiError StatusError(int status)
    {
        return status switch
        {
            401 or 403 => Error(403, "The partner did not allow this request. Check the connection or patient approval."),
            404 => Error(404, "The requested patient or record was not found at the partner."),
            409 => Error(409, "The partner could not create the sharing request. Check that the patient has portal access."),
            400 => Error(400, "The partner could not accept this request. Check the values."),
            429 or >= 500 => Error(503, "The partner is not available. Please try again later."),
            _ => InvalidResponse()
        };
    }

    private static ApiError InvalidResponse() => Error(502, "The partner returned unsupported or inconsistent data.");
    private static ApiError Error(int status, string message) => ApiError.From(ErrorCode.SYS_BadRequest, message, status);
}
