using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using NexMed360.Application.Fhir;
using NexMed360.Application.Patients;
using NexMed360.Infrastructure;
using NexMed360Api.Common;
using NexMed360Api.Common.Auth;
using NexMed360Api.Common.Exceptions;
using NexMed360Api.Controllers;
using NexMed360Api.Data;
using NexMed360Api.Entities;

namespace NexMed360.API.Old.Tests;

public class FhirExchangeFlowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndependentInstancesExchangeLiveHistoryOnlyAfterLinkAndPatientApproval(bool reverse)
    {
        await using var pair = await Pair.Create();
        var recipient = reverse ? pair.B : pair.A;
        var source = reverse ? pair.A : pair.B;
        var path = recipient.PatientPath(source);
        var originalCount = await recipient.Data.Context.ClinicalRecords.IgnoreQueryFilters().CountAsync();

        var partners = await Read<List<FhirPartnerDto>>(await recipient.Client.GetAsync("/api/v1/FhirExchange/Partners"));
        Assert.Equal(source.Name, Assert.Single(partners).Id);
        var search = await Read<FhirPatientSearchPageDto>(await recipient.Client.GetAsync($"/api/v1/FhirExchange/Partners/{source.Name}/Patients?name=Mary"));
        Assert.Equal(source.Data.Patient.Id.ToString(), Assert.Single(search.Patients).Id);
        Assert.NotEqual(recipient.Data.Patient.Id, source.Data.Patient.Id);
        Assert.Empty(await recipient.Data.Context.ExternalPatientLinks.ToListAsync());
        await Status(await recipient.Client.GetAsync(path + "/History"), HttpStatusCode.Conflict);

        var link = await Read<ExternalPatientLinkDto>(await recipient.Client.PostAsJsonAsync(path + "/Link", new ConfirmExternalPatientLinkDto
        {
            ExternalPatientId = source.Data.Patient.Id.ToString()
        }));
        Assert.Equal(recipient.Data.Patient.Id, link.LocalPatientId);
        Assert.Equal(source.Data.Patient.Id.ToString(), link.ExternalPatientId);
        await Status(await recipient.Client.GetAsync(path + "/History"), HttpStatusCode.Forbidden);

        var request = await Read<ExternalSharingRequestDto>(await recipient.Client.PostAsJsonAsync(path + "/SharingRequests", new
        {
            PractitionerRoleId = recipient.Data.SourceRole.Id, Purpose = "Continuing care",
            RecordFromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            RequesterName = "Untrusted browser value", ReceivingPartnerId = "wrong-partner"
        }));
        Assert.Equal("Pending", request.Status);
        Assert.Equal("Alice Author", request.RequesterName);
        Assert.Equal(source.Data.Patient.Id.ToString(), request.PatientId);

        var saved = await source.Data.Context.RecordSharingRequests.SingleAsync(row => row.Id == request.Id);
        Assert.Equal(recipient.Name, saved.ReceivingPartnerId);
        Assert.Null(saved.ReceivingOrganizationId);
        Assert.Null(saved.PractitionerRoleId);
        await Status(await recipient.Client.GetAsync(path + "/History"), HttpStatusCode.Forbidden);
        using var patientClient = source.PatientClient();
        var inbox = await Read<List<RecordSharingRequestDto>>(await patientClient.GetAsync("/api/v1/RecordSharing"));
        Assert.Equal(request.Id, Assert.Single(inbox).Id);
        Assert.Equal(recipient.Name + " organization", inbox[0].OrganizationName);
        await Read<bool>(await patientClient.PostAsJsonAsync($"/api/v1/RecordSharing/{request.Id}/Decision", new { Approve = true }));

        var requests = await Read<List<ExternalSharingRequestDto>>(await recipient.Client.GetAsync(path + "/SharingRequests"));
        Assert.Equal("Approved", Assert.Single(requests).Status);
        var history = await Read<FhirPatientHistoryDto>(await recipient.Client.GetAsync(path + "/History"));
        Assert.Equal(source.Data.SourceOrganization.Id.ToString(), history.OrganizationId);
        Assert.Equal(source.Data.SourceOrganization.Name, history.OrganizationName);
        var record = Assert.Single(history.Records);
        Assert.Equal(source.Data.Source.Id.ToString(), record.Id);
        Assert.Equal("Source care", record.Diagnosis);
        Assert.Equal("Alice Author", record.PractitionerName);
        Assert.Equal("active", Assert.Single(record.Prescriptions).Status);
        Assert.Equal("order", record.Prescriptions[0].Intent);
        Assert.Equal(source.Data.Patient.Id.ToString(), history.ExternalPatientId);
        Assert.Equal(originalCount, await recipient.Data.Context.ClinicalRecords.IgnoreQueryFilters().CountAsync());
        Assert.Single((await Read<FhirPatientHistoryDto>(await recipient.Client.GetAsync(path + "/History"))).Records);

        await Read<bool>(await patientClient.PostAsync($"/api/v1/RecordSharing/{request.Id}/Revoke", null));
        Assert.Equal("Revoked", Assert.Single(await Read<List<ExternalSharingRequestDto>>(await recipient.Client.GetAsync(path + "/SharingRequests"))).Status);
        await Status(await recipient.Client.GetAsync(path + "/History"), HttpStatusCode.Forbidden);
        Assert.Equal(originalCount, await recipient.Data.Context.ClinicalRecords.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task PatientLinksAreIdempotentAndNeverOverwriteAConflictingIdentity()
    {
        await using var pair = await Pair.Create();
        var path = pair.A.PatientPath(pair.B);
        var selected = new ConfirmExternalPatientLinkDto { ExternalPatientId = pair.B.Data.Patient.Id.ToString() };
        var first = await Read<ExternalPatientLinkDto>(await pair.A.Client.PostAsJsonAsync(path + "/Link", selected));
        var repeated = await Read<ExternalPatientLinkDto>(await pair.A.Client.PostAsJsonAsync(path + "/Link", selected));
        Assert.Equal(first.ConfirmedAt, repeated.ConfirmedAt);
        Assert.Single(await pair.A.Data.Context.ExternalPatientLinks.ToListAsync());
        await Status(await pair.A.Client.PostAsJsonAsync(path + "/Link", new ConfirmExternalPatientLinkDto
        {
            ExternalPatientId = pair.B.Data.Other.Id.ToString()
        }), HttpStatusCode.Conflict);
        var otherLocalPath = path.Replace(pair.A.Data.Patient.Id.ToString(), pair.A.Data.Other.Id.ToString());
        await Status(await pair.A.Client.PostAsJsonAsync(otherLocalPath + "/Link", selected), HttpStatusCode.Conflict);
        var saved = await pair.A.Data.Context.ExternalPatientLinks.SingleAsync();
        Assert.Equal(pair.B.Data.Patient.Id.ToString(), saved.ExternalPatientId);
    }

    [Fact]
    public async Task LocalPermissionsWorkspaceAndConfiguredOrganizationAreRequired()
    {
        await using var pair = await Pair.Create();
        pair.A.Configuration["Fhir:Partners:0:LocalOrganizationId"] = pair.A.Data.ThirdOrganization.Id.ToString();
        Assert.Empty(await Read<List<FhirPartnerDto>>(await pair.A.Client.GetAsync("/api/v1/FhirExchange/Partners")));
        await Status(await pair.A.Client.GetAsync($"/api/v1/FhirExchange/Partners/{pair.B.Name}/Patients?name=Mary"), HttpStatusCode.Forbidden);
        pair.A.Configuration["Fhir:Partners:0:LocalOrganizationId"] = pair.A.Data.SourceOrganization.Id.ToString();

        var role = await pair.A.Data.Context.AccessRoles.SingleAsync(row => row.Name == "Exchange access");
        role.Permissions = new List<string>();
        await pair.A.Data.Context.SaveChangesAsync();
        await Status(await pair.A.Client.GetAsync("/api/v1/FhirExchange/Partners"), HttpStatusCode.Forbidden);
        using var patient = pair.A.PatientClient();
        await Status(await patient.GetAsync("/api/v1/FhirExchange/Partners"), HttpStatusCode.Forbidden);
        using var anonymous = pair.A.App.GetTestClient();
        anonymous.BaseAddress = new("https://a.example");
        await Status(await anonymous.GetAsync("/api/v1/FhirExchange/Partners"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task OnlyAnAssignedPractitionerCanCreateASharingRequest()
    {
        await using var pair = await Pair.Create();
        var path = pair.A.PatientPath(pair.B);
        await Read<ExternalPatientLinkDto>(await pair.A.Client.PostAsJsonAsync(path + "/Link", new ConfirmExternalPatientLinkDto
        {
            ExternalPatientId = pair.B.Data.Patient.Id.ToString()
        }));
        await Status(await pair.A.Client.PostAsJsonAsync(path + "/SharingRequests", new CreateExternalSharingRequestDto
        {
            PractitionerRoleId = pair.A.Data.ReceivingRole.Id, Purpose = "Continuing care"
        }), HttpStatusCode.Forbidden);
        Assert.Empty(await pair.B.Data.Context.RecordSharingRequests.ToListAsync());
        await Status(await pair.A.Client.PostAsJsonAsync(path + "/SharingRequests", new CreateExternalSharingRequestDto
        {
            PractitionerRoleId = pair.A.Data.SourceRole.Id, Purpose = "Continuing care",
            RecordFromDate = new(2026, 12, 10), RecordToDate = new(2026, 12, 1)
        }), HttpStatusCode.BadRequest);
        Assert.Empty(await pair.B.Data.Context.RecordSharingRequests.ToListAsync());
    }

    [Fact]
    public async Task SourceSharingEndpointsRequireThePartnerOperationAndPatientPortalAccess()
    {
        await using var pair = await Pair.Create();
        using var caller = pair.B.App.GetTestClient();
        caller.BaseAddress = new("https://b.example");
        caller.DefaultRequestHeaders.Add("X-Api-Key", pair.B.IncomingKey);
        var request = new CreatePartnerSharingRequestDto
        {
            PatientId = pair.B.Data.Patient.Id.ToString(), RequesterName = "Alice Author",
            RequesterRole = "Practitioner", RequesterContact = "alice@example.test", Purpose = "Continuing care"
        };
        pair.B.Configuration["Fhir:Partners:0:AllowedOperations:2"] = "patients.search";
        await Status(await caller.PostAsJsonAsync("/api/partner/record-sharing", request), HttpStatusCode.Forbidden);
        pair.B.Configuration["Fhir:Partners:0:AllowedOperations:2"] = "sharing.request";
        var user = await pair.B.Data.Context.Users.SingleAsync(row => row.Id == pair.B.Data.PatientUserId);
        user.IsActive = false;
        await pair.B.Data.Context.SaveChangesAsync();
        await Status(await caller.PostAsJsonAsync("/api/partner/record-sharing", request), HttpStatusCode.Conflict);
        Assert.Empty(await pair.B.Data.Context.RecordSharingRequests.ToListAsync());
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var result = await response.Content.ReadFromJsonAsync<Result<T>>();
        Assert.True(result!.IsSuccess, body);
        return result.Data!;
    }

    private static async Task Status(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, body);
    }

    private sealed class Pair(Peer a, Peer b) : IAsyncDisposable
    {
        public Peer A { get; } = a;
        public Peer B { get; } = b;

        public static async Task<Pair> Create()
        {
            var aData = new RecordSharingTests.Fixture();
            var bData = new RecordSharingTests.Fixture();
            Peer? b = null;
            var a = await Peer.Create("instance-a", "instance-b", aData, bData, () => b!.App.GetTestServer().CreateHandler());
            b = await Peer.Create("instance-b", "instance-a", bData, aData, () => a.App.GetTestServer().CreateHandler());
            return new(a, b);
        }

        public async ValueTask DisposeAsync()
        {
            await A.DisposeAsync();
            await B.DisposeAsync();
        }
    }

    private sealed class Peer(string name, WebApplication app, HttpClient client, RecordSharingTests.Fixture data,
        IConfiguration configuration) : IAsyncDisposable
    {
        private const string SigningKey = "test-only-exchange-portal-signing-key-12345678901234567890";
        public string Name { get; } = name;
        public string IncomingKey => Key(Name);
        public WebApplication App { get; } = app;
        public HttpClient Client { get; } = client;
        public RecordSharingTests.Fixture Data { get; } = data;
        public IConfiguration Configuration { get; } = configuration;

        public string PatientPath(Peer peer) => $"/api/v1/FhirExchange/Partners/{peer.Name}/Patients/{Data.Patient.Id}";

        public static async Task<Peer> Create(string name, string peerName, RecordSharingTests.Fixture data,
            RecordSharingTests.Fixture peerData, Func<HttpMessageHandler> handler)
        {
            var practitioner = await data.Context.Practitioners.SingleAsync(row => row.Id == data.SourceRole.PractitionerId);
            var person = await data.Context.People.SingleAsync(row => row.Id == practitioner.PersonId);
            person.Email = "alice@" + name + ".test";
            var user = new ApplicationUser { Id = "operator-" + name, PersonId = person.Id, Person = person, IsActive = true };
            var member = new OrganizationMember { UserId = user.Id, OrganizationId = data.SourceOrganization.Id };
            var access = new AccessRole { OrganizationId = data.SourceOrganization.Id, Name = "Exchange access", Permissions = new() { Permissions.ClinicalRecordsRead } };
            data.SourceOrganization.Name = name + " source hospital";
            data.Context.Update(data.SourceOrganization);
            data.Context.AddRange(user, member, access, new MemberRoleAssignment
            {
                OrganizationId = data.SourceOrganization.Id, OrganizationMemberId = member.Id, AccessRoleId = access.Id
            });
            await data.Context.SaveChangesAsync();
            data.Context.ChangeTracker.Clear();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=127.0.0.1;Port=1;Database=design_only;Username=unused;Password=unused",
                ["Auth:Jwt:Issuer"] = "test", ["Auth:Jwt:Audience"] = "test", ["Auth:Jwt:Signing-Key"] = SigningKey,
                ["Fhir:Enabled"] = "true", ["Fhir:PublicBaseUrl"] = BaseUrl(name) + "/fhir", ["Fhir:IdentifierSystem"] = "urn:" + name + ":patients",
                ["Fhir:Partners:0:Id"] = peerName, ["Fhir:Partners:0:Name"] = peerName + " organization",
                ["Fhir:Partners:0:Contact"] = "peer@example.test", ["Fhir:Partners:0:BaseUrl"] = BaseUrl(peerName),
                ["Fhir:Partners:0:LocalOrganizationId"] = data.SourceOrganization.Id.ToString(),
                ["Fhir:Partners:0:RemoteOrganizationId"] = peerData.SourceOrganization.Id.ToString(),
                ["Fhir:Partners:0:IncomingApiKeyHash"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key(name)))),
                ["Fhir:Partners:0:OutgoingApiKeySecretName"] = "Fhir:Secrets:Peer:Key", ["Fhir:Secrets:Peer:Key"] = Key(peerName),
                ["Fhir:Partners:0:AllowedOperations:0"] = "patients.search", ["Fhir:Partners:0:AllowedOperations:1"] = "records.read",
                ["Fhir:Partners:0:AllowedOperations:2"] = "sharing.request"
            });
            builder.Services.AddNexMed360Infrastructure(builder.Configuration);
            builder.Services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            builder.Services.AddSingleton(data.Options);
            builder.Services.AddHttpClient<IFhirPartnerClient, NexMed360.Infrastructure.Fhir.FhirPartnerClient>().ConfigurePrimaryHttpMessageHandler(handler);
            builder.Services.AddScoped<WorkspaceFilter>();
            builder.Services.AddScoped<GlobalExceptionMiddleware>();
            builder.Services.AddControllers(options => options.Filters.AddService<WorkspaceFilter>()).AddApplicationPart(typeof(FhirController).Assembly);
            builder.Services.AddApiVersioning(options => { options.DefaultApiVersion = new(1, 0); options.AssumeDefaultVersionWhenUnspecified = true; });
            var app = builder.Build();
            app.UseMiddleware<FhirRequestMiddleware>();
            app.UseAuthentication(); app.UseAuthorization();
            app.UseMiddleware<GlobalExceptionMiddleware>(); app.MapControllers();
            await app.StartAsync();
            var client = app.GetTestClient();
            client.BaseAddress = new(BaseUrl(name));
            client.DefaultRequestHeaders.Authorization = new("Bearer", Token(user.Id));
            client.DefaultRequestHeaders.Add("X-Workspace", "work:" + data.SourceOrganization.Id);
            return new(name, app, client, data, builder.Configuration);
        }

        public HttpClient PatientClient()
        {
            var client = App.GetTestClient();
            client.BaseAddress = new(BaseUrl(Name));
            client.DefaultRequestHeaders.Authorization = new("Bearer", Token(Data.PatientUserId));
            client.DefaultRequestHeaders.Add("X-Workspace", "patient");
            return client;
        }

        private static string Token(string userId) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken("test", "test",
            new[] { new Claim(ClaimTypes.NameIdentifier, userId) }, expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256)));
        private static string Key(string name) => "test-only-" + name + "-incoming-key-12345678901234567890";
        private static string BaseUrl(string name) => name == "instance-a" ? "https://a.example" : "https://b.example";

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
            Data.Dispose();
        }
    }
}
