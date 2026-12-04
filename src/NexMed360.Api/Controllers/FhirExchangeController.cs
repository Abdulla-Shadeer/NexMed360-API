using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexMed360.Application.Fhir;
using NexMed360Api.Common;
using NexMed360Api.Common.Auth;

namespace NexMed360Api.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Authorize]
[Route("api/v{version:apiVersion}/FhirExchange")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FhirExchangeController(IFhirExchangeService service) : ControllerBase
{
    [HttpGet("Partners")]
    [Workspace]
    public ActionResult<Result<List<FhirPartnerDto>>> Partners()
    {
        var result = service.ListPartners(User.FindFirstValue(ClaimTypes.NameIdentifier));
        return Respond(result);
    }

    [HttpGet("Partners/{partnerId}/Patients")]
    [Workspace]
    public async Task<ActionResult<Result<FhirPatientSearchPageDto>>> SearchPatients(string partnerId, [FromQuery] FhirPatientSearchDto filter)
    {
        var result = await service.SearchPatients(partnerId, filter, User.FindFirstValue(ClaimTypes.NameIdentifier));
        return Respond(result);
    }

    [HttpGet("Partners/{partnerId}/Patients/{patientId:guid}/Link")]
    [Workspace]
    public async Task<ActionResult<Result<ExternalPatientLinkDto?>>> GetLink(string partnerId, Guid patientId)
    {
        var result = await service.GetLink(partnerId, patientId, User.FindFirstValue(ClaimTypes.NameIdentifier));
        return Respond(result);
    }

    [HttpPost("Partners/{partnerId}/Patients/{patientId:guid}/Link")]
    [Workspace]
    public async Task<ActionResult<Result<ExternalPatientLinkDto>>> ConfirmLink(string partnerId, Guid patientId, ConfirmExternalPatientLinkDto dto)
    {
        var result = await service.ConfirmLink(partnerId, patientId, dto, User.FindFirstValue(ClaimTypes.NameIdentifier));
        return Respond(result);
    }

    [HttpPost("Partners/{partnerId}/Patients/{patientId:guid}/SharingRequests")]
    [Workspace]
    public async Task<ActionResult<Result<ExternalSharingRequestDto>>> CreateSharingRequest(string partnerId, Guid patientId, CreateExternalSharingRequestDto dto)
    {
        var result = await service.CreateSharingRequest(partnerId, patientId, dto, User.FindFirstValue(ClaimTypes.NameIdentifier));
        return Respond(result);
    }

    [HttpGet("Partners/{partnerId}/Patients/{patientId:guid}/SharingRequests")]
    [Workspace]
    public async Task<ActionResult<Result<List<ExternalSharingRequestDto>>>> GetSharingRequests(string partnerId, Guid patientId)
    {
        var result = await service.GetSharingRequests(partnerId, patientId, User.FindFirstValue(ClaimTypes.NameIdentifier));
        return Respond(result);
    }

    [HttpGet("Partners/{partnerId}/Patients/{patientId:guid}/History")]
    [Workspace]
    public async Task<ActionResult<Result<FhirPatientHistoryDto>>> GetHistory(string partnerId, Guid patientId)
    {
        var result = await service.GetHistory(partnerId, patientId, User.FindFirstValue(ClaimTypes.NameIdentifier));
        return Respond(result);
    }

    private ActionResult<Result<T>> Respond<T>(Result<T> result)
    {
        if (!result.IsSuccess) return StatusCode(result.Error!.HttpStatus, result);
        return Ok(result);
    }
}
