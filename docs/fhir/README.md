# FHIR R4 mapping notes

Use the base [HL7 FHIR R4 specification](https://hl7.org/fhir/R4/). This is a small read/search API; its `/fhir/metadata` lists supported operations. No national implementation guide or full-profile certification is claimed. Firely checks resource structure and values; it does not replace the application's permission and consent rules.

Patient identifiers use the configured `IdentifierSystem` and Patient GUID. Resource references use the source server's IDs. `meta.source`, Bundle entry URLs, and paging links identify the configured source server. Authorship follows Condition.recorder or MedicationRequest.requester -> PractitionerRole -> Practitioner and Organization.

Diagnosis and medication names remain text. Visit dates are not disease onset dates, and free-text dosages are not guessed quantities. Unknown optional values are omitted. Default patient name search matches a case-insensitive prefix of a given name, family name, or full name; email is an exact case-insensitive match.

## Extensions

These are ordinary, non-modifier R4 extensions, with at most one value per resource. The reserved `.example` namespace identifies this project's demonstration definitions; it does not claim an HL7 standard extension or a public registry.

| Definition | Resource / value | Meaning |
| --- | --- | --- |
| [visit-date](extensions/visit-date.json) | Condition / dateTime | When this clinical visit occurred. Not disease onset. |
| [follow-up-date](extensions/follow-up-date.json) | Condition / dateTime | Suggested follow-up date, when recorded. Not disease resolution. |
| [long-term-use](extensions/long-term-use.json) | MedicationRequest / boolean | The source prescription's long-term-use flag. |

Each JSON file defines the full canonical URL, resource context, and permitted value type. `FhirResourceMapper` uses these URLs and types directly.
