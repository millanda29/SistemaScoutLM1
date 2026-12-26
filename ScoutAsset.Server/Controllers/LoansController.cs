using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScoutAsset.Server.Application.Models.Loans;
using ScoutAsset.Server.Application.Services;
using System.Security.Claims;

namespace ScoutAsset.Server.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class LoansController : ControllerBase
{
    private readonly ILoanService _service;
    private readonly IWebHostEnvironment _env;

    public LoansController(ILoanService service, IWebHostEnvironment env)
    {
        _service = service;
        _env = env;
    }

    private string CurrentUserId =>
        User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        var loans = await _service.GetAllAsync(status, page, pageSize, cancellationToken);
        var result = loans.Select(l => new
        {
            l.Id, l.RequestNumber, l.RequesterId, l.ApproverId, l.Status,
            l.Reason, l.ApprovalType, l.ExpectedExitDate, l.ExpectedReturnDate,
            l.ActualDeliveryDate, l.ActualReturnDate, l.CreatedAt,
            Items = l.Items.Select(i => new
            {
                i.Id, i.ResourceId, i.ConditionAtDelivery, i.ConditionAtReturn,
                ResourceCode = i.Resource?.Code, ResourceName = i.Resource?.Name
            })
        });
        return Ok(result);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id, CancellationToken cancellationToken)
    {
        var loan = await _service.GetByIdAsync(id, cancellationToken);
        if (loan == null) return NotFound();
        return Ok(new
        {
            loan.Id, loan.RequestNumber, loan.RequesterId, loan.ApproverId,
            loan.Status, loan.Reason, loan.ApprovalType, loan.ExpectedExitDate,
            loan.ExpectedReturnDate, loan.ActualDeliveryDate, loan.ActualReturnDate,
            loan.CreatedAt,
            Items = loan.Items.Select(i => new
            {
                i.Id, i.ResourceId, i.ConditionAtDelivery, i.ConditionAtReturn,
                ResourceCode = i.Resource?.Code, ResourceName = i.Resource?.Name
            })
        });
    }

    [Authorize(Roles = "ADMIN,SUPERINTENDENTE,AUXILIAR")]
    [HttpPost]
    public async Task<IActionResult> CreateRequest([FromBody] RequestLoanRequest request)
    {
        try
        {
            var loan = await _service.CreateRequestAsync(request, CurrentUserId);
            return CreatedAtAction(nameof(GetById), new { id = loan.Id }, new
            {
                loan.Id, loan.RequestNumber, loan.RequesterId, loan.Status,
                loan.Reason, loan.ExpectedExitDate, loan.ExpectedReturnDate,
                loan.CreatedAt
            });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [Authorize(Roles = "ADMIN,JEFE_GRUPO")]
    [HttpPatch("{id}/approve")]
    public async Task<IActionResult> Approve(int id, [FromBody] ApproveLoanRequest request)
    {
        try
        {
            await _service.ApproveAsync(id, request, CurrentUserId);
            return NoContent();
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [Authorize(Roles = "ADMIN,JEFE_GRUPO")]
    [HttpPatch("{id}/reject")]
    public async Task<IActionResult> Reject(int id, [FromBody] RejectLoanRequest request)
    {
        try
        {
            await _service.RejectAsync(id, request, CurrentUserId);
            return NoContent();
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [Authorize(Roles = "ADMIN,SUPERINTENDENTE")]
    [HttpPatch("{id}/deliver")]
    public async Task<IActionResult> Deliver(int id)
    {
        try
        {
            await _service.DeliverAsync(id, CurrentUserId);
            return NoContent();
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [Authorize(Roles = "ADMIN,SUPERINTENDENTE")]
    [HttpPatch("{id}/return")]
    public async Task<IActionResult> ReturnLoan(int id, [FromBody] ReturnLoanRequest request)
    {
        try
        {
            await _service.ReturnLoanAsync(id, request, CurrentUserId);
            return NoContent();
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("upload")]
    [Authorize(Roles = "ADMIN,SUPERINTENDENTE,AUXILIAR")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadDocument([FromForm] IFormFile file)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "Archivo no proporcionado o vacío" });

        if (file.Length > 10 * 1024 * 1024)
            return BadRequest(new { message = "El archivo supera el límite máximo de 10 MB" });

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension != ".pdf")
            return BadRequest(new { message = "Solo se permiten documentos PDF" });

        // Validar firma mágica %PDF-
        byte[] header = new byte[5];
        using (var checkStream = file.OpenReadStream())
        {
            var bytesRead = await checkStream.ReadAsync(header.AsMemory(0, 5));
            if (bytesRead < 5 || header[0] != 0x25 || header[1] != 0x50 || header[2] != 0x44 || header[3] != 0x46 || header[4] != 0x2D)
                return BadRequest(new { message = "El contenido del archivo no corresponde a un PDF válido" });
        }

        // Guardar fuera de wwwroot para evitar acceso público sin autenticación
        var uploadsFolder = Path.Combine(_env.ContentRootPath, "App_Data", "uploads", "loans");
        Directory.CreateDirectory(uploadsFolder);

        var fileName = $"{Guid.NewGuid()}{extension}";
        var filePath = Path.Combine(uploadsFolder, fileName);

        using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await file.CopyToAsync(stream);
        }

        var relativePath = $"/api/loans/documents/{fileName}";
        return Ok(new { filePath = relativePath });
    }

    [HttpGet("documents/{fileName}")]
    public IActionResult GetDocument(string fileName)
    {
        var safeFileName = Path.GetFileName(fileName);
        if (string.IsNullOrEmpty(safeFileName) || !safeFileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Nombre de archivo inválido" });

        var uploadsFolder = Path.Combine(_env.ContentRootPath, "App_Data", "uploads", "loans");
        var fullPath = Path.Combine(uploadsFolder, safeFileName);
        if (!System.IO.File.Exists(fullPath))
            return NotFound();

        return PhysicalFile(fullPath, "application/pdf");
    }
}
