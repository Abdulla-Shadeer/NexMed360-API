using Microsoft.Extensions.Options;
using NexMed360.Infrastructure.Fhir;

namespace NexMed360Api.Common;

public sealed class FhirRequestMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IOptionsSnapshot<FhirOptions> options)
    {
        if (!context.Request.Path.StartsWithSegments("/fhir")) { await next(context); return; }

        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        FhirOptions settings;
        try { settings = options.Value; }
        catch (OptionsValidationException)
        {
            await FhirJson.WriteOutcome(response, 503, "FHIR exchange is not available. Please try again later.");
            return;
        }
        if (!settings.Enabled) { await FhirJson.WriteOutcome(response, 404, "FHIR exchange is disabled."); return; }
        if (!context.Request.IsHttps)
        {
            response.Headers.WWWAuthenticate = "ApiKey";
            await FhirJson.WriteOutcome(response, 401, "FHIR exchange requires HTTPS.");
            return;
        }

        var format = context.Request.Query["_format"];
        if (format.Count > 1) { await FhirJson.WriteOutcome(response, 400, "Use one _format value."); return; }
        if (format.Count == 1)
        {
            if (format[0]?.ToLowerInvariant() is not ("json" or "application/json" or FhirJson.ContentType))
            { await FhirJson.WriteOutcome(response, 406, "Only FHIR JSON is supported."); return; }
        }
        else
        {
            try
            {
                var accept = context.Request.GetTypedHeaders().Accept;
                if (accept?.Count > 0 && !accept.Any(value => value.Quality != 0
                    && value.MediaType.Value?.ToLowerInvariant() is FhirJson.ContentType or "application/json" or "application/*" or "*/*"))
                { await FhirJson.WriteOutcome(response, 406, "Only FHIR JSON is supported."); return; }
            }
            catch (FormatException) { await FhirJson.WriteOutcome(response, 400, "Check the Accept header."); return; }
        }

        await next(context);

        // Unmatched routes and unsupported HTTP methods must also return a FHIR error.
        if (!response.HasStarted && response.StatusCode >= 400 && response.ContentType == null)
            await FhirJson.WriteOutcome(response, response.StatusCode, response.StatusCode == 405
                ? "This HTTP method is not supported." : "The requested FHIR resource was not found.");
    }
}
