using NexMed360.Application.Access;
using NexMed360.Application.Fhir;
using NexMed360Api.Common;
using NexMed360Api.Common.Auth;

namespace NexMed360.API.Old.Tests;

public class FhirApplicationRuleTests
{
    [Theory]
    [InlineData(WorkspaceModes.Patient, true)]
    [InlineData(WorkspaceModes.Platform, true)]
    [InlineData(WorkspaceModes.Work, false)]
    public async Task ApplicationRejectsWorkspacesWithoutExchangeAccess(string mode, bool hasPermission)
    {
        var client = new FakeClient();
        var workspace = new WorkspaceAccess();
        workspace.Select(new()
        {
            Mode = mode, OrganizationId = client.Partner.LocalOrganizationId,
            Permissions = hasPermission ? new() { Permissions.ClinicalRecordsRead } : new()
        });
        var service = new FhirExchangeService(client, new FhirHistoryService(client), null!, null!, null!, null!, workspace);
        var result = await service.SearchPatients("peer", new() { Name = "Mary" }, "operator");
        Assert.Equal(403, result.Error!.HttpStatus);
        Assert.Equal(0, client.SearchCalls);
    }

    [Theory]
    [InlineData(-1, 20)]
    [InlineData(10001, 20)]
    [InlineData(0, 0)]
    [InlineData(0, 31)]
    public async Task ApplicationRejectsInvalidSearchPagingBeforeCallingTheAdapter(int offset, int count)
    {
        var client = new FakeClient();
        var service = Exchange(client);
        var result = await service.SearchPatients("peer", new() { Name = "Mary", Offset = offset, Count = count }, "operator");
        Assert.Equal(400, result.Error!.HttpStatus);
        Assert.Equal(0, client.SearchCalls);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(21)]
    [InlineData(10001)]
    public async Task ApplicationRejectsInvalidPeerNextOffsets(int nextOffset)
    {
        var client = new FakeClient();
        client.PatientPage.NextOffset = nextOffset;
        var result = await Exchange(client).SearchPatients("peer", new() { Name = "Mary" }, "operator");
        Assert.Equal(502, result.Error!.HttpStatus);
        Assert.Equal(1, client.SearchCalls);
    }

