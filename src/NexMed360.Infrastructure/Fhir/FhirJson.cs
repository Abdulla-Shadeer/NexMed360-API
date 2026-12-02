using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Hl7.Fhir.Validation;
using Microsoft.AspNetCore.Http;

namespace NexMed360.Infrastructure.Fhir;

public static class FhirJson
{
    public const string ContentType = "application/fhir+json";

    public static string Serialize(Resource resource)
    {
        // Serialization alone does not check required fields or FHIR value types.
        if (resource.Validate().Count != 0)
            throw new InvalidOperationException("The FHIR response could not be created.");
        return FhirJsonSerializer.Default.SerializeToString(resource);
    }

    public static OperationOutcome Outcome(int status, string message) => new()
    {
        Issue = [new()
        {
            Severity = OperationOutcome.IssueSeverity.Error,
            Code = status switch
            {
                401 => OperationOutcome.IssueType.Login,
                403 => OperationOutcome.IssueType.Forbidden,
                404 => OperationOutcome.IssueType.NotFound,
                405 or 406 => OperationOutcome.IssueType.NotSupported,
                >= 500 => OperationOutcome.IssueType.Exception,
                _ => OperationOutcome.IssueType.Invalid
            },
            Details = new CodeableConcept { Text = message }
        }]
    };

    public static System.Threading.Tasks.Task WriteOutcome(HttpResponse response, int status, string message)
    {
        response.StatusCode = status;
        response.ContentType = ContentType;
        response.Headers.CacheControl = "no-store";
        return response.WriteAsync(Serialize(Outcome(status, message)));
    }
}
