using System.Net;
using System.Text;
using System.Text.Json;
using Hl7.Fhir.Model;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using NexMed360.Application.Fhir;
using NexMed360.Application.Patients;
using NexMed360.Application.Practitioners;
using NexMed360.Infrastructure.Fhir;
using Task = System.Threading.Tasks.Task;
using Local = NexMed360Api.Entities;

namespace NexMed360.API.Old.Tests;

public class FhirPartnerClientTests
{
    [Theory]
    [InlineData("wrong-patient")]
    [InlineData("wrong-prescription-patient")]
    [InlineData("outside-next-url")]
    [InlineData("wrong-patient-next-url")]
    [InlineData("paging-loop")]
    [InlineData("wrong-organization")]
    [InlineData("outside-author")]
    [InlineData("query-in-author-reference")]
    [InlineData("fragment-in-author-reference")]
    [InlineData("wrong-port-next-url")]
    [InlineData("outside-path-next-url")]
    [InlineData("outside-practitioner")]
    [InlineData("wrong-requester")]
    [InlineData("missing-condition")]
    [InlineData("wrong-extension")]
    [InlineData("unknown-modifier")]
    [InlineData("missing-medicine")]
    [InlineData("missing-status")]
    [InlineData("invalid-status")]
    [InlineData("wrong-resource-type")]
    [InlineData("malformed-json")]
    public async Task UnsafeOrInconsistentPeerResponsesAreRejectedWithoutFollowingUntrustedUrls(string problem)
    {
        using var f = new Fixture(problem);
        var result = await f.GetHistory();
        Assert.False(result.IsSuccess);
        Assert.Equal(502, result.Error!.HttpStatus);
        Assert.Null(result.Data);
        Assert.All(f.Handler.Requests, uri => Assert.Equal("peer.example", uri.Host));
        Assert.DoesNotContain(Fixture.Key, JsonSerializer.Serialize(result));
        Assert.True(f.Handler.Requests.Count < 10);
    }

    [Theory]
    [InlineData("outside-full-url")]
    [InlineData("duplicate-record")]
    public async Task UnusedMetadataAndOverlappingPagesDoNotBreakHistory(string response)
    {
        using var f = new Fixture(response);
        var result = await f.GetHistory();
        Assert.True(result.IsSuccess, result.Error?.Description);
        Assert.Single(result.Data!.Records);
        Assert.All(f.Handler.Requests, uri => Assert.Equal("peer.example", uri.Host));
    }

    [Fact]
    public async Task LiveHistoryFollowsValidPagesAndPreservesSourceAuthorAndPrescriptionData()
    {
        using var f = new Fixture("paged-history");
        var result = await f.GetHistory();
        Assert.True(result.IsSuccess, result.Error?.Description);
        Assert.Equal(2, result.Data!.Records.Count);
        Assert.Equal(f.OrganizationId.ToString(), result.Data.OrganizationId);
        Assert.Equal("Peer hospital", result.Data.OrganizationName);
        Assert.All(result.Data.Records, record => Assert.Equal("Alice Author", record.PractitionerName));
        var prescription = Assert.Single(result.Data.Records[0].Prescriptions);
        Assert.Equal("Test medicine", prescription.MedicineName);
        Assert.Equal("One tablet; 5 days", prescription.DosageText);
        Assert.Equal(2, prescription.TimesPerDay);
        Assert.Equal("active", prescription.Status);
        Assert.All(f.Handler.Keys, key => Assert.Equal(Fixture.Key, key));
        Assert.All(f.Handler.Requests, uri => Assert.Equal(Uri.UriSchemeHttps, uri.Scheme));
        Assert.Equal(8, f.Handler.Requests.Count);
    }

    [Fact]
    public async Task PatientSearchEscapesValuesAndReturnsAnOffsetInsteadOfAPeerUrl()
    {
        using var f = new Fixture("patient-page");
        var filter = new FhirPatientSearchDto { Name = "Mary &identifier=wrong" };
        var result = await f.Client.SearchPatients("peer", filter);
        Assert.True(result.IsSuccess, result.Error?.Description);
        Assert.Equal(f.PatientId.ToString(), Assert.Single(result.Data!.Items).Id);
        Assert.Equal(20, result.Data.NextOffset);
        var query = QueryHelpers.ParseQuery(Assert.Single(f.Handler.Requests).Query);
        Assert.Equal(filter.Name, query["name"].ToString());
        Assert.False(query.ContainsKey("identifier"));
    }

