using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Hl7.Fhir.Validation;
using NexMed360.Infrastructure.Fhir;
using Local = NexMed360Api.Entities;

namespace NexMed360.API.Old.Tests;

public class FhirResourceMappingTests
{
    [Theory]
    [InlineData(Local.PrescriptionStatus.Active, "active")]
    [InlineData(Local.PrescriptionStatus.OnHold, "on-hold")]
    [InlineData(Local.PrescriptionStatus.Cancelled, "cancelled")]
    [InlineData(Local.PrescriptionStatus.Completed, "completed")]
    [InlineData(Local.PrescriptionStatus.EnteredInError, "entered-in-error")]
    [InlineData(Local.PrescriptionStatus.Stopped, "stopped")]
    [InlineData(Local.PrescriptionStatus.Draft, "draft")]
    [InlineData(Local.PrescriptionStatus.Unknown, "unknown")]
    public void PrescriptionStatusesUseR4Codes(Local.PrescriptionStatus status, string code)
    {
        var resource = Mapper().MedicationRequest(Prescription(status));
        using var json = System.Text.Json.JsonDocument.Parse(FhirJson.Serialize(resource));
        Assert.Equal(code, json.RootElement.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(Local.PrescriptionIntent.Order, "order")]
    [InlineData(Local.PrescriptionIntent.Proposal, "proposal")]
    [InlineData(Local.PrescriptionIntent.Plan, "plan")]
    [InlineData(Local.PrescriptionIntent.OriginalOrder, "original-order")]
    [InlineData(Local.PrescriptionIntent.ReflexOrder, "reflex-order")]
    [InlineData(Local.PrescriptionIntent.FillerOrder, "filler-order")]
    [InlineData(Local.PrescriptionIntent.InstanceOrder, "instance-order")]
    [InlineData(Local.PrescriptionIntent.Option, "option")]
    public void PrescriptionIntentsUseR4Codes(Local.PrescriptionIntent intent, string code)
    {
        var prescription = Prescription(Local.PrescriptionStatus.Active);
        prescription.Intent = intent;
        using var json = System.Text.Json.JsonDocument.Parse(FhirJson.Serialize(Mapper().MedicationRequest(prescription)));
        Assert.Equal(code, json.RootElement.GetProperty("intent").GetString());
    }

    [Fact]
    public void ClinicalMappingsPreserveFreeTextAndUseOnlyTheDocumentedExtensions()
    {
        var prescription = Prescription(Local.PrescriptionStatus.Active);
        prescription.ClinicalRecord.FollowUpDate = DateTime.UtcNow.AddDays(2);
        prescription.ClinicalRecord.PractitionerNotes = "Review symptoms";
        var condition = Mapper().Condition(prescription.ClinicalRecord);
        Assert.Equal(new[] { FhirResourceMapper.FollowUpDateExtension, FhirResourceMapper.VisitDateExtension }, condition.Extension.Select(extension => extension.Url).Order().ToArray());
        Assert.All(condition.Extension, extension => Assert.IsType<FhirDateTime>(extension.Value));
        Assert.Null(condition.Onset);
        Assert.Null(condition.Abatement);
        Assert.Null(condition.VerificationStatus);
        var medication = Mapper().MedicationRequest(prescription);
        var dosage = Assert.Single(medication.DosageInstruction);
        Assert.Equal("One tablet; 5 days", dosage.Text);
        Assert.Null(dosage.DoseAndRate.FirstOrDefault());
        Assert.Equal(2, dosage.Timing.Repeat.Frequency);
        Assert.Equal(Timing.UnitsOfTime.D, dosage.Timing.Repeat.PeriodUnit);
        Assert.True(Assert.IsType<FhirBoolean>(Assert.Single(medication.Extension).Value).Value);
        Assert.Empty(condition.Validate());
        Assert.Empty(medication.Validate());
        Assert.IsType<Condition>(FhirJsonDeserializer.DEFAULT.DeserializeResource(FhirJson.Serialize(condition)));
    }

    [Theory]
    [InlineData("visit-date", "Condition", "dateTime", FhirResourceMapper.VisitDateExtension)]
    [InlineData("follow-up-date", "Condition", "dateTime", FhirResourceMapper.FollowUpDateExtension)]
    [InlineData("long-term-use", "MedicationRequest", "boolean", FhirResourceMapper.LongTermUseExtension)]
    public void ExtensionDefinitionsMatchTheirResourceContextAndValueType(string name, string context, string valueType, string url)
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FhirExtensions", name + ".json"));
        var definition = Assert.IsType<StructureDefinition>(FhirJsonDeserializer.DEFAULT.DeserializeResource(json));
        Assert.Equal(url, definition.Url);
        Assert.Equal(context, Assert.Single(definition.Context).Expression);
        var value = Assert.Single(definition.Differential.Element, element => element.Path == "Extension.value[x]");
        Assert.Equal(valueType, Assert.Single(value.Type).Code);
        Assert.Empty(definition.Validate());
    }

    private static FhirResourceMapper Mapper() => new(new() { PublicBaseUrl = "https://source.example/fhir", IdentifierSystem = "urn:source:patients" });

    private static Local.Prescription Prescription(Local.PrescriptionStatus status) => new()
    {
        Status = status, MedicineName = "Example medicine", Dosage = "One tablet", Duration = "5 days", TimesPerDay = 2,
        IsLongTermUse = true, ClinicalRecord = new() { PatientId = Guid.NewGuid(), PractitionerRoleId = Guid.NewGuid(), Diagnosis = "Example diagnosis", VisitDate = DateTime.UtcNow }
    };
}
