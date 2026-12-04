using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexMed360.Application.Fhir;
using NexMed360.Infrastructure.Fhir;
using NexMed360Api.Common;

namespace NexMed360Api.Controllers;

// This is a partner application API. It does not claim to be a FHIR Consent endpoint.
[ApiController]
[ApiVersionNeutral]
[Authorize(Policy = FhirPartnerAuthentication.Policy)]
[Route("api/partner/record-sharing")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FhirPartnerSharingController(IFhirPartnerSharingService service) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<Result<ExternalSharingRequestDto>>> Create(CreatePartnerSharingRequestDto dto)
    {
        var result = await service.Create(dto);
        if (!result.IsSuccess) return StatusCode(result.Error!.HttpStatus, result);
        return Ok(result);
    }

    [HttpGet("Patients/{patientId:guid}")]
    public async Task<ActionResult<Result<List<ExternalSharingRequestDto>>>> List(Guid patientId)
    {
        var result = await service.List(patientId);
        if (!result.IsSuccess) return StatusCode(result.Error!.HttpStatus, result);
        return Ok(result);
    }
}