    [Fact]
    public async Task TransportDoesNotApplyApplicationPagingLimits()
    {
        using var f = new Fixture("normal");
        var result = await f.Client.SearchPatients("peer", new FhirPatientSearchDto { Name = "Mary", Count = 31, Offset = -1 });
        Assert.True(result.IsSuccess, result.Error?.Description);
        var query = QueryHelpers.ParseQuery(Assert.Single(f.Handler.Requests).Query);
        Assert.Equal("31", query["_count"].ToString());
        Assert.Equal("-1", query["_offset"].ToString());
    }

    [Fact]
    public async Task NextOffsetIsParsedWithoutApplyingApplicationBounds()
    {
        using var f = new Fixture("negative-next-offset");
        var result = await f.Client.SearchPatients("peer", new FhirPatientSearchDto { Name = "Mary" });
        Assert.True(result.IsSuccess, result.Error?.Description);
        Assert.Equal(-1, result.Data!.NextOffset);
    }

    [Fact]
    public async Task PatientReadsRequireTheRequestedResourceIdentity()
    {
        using var f = new Fixture("wrong-patient-read");
        var result = await f.Client.GetPatient("peer", f.PatientId.ToString());
        Assert.Equal(502, result.Error!.HttpStatus);
        Assert.Null(result.Data);
    }

    [Theory]
    [InlineData(401, 403)]
    [InlineData(403, 403)]
    [InlineData(404, 404)]
    [InlineData(409, 409)]
    [InlineData(429, 503)]
    [InlineData(500, 503)]
    [InlineData(302, 502)]
    public async Task PartnerErrorsReturnSimpleMessagesWithoutForwardingTheirBody(int remoteStatus, int expectedStatus)
    {
        using var f = new Fixture("status-" + remoteStatus);
        var result = await f.Client.GetPatient("peer", f.PatientId.ToString());
        Assert.Equal(expectedStatus, result.Error!.HttpStatus);
        Assert.DoesNotContain("private-error", JsonSerializer.Serialize(result));
        Assert.Single(f.Handler.Requests);
    }

    [Theory]
    [InlineData("timeout", 504)]
    [InlineData("outage", 503)]
    [InlineData("html", 502)]
    [InlineData("oversized", 503)]
    public async Task NetworkAndFormatFailuresReturnSafeErrors(string problem, int expectedStatus)
    {
        using var f = new Fixture(problem);
        var result = await f.Client.GetPatient("peer", f.PatientId.ToString());
        Assert.False(result.IsSuccess);
        Assert.Equal(expectedStatus, result.Error!.HttpStatus);
        Assert.DoesNotContain("private-error", JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData("missing-key")]
    [InlineData("disabled")]
    [InlineData("invalid-key")]
    public async Task InvalidConnectionSettingsDoNotSendARequest(string problem)
    {
        using var f = new Fixture(problem);
        var result = await f.Client.GetPatient("peer", f.PatientId.ToString());
        Assert.Equal(503, result.Error!.HttpStatus);
        Assert.Empty(f.Handler.Requests);
    }

    [Fact]
    public async Task OutgoingSecretsAreReadAgainAndNeverIncludedInPartnerLists()
    {
        using var f = new Fixture("normal");
        Assert.True((await f.Client.GetPatient("peer", f.PatientId.ToString())).IsSuccess);
        var rotated = new string('r', 48);
        f.Configuration["Fhir:Secrets:Peer:Key"] = rotated;
        Assert.True((await f.Client.GetPatient("peer", f.PatientId.ToString())).IsSuccess);
        Assert.Equal(new[] { Fixture.Key, rotated }, f.Handler.Keys);
        var json = JsonSerializer.Serialize(f.Client.ListPartners().Data);
        Assert.DoesNotContain(Fixture.Key, json);
        Assert.DoesNotContain("IncomingApiKeyHash", json);
        Assert.DoesNotContain("OutgoingApiKeySecretName", json);
    }

    private sealed class Fixture : IDisposable
    {
        public const string Key = "test-only-outbound-key-123456789012345678901234567890";
        public Guid PatientId { get; } = Guid.NewGuid();
        public Guid OrganizationId { get; } = Guid.NewGuid();
        private Guid RoleId { get; } = Guid.NewGuid();
        private Guid PractitionerId { get; } = Guid.NewGuid();
        private Guid RecordId { get; } = Guid.NewGuid();
        public IConfiguration Configuration { get; }
        public StubHandler Handler { get; }
        public FhirPartnerClient Client { get; }
        private readonly HttpClient http;

        public Fixture(string problem)
        {
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Fhir:Secrets:Peer:Key"] = problem == "missing-key" ? null : problem == "invalid-key" ? new string('a', 40) + "\r\n" : Key
            }).Build();
            var settings = new FhirOptions
            {
                Enabled = problem != "disabled", PublicBaseUrl = "https://local.example/fhir", IdentifierSystem = "urn:local:patients",
                Partners = new List<FhirPartnerOptions> { new()
                {
                    Id = "peer", Name = "Peer", Contact = "peer@example.test", BaseUrl = "https://peer.example",
                    LocalOrganizationId = Guid.NewGuid(), RemoteOrganizationId = OrganizationId,
                    OutgoingApiKeySecretName = "Fhir:Secrets:Peer:Key", IncomingApiKeyHash = new string('a', 64)
                } }
            };
            Handler = new StubHandler(request => Respond(request, problem));
            http = new HttpClient(Handler);
            Client = new FhirPartnerClient(http, new Snapshot(settings), Configuration);
        }

