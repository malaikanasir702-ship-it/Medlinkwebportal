using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MedLinkPortal.Models;
using MedLinkPortal.Services;

namespace MedLinkPortal.Controllers.Api
{
    [ApiController]
    [Route("api/fhir")]
    public class FhirAdapterController : ControllerBase
    {
        private readonly IFhirAdapterService _fhirService;
        private readonly ApplicationDbContext _db;

        public FhirAdapterController(IFhirAdapterService fhirService, ApplicationDbContext db)
        {
            _fhirService = fhirService;
            _db = db;
        }

        private async Task<bool> IsAuthorizedCallerAsync(string? partnerKey)
        {
            if (User?.Identity?.IsAuthenticated == true && (User.IsInRole("Admin") || User.IsInRole("Doctor")))
                return true;

            if (!string.IsNullOrWhiteSpace(partnerKey))
                return await _db.IntegrationPartners.AsNoTracking().AnyAsync(p => p.ApiKey == partnerKey && p.IsActive);

            return false;
        }

        [HttpGet("Patient/{id}")]
        public async Task<IActionResult> GetPatient(string id, [FromHeader(Name = "X-Partner-Key")] string? partnerKey)
        {
            if (!await IsAuthorizedCallerAsync(partnerKey)) return Unauthorized(new { error = "Authentication or valid X-Partner-Key required." });
            var res = await _fhirService.ExportPatientAsFhirAsync(id);
            return Ok(res);
        }

        [HttpGet("DiagnosticReport/{id:int}")]
        public async Task<IActionResult> GetDiagnosticReport(int id, [FromHeader(Name = "X-Partner-Key")] string? partnerKey)
        {
            if (!await IsAuthorizedCallerAsync(partnerKey)) return Unauthorized(new { error = "Authentication or valid X-Partner-Key required." });
            var res = await _fhirService.ExportDiagnosticReportAsFhirAsync(id);
            return Ok(res);
        }

        [HttpPost("Patient")]
        public async Task<IActionResult> IngestPatient([FromBody] JsonElement fhirJson, [FromHeader(Name = "X-Partner-Key")] string? partnerKey)
        {
            if (!await IsAuthorizedCallerAsync(partnerKey)) return Unauthorized(new { error = "Authentication or valid X-Partner-Key required." });
            try
            {
                var user = await _fhirService.IngestFhirPatientAsync(fhirJson);
                return Created($"/api/fhir/Patient/{user.Id}", new { message = "Patient ingested via FHIR R4", patientId = user.Id });
            }
            catch (Exception ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPost("DiagnosticReport")]
        public async Task<IActionResult> IngestDiagnosticReport([FromBody] JsonElement fhirJson, [FromHeader(Name = "X-Partner-Key")] string? partnerKey)
        {
            if (!await IsAuthorizedCallerAsync(partnerKey)) return Unauthorized(new { error = "Authentication or valid X-Partner-Key required." });
            try
            {
                var doc = await _fhirService.IngestFhirDiagnosticReportAsync(fhirJson, partnerKey ?? "AuthenticatedUser");
                return Created($"/api/fhir/DiagnosticReport/{doc.Id}", new { message = "Diagnostic report ingested into clinical queue", documentId = doc.Id, status = doc.Status });
            }
            catch (Exception ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }
    }
}
