using System.IdentityModel.Tokens.Jwt;
using System.Net;
using Task = System.Threading.Tasks.Task;
using System.Security.Claims;
using Claim = System.Security.Claims.Claim;
using System.Security.Cryptography;
using System.Text;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Hl7.Fhir.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using NexMed360.Infrastructure;
using NexMed360.Infrastructure.Fhir;
using NexMed360Api.Common;
using NexMed360Api.Common.Exceptions;
using NexMed360Api.Controllers;
using NexMed360Api.Data;
using Local = NexMed360Api.Entities;

namespace NexMed360.API.Old.Tests;

public class FhirEndpointTests
{
    [Fact]
    public async Task MetadataDescribesOnlyTheSupportedR4ResourcesAndInteractions()
    {
        await using var f = await Fixture.Create();
        f.Client.DefaultRequestHeaders.Remove("X-Api-Key");
        var metadata = await Read<CapabilityStatement>(await f.Client.GetAsync("/fhir/metadata"));
        Assert.Equal(FHIRVersion.N4_0_1, metadata.FhirVersion);
        var rest = Assert.Single(metadata.Rest);
        Assert.Contains("X-Api-Key", rest.Security.Description);
        Assert.Equal(6, rest.Resource.Count);
        Assert.All(rest.Resource, resource => Assert.All(resource.Interaction, interaction =>
            Assert.Contains(interaction.Code!.Value, new[] { CapabilityStatement.TypeRestfulInteraction.Read, CapabilityStatement.TypeRestfulInteraction.SearchType })));
        Assert.Equal(new[] { "_count", "_id", "_offset", "email", "identifier", "name" },
            rest.Resource.Single(resource => resource.Type == "Patient").SearchParam.Select(parameter => parameter.Name).Order().ToArray());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong")]
    [InlineData("jwt")]
    [InlineData("disabled-partner")]
    [InlineData("http")]
    public async Task AuthenticationFailuresReturnFhirErrorsBeforeClinicalAccess(string reason)
    {
        await using var f = await Fixture.Create();
        if (reason is "missing" or "jwt") f.Client.DefaultRequestHeaders.Remove("X-Api-Key");
        if (reason == "wrong") { f.Client.DefaultRequestHeaders.Remove("X-Api-Key"); f.Client.DefaultRequestHeaders.Add("X-Api-Key", new string('x', 48)); }
        if (reason == "jwt") f.Client.DefaultRequestHeaders.Authorization = new("Bearer", f.PortalToken());
        if (reason == "disabled-partner") f.Configuration["Fhir:Partners:0:Enabled"] = "false";
        var url = (reason == "http" ? "http://localhost:7101" : "") + "/fhir/Patient/" + f.Data.Patient.Id;
        var response = await f.Client.GetAsync(url);
        await Error(response, HttpStatusCode.Unauthorized);
        Assert.Equal("ApiKey", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Fixture.Key, body);
        Assert.DoesNotContain(Fixture.KeyHash, body);
        Assert.DoesNotContain("Mary", body);
    }

    [Fact]
    public async Task DisablingFhirDisablesMetadataAndReadsOnTheNextRequest()
    {
        await using var f = await Fixture.Create();
        await Read<CapabilityStatement>(await f.Client.GetAsync("/fhir/metadata"));
        f.Configuration["Fhir:Enabled"] = "false";
        await Error(await f.Client.GetAsync("/fhir/metadata"), HttpStatusCode.NotFound);
        await Error(await f.Client.GetAsync("/fhir/Patient/" + f.Data.Patient.Id), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PatientSearchUsesIdentifiersPrefixNamesAndBoundedPagesWithoutClinicalData()
    {
        await using var f = await Fixture.Create();
        var page = await Read<Bundle>(await f.Client.GetAsync("/fhir/Patient?name=PAT&_count=1"));
        Assert.Equal(Bundle.BundleType.Searchset, page.Type);
        Assert.Single(page.Entry);
        Assert.Null(page.Total);
        var next = Assert.Single(page.Link.Where(link => link.RelationString == "next")).Url;
        Assert.StartsWith("https://localhost:7101/fhir/Patient?", next);
        Assert.DoesNotContain(Fixture.Key, next);
        var second = await Read<Bundle>(await f.Client.GetAsync(next));
        Assert.Single(second.Entry);
        Assert.NotEqual(page.Entry[0].Resource.Id, second.Entry[0].Resource.Id);
        Assert.DoesNotContain(second.Link, link => link.RelationString == "next");

        var none = await Read<Bundle>(await f.Client.GetAsync("/fhir/Patient?name=ARY"));
        Assert.Empty(none.Entry);
        var email = await Read<Bundle>(await f.Client.GetAsync("/fhir/Patient?email=MARY%40EXAMPLE.TEST"));
        Assert.Equal(f.Data.Patient.Id.ToString(), Assert.Single(email.Entry).Resource.Id);
        var identified = await Read<Bundle>(await f.Client.GetAsync("/fhir/Patient?identifier=" + Uri.EscapeDataString("urn:test:patients|" + f.Data.Patient.Id)));
        Assert.Equal(f.Data.Patient.Id.ToString(), Assert.Single(identified.Entry).Resource.Id);
        Assert.Empty((await Read<Bundle>(await f.Client.GetAsync("/fhir/Patient?identifier=" + Uri.EscapeDataString("urn:other|" + f.Data.Patient.Id)))).Entry);
        Assert.Empty((await Read<Bundle>(await f.Client.GetAsync($"/fhir/Patient?_id={f.Data.Other.Id}&identifier={f.Data.Patient.Id}"))).Entry);
        var patient = await Read<Patient>(await f.Client.GetAsync("/fhir/Patient/" + f.Data.Patient.Id));
        Assert.Equal("urn:test:patients", Assert.Single(patient.Identifier).System);
        Assert.Equal(AdministrativeGender.Other, patient.Gender);
        var body = FhirJson.Serialize(patient);
        Assert.DoesNotContain("diagnosis", body);
        Assert.DoesNotContain("personId", body);
        Assert.DoesNotContain("userId", body);
    }

    [Theory]
    [InlineData("/fhir/Patient")]
    [InlineData("/fhir/Patient?name=Mary&_count=31")]
    [InlineData("/fhir/Patient?name=Mary&_offset=-1")]
    [InlineData("/fhir/Patient?name=Mary&_count=text")]
    [InlineData("/fhir/Patient?name=Mary&name=Other")]
    [InlineData("/fhir/Patient?name:contains=ary")]
    [InlineData("/fhir/Patient?name=Mary&unknown=value")]
    [InlineData("/fhir/Condition")]
    [InlineData("/fhir/MedicationRequest?patient=https://another.example/Patient/123")]
    public async Task InvalidOrUnsupportedSearchesReturn400(string url)
    {
        await using var f = await Fixture.Create();
        await Error(await f.Client.GetAsync(url), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ClinicalReadsRequireCurrentConsentAndPreserveReferencesAndDates()
    {
        await using var f = await Fixture.Create();
        await Error(await f.Client.GetAsync("/fhir/Condition?patient=" + f.Data.Patient.Id), HttpStatusCode.Forbidden);
        await Error(await f.Client.GetAsync("/fhir/Condition/" + f.Data.Source.Id), HttpStatusCode.NotFound);
        var grant = await f.Approve();

        var bundle = await Read<Bundle>(await f.Client.GetAsync("/fhir/Condition?patient=Patient/" + f.Data.Patient.Id));
        var condition = Assert.IsType<Condition>(Assert.Single(bundle.Entry).Resource);
        Assert.Equal(f.Data.Source.Id.ToString(), condition.Id);
        Assert.Equal("Patient/" + f.Data.Patient.Id, condition.Subject.Reference);
        Assert.Equal("PractitionerRole/" + f.Data.SourceRole.Id, condition.Recorder.Reference);
        Assert.Null(condition.Onset);
        Assert.Null(condition.ClinicalStatus);
        Assert.Equal("https://localhost:7101/fhir", condition.Meta.Source);
        Assert.Equal(1, bundle.Total);
        Assert.IsType<FhirDateTime>(Assert.Single(condition.Extension).Value);

        var medications = await Read<Bundle>(await f.Client.GetAsync("/fhir/MedicationRequest?patient=" + f.Data.Patient.Id));
        var prescription = Assert.IsType<MedicationRequest>(Assert.Single(medications.Entry).Resource);
        Assert.Equal(MedicationRequest.MedicationrequestStatus.Active, prescription.Status);
        Assert.Equal(MedicationRequest.MedicationRequestIntent.Order, prescription.Intent);
        Assert.Equal(condition.Subject.Reference, prescription.Subject.Reference);
        Assert.Equal(condition.Recorder.Reference, prescription.Requester.Reference);
        Assert.Equal("Condition/" + condition.Id, Assert.Single(prescription.ReasonReference).Reference);
        Assert.IsType<CodeableConcept>(prescription.Medication);
        Assert.IsType<FhirBoolean>(Assert.Single(prescription.Extension).Value);
        await Read<MedicationRequest>(await f.Client.GetAsync("/fhir/MedicationRequest/" + prescription.Id));
        await Read<Organization>(await f.Client.GetAsync("/fhir/Organization/" + f.Data.SourceOrganization.Id));
        var role = await Read<PractitionerRole>(await f.Client.GetAsync("/fhir/PractitionerRole/" + f.Data.SourceRole.Id));
        await Read<Practitioner>(await f.Client.GetAsync("/fhir/" + role.Practitioner.Reference));

        foreach (var hidden in new[] { f.Data.Hidden, f.Data.Future, f.Data.Old, f.Data.Own, f.Data.OtherPatientRecord })
            await Error(await f.Client.GetAsync("/fhir/Condition/" + hidden.Id), HttpStatusCode.NotFound);
        await Error(await f.Client.GetAsync("/fhir/Organization/" + f.Data.ReceivingOrganization.Id), HttpStatusCode.NotFound);
        await Error(await f.Client.GetAsync("/fhir/Condition?patient=" + f.Data.Other.Id), HttpStatusCode.Forbidden);

        var request = await f.Data.Context.RecordSharingRequests.FindAsync(grant);
        request!.Revoke(f.Data.PatientUserId, DateTime.UtcNow);
        await f.Data.Context.SaveChangesAsync();
        await Error(await f.Client.GetAsync("/fhir/Condition?patient=" + f.Data.Patient.Id), HttpStatusCode.Forbidden);
        await Error(await f.Client.GetAsync("/fhir/MedicationRequest/" + prescription.Id), HttpStatusCode.NotFound);
        await Error(await f.Client.GetAsync("/fhir/PractitionerRole/" + f.Data.SourceRole.Id), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ClinicalPagingUsesApprovedRowsAndConfiguredUrls()
    {
        await using var f = await Fixture.Create();
        f.Data.Context.Add(new Local.ClinicalRecord
        {
            OrganizationId = f.Data.SourceOrganization.Id, PatientId = f.Data.Patient.Id, PractitionerRoleId = f.Data.SourceRole.Id,
            Diagnosis = "Another permitted diagnosis", VisitDate = DateTime.UtcNow.AddDays(-5), CreatedDate = DateTime.UtcNow.AddMinutes(-10)
        });
        await f.Data.Context.SaveChangesAsync();
        await f.Approve();
        f.Client.DefaultRequestHeaders.Host = "untrusted.example";
        var first = await Read<Bundle>(await f.Client.GetAsync("/fhir/Condition?patient=" + f.Data.Patient.Id + "&_count=1"));
        Assert.Equal(2, first.Total);
        Assert.Single(first.Entry);
        var next = Assert.Single(first.Link.Where(link => link.RelationString == "next")).Url;
        Assert.StartsWith("https://localhost:7101/fhir/", next);
        Assert.All(first.Entry, entry => Assert.StartsWith("https://localhost:7101/fhir/", entry.FullUrl));
        var second = await Read<Bundle>(await f.Client.GetAsync(next));
        Assert.NotEqual(first.Entry[0].Resource.Id, Assert.Single(second.Entry).Resource.Id);
        Assert.DoesNotContain(second.Link, link => link.RelationString == "next");
    }

    [Fact]
    public async Task AllowedOperationsAreEnforcedAfterAuthentication()
    {
        await using var f = await Fixture.Create();
        f.Configuration["Fhir:Partners:0:AllowedOperations:1"] = "sharing.request";
        await Read<Patient>(await f.Client.GetAsync("/fhir/Patient/" + f.Data.Patient.Id));
        await Error(await f.Client.GetAsync("/fhir/Condition?patient=" + f.Data.Patient.Id), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task InvalidPartnerSettingsFailClosedWithAFhirError()
    {
        await using var f = await Fixture.Create();
        f.Configuration["Fhir:PublicBaseUrl"] = "http://invalid.example/fhir";
        await Error(await f.Client.GetAsync("/fhir/Patient/" + f.Data.Patient.Id), HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task ErrorsAndContentNegotiationStayInFhirFormat()
    {
        await using var f = await Fixture.Create();
        f.Client.DefaultRequestHeaders.Accept.ParseAdd("Application/Fhir+Json");
        await Read<CapabilityStatement>(await f.Client.GetAsync("/fhir/metadata"));
        f.Client.DefaultRequestHeaders.Accept.Clear();
        f.Client.DefaultRequestHeaders.Accept.ParseAdd("application/fhir+xml");
        await Error(await f.Client.GetAsync("/fhir/metadata"), HttpStatusCode.NotAcceptable);
        await Read<CapabilityStatement>(await f.Client.GetAsync("/fhir/metadata?_format=json"));
        f.Client.DefaultRequestHeaders.Accept.Clear();
        f.Client.DefaultRequestHeaders.Accept.ParseAdd("application/fhir+json;q=0");
        await Error(await f.Client.GetAsync("/fhir/metadata"), HttpStatusCode.NotAcceptable);
        f.Client.DefaultRequestHeaders.Accept.Clear();
        await Error(await f.Client.GetAsync("/fhir/metadata?_format=xml"), HttpStatusCode.NotAcceptable);
        await Error(await f.Client.GetAsync("/fhir/Patient/not-a-guid"), HttpStatusCode.NotFound);
        await Error(await f.Client.GetAsync("/fhir/Observation"), HttpStatusCode.NotFound);
        await Error(await f.Client.PostAsync("/fhir/Patient", new StringContent("{}")), HttpStatusCode.MethodNotAllowed);

        // An invalid source value must produce a safe FHIR error, without exposing server details.
        var patient = await f.Data.Context.Patients.IgnoreQueryFilters().SingleAsync(row => row.Id == f.Data.Patient.Id);
        patient.BirthDate = default;
        var person = await f.Data.Context.People.SingleAsync(row => row.Id == patient.PersonId);
        person.FirstName = "";
        await f.Data.Context.SaveChangesAsync();
        var response = await f.Client.GetAsync("/fhir/Patient/" + f.Data.Patient.Id);
        await Error(response, HttpStatusCode.InternalServerError);
        Assert.DoesNotContain("Exception", await response.Content.ReadAsStringAsync());
    }

    private static async Task<T> Read<T>(HttpResponseMessage response) where T : Resource
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        Assert.Equal(FhirJson.ContentType, response.Content.Headers.ContentType!.MediaType);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var resource = Assert.IsType<T>(FhirJsonDeserializer.DEFAULT.DeserializeResource(body));
        Assert.Empty(resource.Validate());
        return resource;
    }

    private static async System.Threading.Tasks.Task Error(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(FhirJson.ContentType, response.Content.Headers.ContentType!.MediaType);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var resource = FhirJsonDeserializer.DEFAULT.DeserializeResource(await response.Content.ReadAsStringAsync());
        var issue = Assert.Single(Assert.IsType<OperationOutcome>(resource).Issue);
        Assert.Equal(OperationOutcome.IssueSeverity.Error, issue.Severity);
    }

    private sealed class Fixture(WebApplication app, HttpClient client, RecordSharingTests.Fixture data, IConfiguration configuration) : IAsyncDisposable
    {
        public const string Key = "test-only-fhir-http-partner-key-12345678901234567890";
        private const string SigningKey = "test-only-fhir-http-portal-signing-key-12345678901234567890";
        public static string KeyHash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key)));
        public HttpClient Client { get; } = client;
        public RecordSharingTests.Fixture Data { get; } = data;
        public IConfiguration Configuration { get; } = configuration;

        public static async Task<Fixture> Create()
        {
            var data = new RecordSharingTests.Fixture();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=127.0.0.1;Port=1;Database=design_only;Username=unused;Password=unused",
                ["Auth:Jwt:Issuer"] = "test", ["Auth:Jwt:Audience"] = "test", ["Auth:Jwt:Signing-Key"] = SigningKey,
                ["Fhir:Enabled"] = "true", ["Fhir:PublicBaseUrl"] = "https://localhost:7101/fhir", ["Fhir:IdentifierSystem"] = "urn:test:patients",
                ["Fhir:Partners:0:Id"] = "instance-b", ["Fhir:Partners:0:Name"] = "Peer", ["Fhir:Partners:0:Contact"] = "peer@example.test",
                ["Fhir:Partners:0:BaseUrl"] = "https://localhost:7102/fhir", ["Fhir:Partners:0:Enabled"] = "true",
                ["Fhir:Partners:0:LocalOrganizationId"] = data.SourceOrganization.Id.ToString(),
                ["Fhir:Partners:0:RemoteOrganizationId"] = data.ReceivingOrganization.Id.ToString(),
                ["Fhir:Partners:0:IncomingApiKeyHash"] = KeyHash, ["Fhir:Partners:0:OutgoingApiKeySecretName"] = "Fhir:Secrets:Peer:Key",
                ["Fhir:Partners:0:AllowedOperations:0"] = "patients.search", ["Fhir:Partners:0:AllowedOperations:1"] = "records.read"
            });
            builder.Services.AddNexMed360Infrastructure(builder.Configuration);
            builder.Services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            builder.Services.AddSingleton(data.Options);
            builder.Services.AddScoped<WorkspaceFilter>();
            builder.Services.AddScoped<GlobalExceptionMiddleware>();
            builder.Services.AddControllers(options => options.Filters.AddService<WorkspaceFilter>()).AddApplicationPart(typeof(FhirController).Assembly);
            builder.Services.AddApiVersioning(options => { options.DefaultApiVersion = new(1, 0); options.AssumeDefaultVersionWhenUnspecified = true; });
            var app = builder.Build();
            app.UseMiddleware<FhirRequestMiddleware>();
            app.UseAuthentication(); app.UseAuthorization();
            app.UseMiddleware<GlobalExceptionMiddleware>();
            app.MapControllers();
            await app.StartAsync();
            var client = app.GetTestClient();
            client.BaseAddress = new("https://localhost:7101");
            client.DefaultRequestHeaders.Add("X-Api-Key", Key);
            return new(app, client, data, builder.Configuration);
        }

        public async Task<Guid> Approve()
        {
            var request = new Local.RecordSharingRequest
            {
                PatientId = Data.Patient.Id, ReceivingPartnerId = "instance-b", RequesterName = "Remote nurse",
                RequesterRole = "Nurse", RequesterContact = "nurse@example.test", Purpose = "Continuing care",
                RecordFromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)), ExpiresAt = DateTime.UtcNow.AddHours(1)
            };
            request.Decide(true, Data.PatientUserId, DateTime.UtcNow);
            Data.Context.Add(request);
            await Data.Context.SaveChangesAsync();
            Data.Context.ChangeTracker.Clear();
            return request.Id;
        }

        public string PortalToken() => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken("test", "test",
            [new Claim(ClaimTypes.NameIdentifier, "portal-user")], expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256)));

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
            Data.Dispose();
        }
    }
}
