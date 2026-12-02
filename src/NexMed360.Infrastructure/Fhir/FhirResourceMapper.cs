using System.Globalization;
using Hl7.Fhir.Model;
using NexMed360.Application.Patients;
using NexMed360.Application.Practitioners;
using Local = NexMed360Api.Entities;

namespace NexMed360.Infrastructure.Fhir;

public sealed class FhirResourceMapper(FhirOptions settings)
{
    public const string VisitDateExtension = "https://nexmed360.example/fhir/StructureDefinition/visit-date";
    public const string FollowUpDateExtension = "https://nexmed360.example/fhir/StructureDefinition/follow-up-date";
    public const string LongTermUseExtension = "https://nexmed360.example/fhir/StructureDefinition/long-term-use";

    public Patient Patient(PatientIdentityDto row) => new()
    {
        Id = row.Id.ToString(), Meta = Source(),
        Identifier = [new(settings.IdentifierSystem, row.Id.ToString())],
        Name = [new() { Given = [row.FirstName], Family = row.LastName }],
        BirthDate = row.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Gender = row.Gender.ToLowerInvariant() switch
        {
            "male" => AdministrativeGender.Male,
            "female" => AdministrativeGender.Female,
            "other" => AdministrativeGender.Other,
            _ => AdministrativeGender.Unknown
        },
        Telecom = Contact(row.Email)
    };

    public Condition Condition(Local.ClinicalRecord row)
    {
        var result = new Condition
        {
            Id = row.Id.ToString(), Meta = Source(),
            Subject = Reference("Patient", row.PatientId),
            Code = new CodeableConcept { Text = row.Diagnosis },
            Recorder = Reference("PractitionerRole", row.PractitionerRoleId),
            RecordedDate = DateTimeText(row.CreatedDate),
            Note = Notes(row.PractitionerNotes),
            Extension = [new(VisitDateExtension, new FhirDateTime(DateTimeText(row.VisitDate)))]
        };
        // Visit and follow-up dates are not disease onset or resolution dates.
        if (row.FollowUpDate.HasValue)
            result.Extension.Add(new(FollowUpDateExtension, new FhirDateTime(DateTimeText(row.FollowUpDate))));
        return result;
    }

    public MedicationRequest MedicationRequest(Local.Prescription row)
    {
        var record = row.ClinicalRecord;
        var dosage = new Dosage { Text = string.Join("; ", new[] { row.Dosage, row.Duration }.Where(value => !string.IsNullOrWhiteSpace(value))) };
        if (row.TimesPerDay > 0)
            dosage.Timing = new Timing { Repeat = new() { Frequency = row.TimesPerDay, Period = 1, PeriodUnit = Timing.UnitsOfTime.D } };

        return new()
        {
            Id = row.Id.ToString(), Meta = Source(),
            Status = row.Status switch
            {
                Local.PrescriptionStatus.Active => Hl7.Fhir.Model.MedicationRequest.MedicationrequestStatus.Active,
                Local.PrescriptionStatus.OnHold => Hl7.Fhir.Model.MedicationRequest.MedicationrequestStatus.OnHold,
                Local.PrescriptionStatus.Cancelled => Hl7.Fhir.Model.MedicationRequest.MedicationrequestStatus.Cancelled,
                Local.PrescriptionStatus.Completed => Hl7.Fhir.Model.MedicationRequest.MedicationrequestStatus.Completed,
                Local.PrescriptionStatus.EnteredInError => Hl7.Fhir.Model.MedicationRequest.MedicationrequestStatus.EnteredInError,
                Local.PrescriptionStatus.Stopped => Hl7.Fhir.Model.MedicationRequest.MedicationrequestStatus.Stopped,
                Local.PrescriptionStatus.Draft => Hl7.Fhir.Model.MedicationRequest.MedicationrequestStatus.Draft,
                Local.PrescriptionStatus.Unknown => Hl7.Fhir.Model.MedicationRequest.MedicationrequestStatus.Unknown,
                _ => throw new InvalidOperationException("The prescription status is not supported.")
            },
            Intent = row.Intent switch
            {
                Local.PrescriptionIntent.Proposal => Hl7.Fhir.Model.MedicationRequest.MedicationRequestIntent.Proposal,
                Local.PrescriptionIntent.Plan => Hl7.Fhir.Model.MedicationRequest.MedicationRequestIntent.Plan,
                Local.PrescriptionIntent.OriginalOrder => Hl7.Fhir.Model.MedicationRequest.MedicationRequestIntent.OriginalOrder,
                Local.PrescriptionIntent.ReflexOrder => Hl7.Fhir.Model.MedicationRequest.MedicationRequestIntent.ReflexOrder,
                Local.PrescriptionIntent.FillerOrder => Hl7.Fhir.Model.MedicationRequest.MedicationRequestIntent.FillerOrder,
                Local.PrescriptionIntent.InstanceOrder => Hl7.Fhir.Model.MedicationRequest.MedicationRequestIntent.InstanceOrder,
                Local.PrescriptionIntent.Option => Hl7.Fhir.Model.MedicationRequest.MedicationRequestIntent.Option,
                Local.PrescriptionIntent.Order => Hl7.Fhir.Model.MedicationRequest.MedicationRequestIntent.Order,
                _ => throw new InvalidOperationException("The prescription intent is not supported.")
            },
            Medication = new CodeableConcept { Text = row.MedicineName },
            Subject = Reference("Patient", record.PatientId),
            Requester = Reference("PractitionerRole", record.PractitionerRoleId),
            ReasonReference = [Reference("Condition", record.Id)],
            AuthoredOn = DateTimeText(row.CreatedDate),
            DosageInstruction = [dosage], Note = Notes(row.Notes),
            Extension = [new(LongTermUseExtension, new FhirBoolean(row.IsLongTermUse))]
        };
    }

