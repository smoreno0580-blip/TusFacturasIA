using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceExtractor.Web.Controllers;

[Authorize]
[Route("Tutorial")]
public class TutorialController : Controller
{
    private readonly ITutorialService _tutorialService;
    private readonly SuperAdminService _superAdminService;

    public TutorialController(ITutorialService tutorialService, SuperAdminService superAdminService)
    {
        _tutorialService = tutorialService;
        _superAdminService = superAdminService;
    }

    private async Task<bool> EnsureSuperAdminAsync()
    {
        return await _superAdminService.IsCurrentUserSuperAdminAsync();
    }

    [HttpGet("Manage")]
    public async Task<IActionResult> Manage(int? editId)
    {
        if (!await EnsureSuperAdminAsync())
        {
            return RedirectToAction("AccessDenied", "Account");
        }

        ViewBag.Steps = await _tutorialService.GetAllStepsAsync();
        ViewBag.StatusMessage = TempData["StatusMessage"] as string;

        var model = new TutorialStep
        {
            StepOrder = 1,
            ModuleKey = "BatchInvoices",
            ModuleLabel = "Lotes e Informes",
            TargetRoute = "/BatchInvoices",
            TargetRole = "All",
            IsActive = true
        };

        if (editId.HasValue)
        {
            var found = await _tutorialService.GetByIdAsync(editId.Value);
            if (found is not null)
            {
                model = found;
            }
        }

        return View(model);
    }

    [HttpPost("Save")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(TutorialStep model)
    {
        if (!await EnsureSuperAdminAsync())
        {
            return RedirectToAction("AccessDenied", "Account");
        }

        if (!ModelState.IsValid)
        {
            ViewBag.Steps = await _tutorialService.GetAllStepsAsync();
            return View("Manage", model);
        }

        await _tutorialService.SaveStepAsync(model);
        TempData["StatusMessage"] = "Paso del tutorial guardado correctamente.";
        return RedirectToAction(nameof(Manage));
    }

    [HttpPost("Delete/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        if (!await EnsureSuperAdminAsync())
        {
            return RedirectToAction("AccessDenied", "Account");
        }

        await _tutorialService.DeleteStepAsync(id);
        TempData["StatusMessage"] = "Paso eliminado correctamente.";
        return RedirectToAction(nameof(Manage));
    }
}