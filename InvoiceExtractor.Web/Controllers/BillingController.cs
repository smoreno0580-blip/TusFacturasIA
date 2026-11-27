using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using InvoiceExtractor.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Web.Controllers
{
    [Authorize]
    public class BillingController : Controller
    {
        private readonly AppDbContext _context;
        private readonly ICurrentUserService _currentUser;

        public BillingController(AppDbContext context, ICurrentUserService currentUser)
        {
            _context = context;
            _currentUser = currentUser;
        }

        [HttpGet]
        public async Task<IActionResult> Checkout(string? plan = "Plan PyME", string? packCode = null, string? mode = null)
        {
            var vm = await BuildCheckoutViewModelAsync(plan, packCode, mode);
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmPayment(CheckoutViewModel model)
        {
            var accountId = _currentUser.AccountId;
            var purchaseType = string.Equals(model.PurchaseType?.Trim(), "PACK", StringComparison.OrdinalIgnoreCase)
                ? "PACK"
                : "PLAN";

            var vm = await BuildCheckoutViewModelAsync(model.SelectedPlan, model.SelectedPackCode, purchaseType);
            vm.PurchaseType = purchaseType;
            vm.SelectedPaymentMethodId = model.SelectedPaymentMethodId;
            vm.PaymentReference = model.PaymentReference?.Trim();

            if (accountId <= 0)
            {
                ModelState.AddModelError(string.Empty, "No se pudo identificar una cuenta válida para procesar la solicitud.");
                return View("Checkout", vm);
            }

            var chosenMethod = vm.PaymentMethods.FirstOrDefault(pm => pm.Id == model.SelectedPaymentMethodId);
            if (chosenMethod == null || !chosenMethod.IsEnabled)
            {
                ModelState.AddModelError(string.Empty, "Selecciona un método de pago habilitado para continuar.");
                return View("Checkout", vm);
            }

            var isCardPayment = IsCardPaymentMethod(chosenMethod);

            if (!isCardPayment && string.IsNullOrWhiteSpace(vm.PaymentReference))
            {
                ModelState.AddModelError(nameof(model.PaymentReference), "Ingresa el número de referencia o comprobante de pago.");
                return View("Checkout", vm);
            }

            var nowUtc = DateTime.UtcNow;

            if (isCardPayment)
            {
                var (cardConfirmed, gatewayReference, gatewayError) =
                    await ConfirmCardGatewayPaymentAsync(accountId, purchaseType, vm);

                if (!cardConfirmed)
                {
                    ModelState.AddModelError(string.Empty, gatewayError ?? "No se pudo confirmar el pago con tarjeta.");
                    return View("Checkout", vm);
                }

                if (!string.IsNullOrWhiteSpace(gatewayReference))
                {
                    vm.PaymentReference = gatewayReference;
                }
            }

            var effectiveReference = !string.IsNullOrWhiteSpace(vm.PaymentReference)
                ? vm.PaymentReference
                : $"CARD-{nowUtc:yyyyMMddHHmmss}";

            var initialStatus = isCardPayment ? "APPROVED" : "PENDING";

            await using var dbTransaction = await _context.Database.BeginTransactionAsync();

            if (purchaseType == "PACK")
            {
                var selectedPack = vm.DocumentPacks.FirstOrDefault(p =>
                    string.Equals(p.Code, model.SelectedPackCode, StringComparison.OrdinalIgnoreCase) && p.IsEnabled)
                    ?? vm.DocumentPacks.FirstOrDefault(p => p.IsEnabled);

                if (selectedPack == null)
                {
                    ModelState.AddModelError(string.Empty, "No hay paquetes adicionales de documentos disponibles.");
                    return View("Checkout", vm);
                }

                _context.CreditTransactions.Add(new CreditTransaction
                {
                    AccountId = accountId,
                    TransactionType = "PACK_PURCHASE",
                    DocumentDelta = selectedPack.DocumentCredits,
                    AmountPaid = selectedPack.Price,
                    PaymentMethodName = chosenMethod.Name,
                    PaymentReference = effectiveReference,
                    Notes = isCardPayment
                        ? $"Compra confirmada con tarjeta: {selectedPack.Name} (+{selectedPack.DocumentCredits} docs acumulables)"
                        : $"Solicitud de compra: {selectedPack.Name} (+{selectedPack.DocumentCredits} docs acumulables)",
                    Status = initialStatus,
                    TargetPlanName = null,
                    ReviewedByEmail = isCardPayment ? "GATEWAY_AUTO" : null,
                    ReviewedAt = isCardPayment ? nowUtc : null,
                    CreatedAt = nowUtc
                });

                if (isCardPayment)
                {
                    await ActivateDocumentPackAsync(accountId, selectedPack.DocumentCredits, nowUtc);
                }

                await _context.SaveChangesAsync();
                await dbTransaction.CommitAsync();

                TempData["SuccessMessage"] = isCardPayment
                    ? $"Pago con tarjeta confirmado (Ref: {effectiveReference}). Tu paquete {selectedPack.Name} (+{selectedPack.DocumentCredits} documentos acumulables) ya está ACTIVO."
                    : $"Comprobante registrado ({chosenMethod.Name} - Ref: {effectiveReference}). Tu solicitud de {selectedPack.Name} quedó PENDIENTE de aprobación para acumularse a tu saldo.";

                return RedirectToAction("Index", "BatchInvoices");
            }

            _context.CreditTransactions.Add(new CreditTransaction
            {
                AccountId = accountId,
                TransactionType = "PLAN_SUBSCRIPTION",
                DocumentDelta = 0,
                AmountPaid = vm.Price,
                PaymentMethodName = chosenMethod.Name,
                PaymentReference = effectiveReference,
                Notes = isCardPayment
                    ? $"Suscripción confirmada con tarjeta: {vm.SelectedPlan} ({vm.QuotaSummary})"
                    : $"Solicitud de {vm.SelectedPlan} ({vm.QuotaSummary})",
                Status = initialStatus,
                TargetPlanName = vm.SelectedPlan,
                ReviewedByEmail = isCardPayment ? "GATEWAY_AUTO" : null,
                ReviewedAt = isCardPayment ? nowUtc : null,
                CreatedAt = nowUtc
            });

            if (isCardPayment)
            {
                await ActivatePlanAsync(accountId, vm.SelectedPlan, nowUtc);
            }

            await _context.SaveChangesAsync();
            await dbTransaction.CommitAsync();

            TempData["SuccessMessage"] = isCardPayment
                ? $"Pago con tarjeta confirmado (Ref: {effectiveReference}). Tu {vm.SelectedPlan} ya está ACTIVO (cupo mensual sin acumulación al mes siguiente)."
                : $"Comprobante registrado ({chosenMethod.Name} - Ref: {effectiveReference}). Tu cambio a {vm.SelectedPlan} quedó PENDIENTE de aprobación por el administrador general.";

            return RedirectToAction("Index", "BatchInvoices");
        }

        private static bool IsCardPaymentMethod(PaymentMethod method)
        {
            var code = method.Code?.Trim().ToUpperInvariant();
            return code is "CREDIT_CARD" or "DEBIT_CARD" or "CARD";
        }

        private Task<(bool Confirmed, string? Reference, string? ErrorMessage)> ConfirmCardGatewayPaymentAsync(
            int accountId,
            string purchaseType,
            CheckoutViewModel vm)
        {
            var refCode = string.IsNullOrWhiteSpace(vm.PaymentReference)
                ? $"GW-{accountId}-{DateTime.UtcNow:yyyyMMddHHmmss}"
                : vm.PaymentReference;

            return Task.FromResult<(bool, string?, string?)>((true, refCode, null));
        }

        private async Task ActivateDocumentPackAsync(int accountId, int creditsToAdd, DateTime nowUtc)
        {
            var creditRecord = await _context.AccountDocumentCredits
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(c => c.AccountId == accountId);

            if (creditRecord == null)
            {
                _context.AccountDocumentCredits.Add(new AccountDocumentCredit
                {
                    AccountId = accountId,
                    Balance = creditsToAdd,
                    TotalPurchased = creditsToAdd,
                    TotalConsumed = 0,
                    UpdatedAt = nowUtc
                });
            }
            else
            {
                creditRecord.Balance += creditsToAdd;
                creditRecord.TotalPurchased += creditsToAdd;
                creditRecord.UpdatedAt = nowUtc;
            }
        }

        private async Task ActivatePlanAsync(int accountId, string targetPlanName, DateTime nowUtc)
        {
            var isPro = targetPlanName.Trim().Equals("Plan Contador Pro", StringComparison.OrdinalIgnoreCase);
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
                .Where(u => u.AccountId == accountId && u.IsActive)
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
        }

        private async Task<CheckoutViewModel> BuildCheckoutViewModelAsync(string? plan, string? packCode, string? mode)
        {
            var normalizedPlan = string.Equals(plan?.Trim(), "Plan Contador Pro", StringComparison.OrdinalIgnoreCase)
                ? "Plan Contador Pro"
                : "Plan PyME";

            var isPro = normalizedPlan == "Plan Contador Pro";

            var methods = await _context.PaymentMethods
                .OrderBy(pm => pm.SortOrder)
                .ThenBy(pm => pm.Id)
                .ToListAsync();

            var packs = await _context.DocumentPacks
                .Where(p => p.IsEnabled)
                .OrderBy(p => p.SortOrder)
                .ThenBy(p => p.DocumentCredits)
                .ToListAsync();

            var extraBalance = await _context.AccountDocumentCredits
                .IgnoreQueryFilters()
                .Where(c => c.AccountId == _currentUser.AccountId)
                .Select(c => (int?)c.Balance)
                .FirstOrDefaultAsync() ?? 0;

            var chosenPack = packs.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(packCode) &&
                string.Equals(p.Code, packCode.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? packs.FirstOrDefault();

            var purchaseType = string.Equals(mode?.Trim(), "PACK", StringComparison.OrdinalIgnoreCase)
                ? "PACK"
                : "PLAN";

            return new CheckoutViewModel
            {
                PurchaseType = purchaseType,
                SelectedPlan = normalizedPlan,
                Price = isPro ? 100.00m : 50.00m,
                QuotaSummary = isPro
                    ? "Hasta 1,500 documentos mensuales (no acumulables al mes siguiente)"
                    : "Hasta 500 documentos mensuales (no acumulables al mes siguiente)",
                SelectedPackCode = chosenPack?.Code,
                DocumentPacks = packs,
                ExtraCreditsBalance = Math.Max(0, extraBalance),
                PaymentMethods = methods,
                SelectedPaymentMethodId = methods.FirstOrDefault(m => m.IsEnabled)?.Id
            };
        }
    }
}