    [Theory]
    [InlineData("record-patient")]
    [InlineData("prescription-patient")]
    [InlineData("next-patient")]
    [InlineData("source-organization")]
    [InlineData("prescription-condition")]
    [InlineData("prescription-author")]
    [InlineData("medicine")]
    public async Task ApplicationChecksPatientAndSourceRelationshipsOnPlainDtos(string problem)
    {
        var client = new FakeClient();
        if (problem == "record-patient") client.ConditionPage.Items[0].PatientId = "another-patient";
        if (problem == "prescription-patient") client.PrescriptionPage.Items[0].PatientId = "another-patient";
        if (problem == "next-patient") { client.ConditionPage.NextOffset = 30; client.ConditionPage.NextPatientId = "another-patient"; }
        if (problem == "source-organization") client.Role.OrganizationId = Guid.NewGuid().ToString();
        if (problem == "prescription-condition") client.PrescriptionPage.Items[0].ClinicalRecordIds[0] = "another-condition";
        if (problem == "prescription-author") client.PrescriptionPage.Items[0].PractitionerRoleId = "another-role";
        if (problem == "medicine") client.PrescriptionPage.Items[0].MedicineName = "";
        var result = await new FhirHistoryService(client).GetHistory(client.Partner, "patient");
        Assert.Equal(502, result.Error!.HttpStatus);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task ApplicationStopsHistoryAtItsPageLimit()
    {
        var client = new FakeClient { RepeatPages = true };
        var result = await new FhirHistoryService(client).GetHistory(client.Partner, "patient");
        Assert.Equal(502, result.Error!.HttpStatus);
        Assert.Equal(FhirPagingRules.MaxHistoryPages, client.ConditionCalls);
    }

    [Fact]
    public async Task ApplicationStopsHistoryAtItsResultLimit()
    {
        var client = new FakeClient();
        client.ConditionPage.Items.Clear();
        for (var index = 0; index <= FhirPagingRules.MaxResults; index++)
            client.ConditionPage.Items.Add(new() { Id = "record-" + index, PatientId = "patient", PractitionerRoleId = "role" });
        var result = await new FhirHistoryService(client).GetHistory(client.Partner, "patient");
        Assert.Equal(502, result.Error!.HttpStatus);
        Assert.Equal(1, client.ConditionCalls);
    }

    private static FhirExchangeService Exchange(FakeClient client)
    {
        var workspace = new WorkspaceAccess();
        workspace.Select(new() { Mode = WorkspaceModes.Work, OrganizationId = client.Partner.LocalOrganizationId, Permissions = new() { Permissions.ClinicalRecordsRead } });
        return new(client, new FhirHistoryService(client), null!, null!, null!, null!, workspace);
    }

    // No HTTP or Firely types: these tests prove the rules belong to Application.
    private sealed class FakeClient : IFhirPartnerClient
    {
        public FhirPartnerDto Partner { get; } = new() { Id = "peer", Name = "Peer", LocalOrganizationId = Guid.NewGuid(), RemoteOrganizationId = Guid.NewGuid() };
        public FhirPageDto<FhirPatientDto> PatientPage { get; } = new();
        public FhirPageDto<FhirClinicalRecordDto> ConditionPage { get; } = new()
        {
            Items = new() { new() { Id = "condition", PatientId = "patient", PractitionerRoleId = "role" } }
        };
        public FhirPageDto<FhirPrescriptionDto> PrescriptionPage { get; } = new()
        {
            Items = new() { new() { Id = "prescription", PatientId = "patient", PractitionerRoleId = "role", MedicineName = "Medicine", ClinicalRecordIds = new() { "condition" } } }
        };
        public FhirPractitionerRoleDto Role { get; }
        public int SearchCalls { get; private set; }
        public int ConditionCalls { get; private set; }
        public bool RepeatPages { get; set; }

        public FakeClient() => Role = new() { Id = "role", PractitionerId = "practitioner", OrganizationId = Partner.RemoteOrganizationId.ToString() };
        public Result<List<FhirPartnerDto>> ListPartners() => new List<FhirPartnerDto> { Partner };
        public Task<Result<FhirPageDto<FhirPatientDto>>> SearchPatients(string partnerId, FhirPatientSearchDto filter)
        {
            SearchCalls++;
            return Task.FromResult<Result<FhirPageDto<FhirPatientDto>>>(PatientPage);
        }
        public Task<Result<FhirPageDto<FhirClinicalRecordDto>>> GetConditionsPage(string partnerId, string patientId, int offset, int count)
        {
            ConditionCalls++;
            if (RepeatPages)
                return Task.FromResult<Result<FhirPageDto<FhirClinicalRecordDto>>>(new FhirPageDto<FhirClinicalRecordDto>
                {
                    Items = new() { new() { Id = "record-" + offset, PatientId = patientId, PractitionerRoleId = "role" } },
                    NextOffset = offset + count, NextPatientId = patientId
                });
            return Task.FromResult<Result<FhirPageDto<FhirClinicalRecordDto>>>(ConditionPage);
        }
        public Task<Result<FhirPageDto<FhirPrescriptionDto>>> GetPrescriptionsPage(string partnerId, string patientId, int offset, int count)
            => Task.FromResult<Result<FhirPageDto<FhirPrescriptionDto>>>(PrescriptionPage);
        public Task<Result<FhirOrganizationDto>> GetOrganization(string partnerId, string organizationId)
            => Task.FromResult<Result<FhirOrganizationDto>>(new FhirOrganizationDto { Id = organizationId, Name = "Source" });
        public Task<Result<FhirPractitionerRoleDto>> GetPractitionerRole(string partnerId, string roleId)
            => Task.FromResult<Result<FhirPractitionerRoleDto>>(Role);
        public Task<Result<FhirPractitionerDto>> GetPractitioner(string partnerId, string practitionerId)
            => Task.FromResult<Result<FhirPractitionerDto>>(new FhirPractitionerDto { Id = practitionerId, Name = "Author" });
        public Task<Result<FhirPatientDto>> GetPatient(string partnerId, string patientId) => throw new NotSupportedException();
        public Task<Result<ExternalSharingRequestDto>> CreateSharingRequest(string partnerId, CreatePartnerSharingRequestDto request) => throw new NotSupportedException();
        public Task<Result<List<ExternalSharingRequestDto>>> GetSharingRequests(string partnerId, string patientId) => throw new NotSupportedException();
    }
}
