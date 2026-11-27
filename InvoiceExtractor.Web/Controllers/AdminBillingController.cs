using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Infrastructure.Data;
using InvoiceExtractor.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Web.Controllers
{
    [Authorize]
    public class AdminBillingController : Controller
    {
        private readonly AppDbContext _context;
        private readonly SuperAdminService _superAdminService;
        private readonly AiModelConfigService _aiModelConfigService;

        public AdminBillingController(
            AppDbContext context,
            SuperAdminService superAdminService,
            AiModelConfigService aiModelConfigService)
        {
            _context = context;
            _superAdminService = superAdminService;
            _aiModelConfigService = aiModelConfigService;
        }

        [HttpGet]
        public async Task<IActionResult> Index(
            int? editModelId = null,
            int? editPaymentMethodId = null,
            int? editDocumentPackId = null)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var pendingTransactions = await _context.CreditTransactions
                .IgnoreQueryFilters()
                .Where(t => t.Status == "PENDING" &&
                           (t.TransactionType == "PACK_PURCHASE" || t.TransactionType == "PLAN_SUBSCRIPTION"))
                .OrderByDescending(t => t.CreatedAt)
                .ToListAsync();

            var accountIds = pendingTransactions.Select(t => t.AccountId).Distinct().ToList();
            var accountsMap = await _context.Accounts
                .IgnoreQueryFilters()
                .Where(a => accountIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.Name);

            var aiModels = await _aiModelConfigService.GetAllAsync();
            var modelToEdit = editModelId.HasValue
                ? aiModels.FirstOrDefault(m => m.Id == editModelId.Value) ?? new AiModelConfig()
                : new AiModelConfig();

            var paymentMethods = await _context.PaymentMethods
                .OrderBy(pm => pm.SortOrder)
                .ThenBy(pm => pm.Id)
                .ToListAsync();

            var paymentMethodForm = editPaymentMethodId.HasValue
                ? paymentMethods.FirstOrDefault(pm => pm.Id == editPaymentMethodId.Value)
                  ?? new PaymentMethod { SortOrder = paymentMethods.Count + 1, IsEnabled = true }
                : new PaymentMethod { SortOrder = paymentMethods.Count + 1, IsEnabled = true };

            var documentPacks = await _context.DocumentPacks
                .OrderBy(dp => dp.SortOrder)
                .ThenBy(dp => dp.Id)
                .ToListAsync();

            var documentPackForm = editDocumentPackId.HasValue
                ? documentPacks.FirstOrDefault(dp => dp.Id == editDocumentPackId.Value)
                  ?? new DocumentPack { SortOrder = documentPacks.Count + 1, IsEnabled = true }
                : new DocumentPack { SortOrder = documentPacks.Count + 1, IsEnabled = true };

            ViewBag.AccountsMap = accountsMap;
            ViewBag.SuperAdmins = await _superAdminService.GetAllAsync();
            ViewBag.AiModels = aiModels;
            ViewBag.ModelForm = modelToEdit;
            ViewBag.PaymentMethods = paymentMethods;
            ViewBag.PaymentMethodForm = paymentMethodForm;
            ViewBag.DocumentPacks = documentPacks;
            ViewBag.DocumentPackForm = documentPackForm;

            return View(pendingTransactions);
        }

        [HttpGet]
        public async Task<IActionResult> BatchCosts(int? accountId = null, DateTime? fromDate = null, DateTime? toDate = null)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var accounts = await _context.Accounts
                .IgnoreQueryFilters()
                .AsNoTracking()
                .OrderBy(a => a.Name)
                .ToListAsync();

            var query = _context.InvoiceBatches
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AsQueryable();

            if (accountId.HasValue && accountId.Value > 0)
            {
                query = query.Where(b => b.AccountId == accountId.Value);
            }

            if (fromDate.HasValue)
            {
                var startUtc = DateTime.SpecifyKind(fromDate.Value.Date, DateTimeKind.Utc);
                query = query.Where(b => b.BatchDate >= startUtc);
            }

            if (toDate.HasValue)
            {
                var endExclusiveUtc = DateTime.SpecifyKind(toDate.Value.Date.AddDays(1), DateTimeKind.Utc);
                query = query.Where(b => b.BatchDate < endExclusiveUtc);
            }

            var accountLookup = accounts.ToDictionary(a => a.Id, a => a.Name);

            var batches = await query
                .OrderByDescending(b => b.CreatedAt)
                .Select(b => new AdminBatchCostItemDto
                {
                    BatchId = b.Id,
                    AccountId = b.AccountId,
                    ClientName = b.ClientName,
                    FolderName = b.FolderName,
                    BatchDate = b.BatchDate,
                    CreatedAt = b.CreatedAt,
                    TotalFiles = b.TotalFiles,
                    SuccessCount = b.SuccessCount,
                    FailedCount = b.FailedCount,
                    EstimatedCostUsd = b.EstimatedCostUsd,
                    ActualCostUsd = b.ActualCostUsd
                })
                .ToListAsync();

            foreach (var item in batches)
            {
                if (item.AccountId.HasValue && accountLookup.TryGetValue(item.AccountId.Value, out var accountName))
                {
                    item.AccountName = accountName;
                }
            }

            var report = new AdminBatchCostReportDto
            {
                SelectedAccountId = accountId,
                FromDate = fromDate?.Date,
                ToDate = toDate?.Date,
                Accounts = accounts,
                Batches = batches
            };

            return View(report);
        }

        [HttpGet]
        public async Task<IActionResult> TransactionAudit(
            int? accountId = null,
            string? transactionType = null,
            string? status = null,
            string? search = null,
            DateTime? fromDate = null,
            DateTime? toDate = null)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var accounts = await _context.Accounts
                .IgnoreQueryFilters()
                .AsNoTracking()
                .OrderBy(a => a.Name)
                .ToListAsync();

            var query = _context.CreditTransactions
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AsQueryable();

            if (accountId.HasValue && accountId.Value > 0)
            {
                query = query.Where(t => t.AccountId == accountId.Value);
            }

            if (!string.IsNullOrWhiteSpace(transactionType))
            {
                var typeNorm = transactionType.Trim().ToUpperInvariant();
                query = query.Where(t => t.TransactionType.ToUpper() == typeNorm);
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                var statusNorm = status.Trim().ToUpperInvariant();
                query = query.Where(t => t.Status.ToUpper() == statusNorm);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(t =>
                    (t.PaymentReference != null && t.PaymentReference.ToLower().Contains(term)) ||
                    (t.PaymentMethodName != null && t.PaymentMethodName.ToLower().Contains(term)) ||
                    (t.TargetPlanName != null && t.TargetPlanName.ToLower().Contains(term)) ||
                    (t.Notes != null && t.Notes.ToLower().Contains(term)) ||
                    (t.ReviewedByEmail != null && t.ReviewedByEmail.ToLower().Contains(term)));
            }

            if (fromDate.HasValue)
            {
                var startUtc = DateTime.SpecifyKind(fromDate.Value.Date, DateTimeKind.Utc);
                query = query.Where(t => t.CreatedAt >= startUtc);
            }

            if (toDate.HasValue)
            {
                var endExclusiveUtc = DateTime.SpecifyKind(toDate.Value.Date.AddDays(1), DateTimeKind.Utc);
                query = query.Where(t => t.CreatedAt < endExclusiveUtc);
            }

            var accountLookup = accounts.ToDictionary(a => a.Id, a => a.Name);

            var items = await query
                .OrderByDescending(t => t.CreatedAt)
                .ThenByDescending(t => t.Id)
                .Select(t => new TransactionAuditItemDto
                {
                    Id = t.Id,
                    AccountId = t.AccountId,
                    TransactionType = t.TransactionType,
                    Status = t.Status,
                    DocumentDelta = t.DocumentDelta,
                    AmountPaid = t.AmountPaid,
                    PaymentMethodName = t.PaymentMethodName,
                    PaymentReference = t.PaymentReference,
                    TargetPlanName = t.TargetPlanName,
                    BatchId = t.BatchId,
                    Notes = t.Notes,
                    CreatedAt = t.CreatedAt,
                    ReviewedByEmail = t.ReviewedByEmail,
                    ReviewedAt = t.ReviewedAt
                })
                .ToListAsync();

            foreach (var item in items)
            {
                item.AccountName = accountLookup.TryGetValue(item.AccountId, out var accName)
                    ? $"{accName} (#{item.AccountId})"
                    : $"Cuenta #{item.AccountId}";
            }

            var report = new TransactionAuditReportDto
            {
                SelectedAccountId = accountId,
                SelectedTransactionType = string.IsNullOrWhiteSpace(transactionType) ? null : transactionType.Trim().ToUpperInvariant(),
                SelectedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant(),
                SearchTerm = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                FromDate = fromDate?.Date,
                ToDate = toDate?.Date,
                Accounts = accounts,
                Transactions = items
            };

            return View(report);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveDocumentPack(
            int? id,
            string code,
            string name,
            int documentCredits,
            decimal price,
            int sortOrder = 1,
            bool isEnabled = false)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var normalizedCode = (code ?? string.Empty).Trim().ToUpperInvariant().Replace(' ', '_');
            var cleanName = (name ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(normalizedCode) || string.IsNullOrWhiteSpace(cleanName))
            {
                TempData["ErrorMessage"] = "Debes indicar un código y un nombre para el paquete de documentos.";
                return RedirectToAction(nameof(Index), new { editDocumentPackId = id });
            }

            if (documentCredits <= 0)
            {
                TempData["ErrorMessage"] = "La cantidad de créditos de documentos debe ser mayor a 0.";
                return RedirectToAction(nameof(Index), new { editDocumentPackId = id });
            }

            if (price < 0m)
            {
                TempData["ErrorMessage"] = "El precio del paquete no puede ser negativo.";
                return RedirectToAction(nameof(Index), new { editDocumentPackId = id });
            }

            var duplicateCode = await _context.DocumentPacks
                .AnyAsync(dp => dp.Code.ToUpper() == normalizedCode && (!id.HasValue || dp.Id != id.Value));

            if (duplicateCode)
            {
                TempData["ErrorMessage"] = $"Ya existe un paquete con el código '{normalizedCode}'.";
                return RedirectToAction(nameof(Index), new { editDocumentPackId = id });
            }

            if (id.HasValue && id.Value > 0)
            {
                var existing = await _context.DocumentPacks.FirstOrDefaultAsync(dp => dp.Id == id.Value);
                if (existing == null)
                {
                    TempData["ErrorMessage"] = "El paquete indicado no existe.";
                    return RedirectToAction(nameof(Index));
                }

                existing.Code = normalizedCode;
                existing.Name = cleanName;
                existing.DocumentCredits = documentCredits;
                existing.Price = Math.Round(price, 2);
                existing.SortOrder = sortOrder;
                existing.IsEnabled = isEnabled;
            }
            else
            {
                _context.DocumentPacks.Add(new DocumentPack
                {
                    Code = normalizedCode,
                    Name = cleanName,
                    DocumentCredits = documentCredits,
                    Price = Math.Round(price, 2),
                    SortOrder = sortOrder,
                    IsEnabled = isEnabled,
                    CreatedAt = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = id.HasValue && id.Value > 0
                ? $"Paquete '{cleanName}' actualizado."
                : $"Paquete '{cleanName}' registrado en ie_document_packs.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleDocumentPack(int id)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var pack = await _context.DocumentPacks.FirstOrDefaultAsync(dp => dp.Id == id);
            if (pack == null)
            {
                TempData["ErrorMessage"] = "Paquete de documentos no encontrado.";
                return RedirectToAction(nameof(Index));
            }

            pack.IsEnabled = !pack.IsEnabled;
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Paquete '{pack.Name}' {(pack.IsEnabled ? "habilitado" : "deshabilitado")}.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SavePaymentMethod(
            int? id,
            string code,
            string name,
            string? description,
            string? instructions,
            int sortOrder = 1,
            bool isEnabled = false)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var normalizedCode = (code ?? string.Empty).Trim().ToUpperInvariant().Replace(' ', '_');
            var cleanName = (name ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(normalizedCode) || string.IsNullOrWhiteSpace(cleanName))
            {
                TempData["ErrorMessage"] = "Debes indicar un código y un nombre para el método de pago.";
                return RedirectToAction(nameof(Index), new { editPaymentMethodId = id });
            }

            var duplicateCode = await _context.PaymentMethods
                .AnyAsync(pm => pm.Code.ToUpper() == normalizedCode && (!id.HasValue || pm.Id != id.Value));

            if (duplicateCode)
            {
                TempData["ErrorMessage"] = $"Ya existe un método de pago con el código '{normalizedCode}'.";
                return RedirectToAction(nameof(Index), new { editPaymentMethodId = id });
            }

            var nowUtc = DateTime.UtcNow;

            if (id.HasValue && id.Value > 0)
            {
                var existing = await _context.PaymentMethods.FirstOrDefaultAsync(pm => pm.Id == id.Value);
                if (existing == null)
                {
                    TempData["ErrorMessage"] = "El método de pago indicado no existe.";
                    return RedirectToAction(nameof(Index));
                }

                existing.Code = normalizedCode;
                existing.Name = cleanName;
                existing.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
                existing.Instructions = string.IsNullOrWhiteSpace(instructions) ? null : instructions.Trim();
                existing.SortOrder = sortOrder;
                existing.IsEnabled = isEnabled;
                existing.UpdatedAt = nowUtc;
            }
            else
            {
                _context.PaymentMethods.Add(new PaymentMethod
                {
                    Code = normalizedCode,
                    Name = cleanName,
                    Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                    Instructions = string.IsNullOrWhiteSpace(instructions) ? null : instructions.Trim(),
                    SortOrder = sortOrder,
                    IsEnabled = isEnabled,
                    UpdatedAt = nowUtc
                });
            }

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = id.HasValue && id.Value > 0
                ? $"Método de pago '{cleanName}' actualizado."
                : $"Método de pago '{cleanName}' registrado.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TogglePaymentMethod(int id)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var method = await _context.PaymentMethods.FirstOrDefaultAsync(pm => pm.Id == id);
            if (method == null)
            {
                TempData["ErrorMessage"] = "Método de pago no encontrado.";
                return RedirectToAction(nameof(Index));
            }

            method.IsEnabled = !method.IsEnabled;
            method.UpdatedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Método '{method.Name}' {(method.IsEnabled ? "habilitado" : "deshabilitado")}.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Approve(int id)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            await using var dbTx = await _context.Database.BeginTransactionAsync();

            var tx = await _context.CreditTransactions
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(t => t.Id == id);

            if (tx == null || tx.Status != "PENDING")
            {
                TempData["ErrorMessage"] = "La solicitud no existe o ya fue procesada.";
                return RedirectToAction(nameof(Index));
            }

            if (tx.AccountId <= 0)
            {
                TempData["ErrorMessage"] = "La transacción no tiene una cuenta asociada válida.";
                return RedirectToAction(nameof(Index));
            }

            var nowUtc = DateTime.UtcNow;
            var confirmationDetail = "acreditado correctamente.";

            if (tx.TransactionType == "PACK_PURCHASE")
            {
                if (tx.DocumentDelta <= 0)
                {
                    TempData["ErrorMessage"] = "La cantidad de documentos del paquete debe ser mayor a 0.";
                    return RedirectToAction(nameof(Index));
                }

                var credits = await _context.AccountDocumentCredits
                    .IgnoreQueryFilters()
                    .FirstOrDefaultAsync(c => c.AccountId == tx.AccountId);

                if (credits == null)
                {
                    credits = new AccountDocumentCredit
                    {
                        AccountId = tx.AccountId,
                        Balance = 0,
                        TotalPurchased = 0,
                        TotalConsumed = 0,
                        UpdatedAt = nowUtc
                    };
                    _context.AccountDocumentCredits.Add(credits);
                }

                credits.Balance += tx.DocumentDelta;
                credits.TotalPurchased += tx.DocumentDelta;
                credits.UpdatedAt = nowUtc;

                confirmationDetail = $"aprobado (+{tx.DocumentDelta} documentos acumulables agregados al saldo extra).";
            }
            else if (tx.TransactionType == "PLAN_SUBSCRIPTION" && !string.IsNullOrWhiteSpace(tx.TargetPlanName))
            {
                var targetName = tx.TargetPlanName.Trim();
                var isPro = targetName.Equals("Plan Contador Pro", StringComparison.OrdinalIgnoreCase);
                var normalizedPlanName = isPro ? "Plan Contador Pro" : "Plan PyME";
                var planPrice = isPro ? 100.00m : 50.00m;
                var maxDocs = isPro ? 1500 : 500;

                var plan = await _context.SubscriptionPlans
                    .FirstOrDefaultAsync(p => p.Name.ToLower() == normalizedPlanName.ToLower());

                if (plan == null)
                {
                    plan = new SubscriptionPlan
                    {
                        Name = normalizedPlanName,
                        Price = planPrice,
                        MaxInvoicesPerMonth = maxDocs,
                        IsActive = true
                    };
                    _context.SubscriptionPlans.Add(plan);
                    await _context.SaveChangesAsync();
                }

                var accountAdmin = await _context.Users
                    .IgnoreQueryFilters()
                    .Where(u => u.AccountId == tx.AccountId && u.IsActive)
                    .OrderByDescending(u => u.Role == UserRoles.Admin)
                    .ThenBy(u => u.Id)
                    .FirstOrDefaultAsync();

                if (accountAdmin != null)
                {
                    var oldSubs = await _context.UserSubscriptions
                        .IgnoreQueryFilters()
                        .Where(us => us.UserId == accountAdmin.Id && us.IsActive)
                        .ToListAsync();

                    foreach (var s in oldSubs)
                        s.IsActive = false;

                    _context.UserSubscriptions.Add(new UserSubscription
                    {
                        UserId = accountAdmin.Id,
                        PlanId = plan.Id,
                        StartDate = nowUtc,
                        EndDate = nowUtc.AddDays(30),
                        IsActive = true
                    });
                }

                confirmationDetail = $"aprobado ({normalizedPlanName} activado; cupo mensual sin acumulación al mes siguiente).";
            }

            tx.Status = "APPROVED";
            tx.ReviewedByEmail = await _superAdminService.GetCurrentUserEmailAsync() ?? "superadmin";
            tx.ReviewedAt = nowUtc;

            await _context.SaveChangesAsync();
            await dbTx.CommitAsync();

            TempData["SuccessMessage"] = $"Pago #{tx.Id} {confirmationDetail}";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(int id)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var tx = await _context.CreditTransactions
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(t => t.Id == id);

            if (tx == null || tx.Status != "PENDING")
            {
                TempData["ErrorMessage"] = "La solicitud no existe o ya fue procesada.";
                return RedirectToAction(nameof(Index));
            }

            tx.Status = "REJECTED";
            tx.ReviewedByEmail = await _superAdminService.GetCurrentUserEmailAsync() ?? "superadmin";
            tx.ReviewedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Pago #{tx.Id} rechazado.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddSuperAdmin(string? email, int? accountId, string? fullName, string? notes)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var (ok, error) = await _superAdminService.AddAsync(email, accountId, fullName, notes);
            if (!ok)
                TempData["ErrorMessage"] = error;
            else
                TempData["SuccessMessage"] = "SuperAdmin agregado a ie_super_admins.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleSuperAdmin(int id)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            await _superAdminService.ToggleActiveAsync(id);
            TempData["SuccessMessage"] = "Estado del SuperAdmin actualizado.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveAiModel(
            int? id,
            string provider,
            string? endpointUrl,
            string modelCode,
            string displayName,
            string purpose,
            string? apiKey,
            decimal temperature,
            int maxOutputTokens,
            int sortOrder,
            bool isEnabled = false,
            bool setAsDefault = false,
            bool clearApiKey = false,
            string? notes = null)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var (ok, error) = await _aiModelConfigService.UpsertAsync(
                id,
                provider,
                endpointUrl,
                modelCode,
                displayName,
                purpose,
                apiKey,
                clearApiKey,
                temperature,
                maxOutputTokens,
                sortOrder,
                isEnabled,
                setAsDefault,
                notes);

            if (!ok)
                TempData["ErrorMessage"] = error;
            else
                TempData["SuccessMessage"] = id.HasValue && id.Value > 0
                    ? "Modelo de IA actualizado en ie_ai_models."
                    : "Nuevo modelo de IA registrado en ie_ai_models.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetDefaultAiModel(int id)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            var (ok, error) = await _aiModelConfigService.SetDefaultAsync(id);
            if (!ok)
                TempData["ErrorMessage"] = error;
            else
                TempData["SuccessMessage"] = "Modelo predeterminado actualizado.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleAiModel(int id)
        {
            if (!await _superAdminService.IsCurrentUserSuperAdminAsync())
                return Forbid();

            await _aiModelConfigService.ToggleEnabledAsync(id);
            TempData["SuccessMessage"] = "Estado del modelo de IA actualizado.";
            return RedirectToAction(nameof(Index));
        }
    }
}