        private HttpResponseMessage Respond(HttpRequestMessage request, string problem)
        {
            if (problem == "timeout") throw new TaskCanceledException("private-error");
            if (problem == "outage") throw new HttpRequestException("private-error");
            if (problem == "html") return Response("<html>private-error</html>", "text/html");
            if (problem == "oversized") return Response(new string('x', 2 * 1024 * 1024 + 1), FhirJson.ContentType);
            if (problem.StartsWith("status-")) return new HttpResponseMessage((HttpStatusCode)int.Parse(problem[7..]))
            {
                Content = new StringContent("private-error"), Headers = { Location = new Uri("https://untrusted.example/steal") }
            };

            var mapper = new FhirResourceMapper(new() { PublicBaseUrl = "https://peer.example/fhir", IdentifierSystem = "urn:peer:patients" });
            var record = new Local.ClinicalRecord { Id = RecordId, PatientId = PatientId, OrganizationId = OrganizationId, PractitionerRoleId = RoleId, Diagnosis = "Source care", VisitDate = DateTime.UtcNow.AddDays(-1) };
            var condition = mapper.Condition(record);
            var prescription = mapper.MedicationRequest(new Local.Prescription
            {
                MedicineName = "Test medicine", Dosage = "One tablet", Duration = "5 days", TimesPerDay = 2, ClinicalRecord = record,
                ClinicalRecordId = record.Id, OrganizationId = OrganizationId
            });
            var role = mapper.PractitionerRole(new Local.PractitionerRole { Id = RoleId, OrganizationId = OrganizationId, PractitionerId = PractitionerId });
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/fhir/Patient"))
            {
                var patient = mapper.Patient(new PatientIdentityDto(PatientId, "Mary", "Patient", new(2000, 1, 1), "Other", "mary@example.test"));
                if (problem == "wrong-patient-read") patient.Id = Guid.NewGuid().ToString();
                if (path == "/fhir/Patient")
                {
                    var bundle = Bundle(patient);
                    if (problem == "negative-next-offset") bundle.Link.Add(new() { RelationString = "next", Url = "https://peer.example/fhir/Patient?_offset=-1" });
                    if (problem == "patient-page") bundle.Link.Add(new() { RelationString = "next", Url = "https://peer.example/fhir/Patient?name=Mary&_count=20&_offset=20" });
                    return Json(bundle);
                }
                return Json(patient);
            }
            if (path == "/fhir/Condition")
            {
                if (problem == "wrong-patient") condition.Subject = new("Patient/" + Guid.NewGuid());
                if (problem == "outside-author") condition.Recorder = new("https://untrusted.example/fhir/PractitionerRole/" + RoleId);
                if (problem == "query-in-author-reference") condition.Recorder = new($"https://peer.example/fhir/PractitionerRole/{RoleId}?extra=value");
                if (problem == "fragment-in-author-reference") condition.Recorder = new($"https://peer.example/fhir/PractitionerRole/{RoleId}#extra");
                if (problem == "unknown-modifier") condition.ModifierExtension.Add(new("https://peer.example/unknown-modifier", new FhirBoolean(true)));
                var bundle = Bundle(condition);
                if (problem == "outside-full-url") bundle.Entry[0].FullUrl = "https://untrusted.example/fhir/Condition/" + condition.Id;
                if (problem == "outside-next-url") bundle.Link.Add(new() { RelationString = "next", Url = "https://untrusted.example/fhir/Condition?patient=Patient/" + PatientId });
                if (problem == "wrong-patient-next-url") bundle.Link.Add(new() { RelationString = "next", Url = "https://peer.example/fhir/Condition?patient=Patient/another-patient" });
                if (problem == "wrong-port-next-url") bundle.Link.Add(new() { RelationString = "next", Url = "https://peer.example:8443/fhir/Condition?patient=Patient/" + PatientId });
                if (problem == "outside-path-next-url") bundle.Link.Add(new() { RelationString = "next", Url = "https://peer.example/api/unrelated?patient=Patient/" + PatientId });
                if (problem == "paging-loop") bundle.Link.Add(new() { RelationString = "next", Url = request.RequestUri.AbsoluteUri });
                if (problem is "duplicate-record" or "paged-history")
                {
                    var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
                    if (!query.ContainsKey("_offset") || query["_offset"].ToString() == "0")
                        bundle.Link.Add(new() { RelationString = "next", Url = $"https://peer.example/fhir/Condition?patient=Patient/{PatientId}&_count=30&_offset=30" });
                    else if (problem == "paged-history") condition.Id = Guid.NewGuid().ToString();
                }
                if (problem == "malformed-json") return Response("{not-json}", FhirJson.ContentType);
                if (problem == "wrong-resource-type") return Json(FhirJson.Outcome(400, "private-error"));
                return Json(bundle);
            }
            if (path == "/fhir/MedicationRequest")
            {
                if (problem == "wrong-prescription-patient") prescription.Subject = new("Patient/another-patient");
                if (problem == "wrong-requester") prescription.Requester = new("PractitionerRole/another-role");
                if (problem == "missing-condition") prescription.ReasonReference = new() { new("Condition/another-record") };
                if (problem == "wrong-extension") prescription.Extension[0].Value = new FhirString("wrong-type");
                var json = FhirJson.Serialize(Bundle(prescription));
                if (problem == "missing-medicine") json = json.Replace("\"text\":\"Test medicine\"", "");
                if (problem == "missing-status") json = json.Replace("\"status\":\"active\",", "");
                if (problem == "invalid-status") json = json.Replace("\"status\":\"active\"", "\"status\":\"not-a-status\"");
                return Response(json, FhirJson.ContentType);
            }
            if (path.StartsWith("/fhir/Organization/")) return Json(mapper.Organization(new Local.Organization { Id = OrganizationId, Name = "Peer hospital" }));
            if (path.StartsWith("/fhir/PractitionerRole/"))
            {
                if (problem == "wrong-organization") role.Organization = new("Organization/another-organization");
                if (problem == "outside-practitioner") role.Practitioner = new("https://untrusted.example/fhir/Practitioner/" + PractitionerId);
                return Json(role);
            }
            if (path.StartsWith("/fhir/Practitioner/")) return Json(mapper.Practitioner(new PractitionerProfileDto(PractitionerId, "Alice", "Author", "alice@example.test", null, null, null)));
            throw new InvalidOperationException("Unexpected test URL: " + path);
        }

        private static Bundle Bundle(Resource resource) => new()
        {
            Type = Hl7.Fhir.Model.Bundle.BundleType.Searchset,
            Entry = new List<Hl7.Fhir.Model.Bundle.EntryComponent> { new() { Resource = resource } }
        };
        private static HttpResponseMessage Json(Resource resource) => Response(FhirJson.Serialize(resource), FhirJson.ContentType);
        private static HttpResponseMessage Response(string body, string contentType) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, contentType) };

        public Task<NexMed360Api.Common.Result<FhirPatientHistoryDto>> GetHistory()
        {
            var partner = new FhirPartnerDto { Id = "peer", Name = "Peer", RemoteOrganizationId = OrganizationId };
            return new FhirHistoryService(Client).GetHistory(partner, PatientId.ToString());
        }

        public void Dispose() => http.Dispose();
    }

    private sealed class Snapshot(FhirOptions value) : IOptionsSnapshot<FhirOptions>
    {
        public FhirOptions Value => value;
        public FhirOptions Get(string? name) => value;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();
        public List<string> Keys { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            Keys.Add(request.Headers.GetValues("X-Api-Key").Single());
            Assert.False(request.Headers.Contains("X-Workspace"));
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(respond(request));
        }
    }
}