    public Organization Organization(Local.Organization row) => new()
    {
        Id = row.Id.ToString(), Meta = Source(),
        Identifier = [Identifier("Organization", row.Id)], Name = row.Name,
        Telecom = Contact(phone: row.Phone),
        Address = string.IsNullOrWhiteSpace(row.Street + row.City + row.District) ? [] :
            [new() { Line = string.IsNullOrWhiteSpace(row.Street) ? [] : [row.Street], City = EmptyToNull(row.City), District = EmptyToNull(row.District) }]
    };

    public Practitioner Practitioner(PractitionerProfileDto row)
    {
        var result = new Practitioner
        {
            Id = row.Id.ToString(), Meta = Source(),
            Identifier = [Identifier("Practitioner", row.Id)],
            Name = [new() { Given = [row.FirstName], Family = row.LastName }],
            Telecom = Contact(row.Email, row.PhoneNumber),
            Qualification = string.IsNullOrWhiteSpace(row.Qualifications) ? [] :
                [new() { Code = new CodeableConcept { Text = row.Qualifications } }]
        };
        if (!string.IsNullOrWhiteSpace(row.RegistrationNumber))
            result.Identifier.Add(new Identifier { Value = row.RegistrationNumber });
        return result;
    }

    public PractitionerRole PractitionerRole(Local.PractitionerRole row) => new()
    {
        Id = row.Id.ToString(), Meta = Source(), Active = row.IsActive,
        Practitioner = Reference("Practitioner", row.PractitionerId), Organization = Reference("Organization", row.OrganizationId),
        Code = [new() { Text = row.RoleName }],
        Specialty = string.IsNullOrWhiteSpace(row.Specialty) ? [] : [new() { Text = row.Specialty }],
        Period = row.StartDate.HasValue || row.EndDate.HasValue ? new Period
        {
            Start = row.StartDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            End = row.EndDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        } : null
    };

    public string Url(string resourceType, string id) => $"{settings.PublicBaseUrl.TrimEnd('/')}/{resourceType}/{id}";
    private Meta Source() => new() { Source = settings.PublicBaseUrl.TrimEnd('/') };
    private static ResourceReference Reference(string type, Guid id) => new($"{type}/{id}");
    private Identifier Identifier(string type, Guid id) => new($"{settings.IdentifierSystem.TrimEnd('/')}/{type}", id.ToString());
    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static List<Annotation> Notes(string? value) => string.IsNullOrWhiteSpace(value) ? [] : [new() { Text = value }];

    private static List<ContactPoint> Contact(string? email = null, string? phone = null)
    {
        var result = new List<ContactPoint>();
        if (!string.IsNullOrWhiteSpace(email)) result.Add(new() { System = ContactPoint.ContactPointSystem.Email, Value = email });
        if (!string.IsNullOrWhiteSpace(phone)) result.Add(new() { System = ContactPoint.ContactPointSystem.Phone, Value = phone });
        return result;
    }

    // Database timestamps without a kind are stored as UTC; never apply the server's local timezone.
    private static string? DateTimeText(DateTime? value) => value.HasValue
        ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture) : null;
}
