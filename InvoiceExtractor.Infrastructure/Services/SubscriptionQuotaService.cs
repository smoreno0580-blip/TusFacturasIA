using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class SubscriptionQuotaService
    {
        private readonly AppDbContext _context;
        private readonly ICurrentUserService _currentUser;

        public SubscriptionQuotaService(AppDbContext context, ICurrentUserService currentUser)
        {
            _context = context;
            _currentUser = currentUser;
        }

        public int GetDaysRemainingInCurrentMonthUtc()
        {
            var nowUtc = DateTime.UtcNow;
            var firstOfCurrentMonth = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var firstOfNextMonth = firstOfCurrentMonth.AddMonths(1);
            return Math.Max(0, (int)Math.Ceiling((firstOfNextMonth - nowUtc).TotalDays));
        }

        public async Task<SubscriptionQuotaDto> GetCurrentAccountQuotaAsync()
        {
            var accountId = _currentUser.AccountId;
            var nowUtc = DateTime.UtcNow;
            var monthStartUtc = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var nextMonthStartUtc = monthStartUtc.AddMonths(1);

            var rawExtraBalance = Math.Max(0, await _context.AccountDocumentCredits
                .IgnoreQueryFilters()
                .Where(c => c.AccountId == accountId)
                .Select(c => (int?)c.Balance)
                .FirstOrDefaultAsync() ?? 0);

            var planName = await ResolveActivePlanNameAsync(accountId, nowUtc);

            if (string.Equals(planName, "Plan Contador Pro", StringComparison.OrdinalIgnoreCase))
            {
                const int proMonthlyLimit = 1500;
                var usedProDocuments = await _context.InvoiceBatches
                    .IgnoreQueryFilters()
                    .Where(b => b.AccountId == accountId && b.CreatedAt >= monthStartUtc && b.CreatedAt < nextMonthStartUtc)
                    .SumAsync(b => (int?)b.TotalFiles) ?? 0;

                var remainingPlan = Math.Max(0, proMonthlyLimit - usedProDocuments);
                var overflowUsed = Math.Max(0, usedProDocuments - proMonthlyLimit);
                var effectiveExtra = Math.Max(0, rawExtraBalance - overflowUsed);

                return new SubscriptionQuotaDto
                {
                    PlanName = "Plan Contador Pro",
                    IsUnlimited = false,
                    MonthlyLimit = proMonthlyLimit,
                    UsedThisMonth = usedProDocuments,
                    ExtraCreditsBalance = effectiveExtra,
                    TotalAvailable = remainingPlan + effectiveExtra
                };
            }

            if (string.Equals(planName, "Plan PyME", StringComparison.OrdinalIgnoreCase))
            {
                const int pymeMonthlyLimit = 500;
                var usedPymeDocuments = await _context.InvoiceBatches
                    .IgnoreQueryFilters()
                    .Where(b => b.AccountId == accountId && b.CreatedAt >= monthStartUtc && b.CreatedAt < nextMonthStartUtc)
                    .SumAsync(b => (int?)b.TotalFiles) ?? 0;

                var remainingPlan = Math.Max(0, pymeMonthlyLimit - usedPymeDocuments);
                var overflowUsed = Math.Max(0, usedPymeDocuments - pymeMonthlyLimit);
                var effectiveExtra = Math.Max(0, rawExtraBalance - overflowUsed);

                return new SubscriptionQuotaDto
                {
                    PlanName = "Plan PyME",
                    IsUnlimited = false,
                    MonthlyLimit = pymeMonthlyLimit,
                    UsedThisMonth = usedPymeDocuments,
                    ExtraCreditsBalance = effectiveExtra,
                    TotalAvailable = remainingPlan + effectiveExtra
                };
            }

            // Plan Free: máximo 10 documentos de prueba (+ paquetes extra acumulados)
            const int freeTrialLimit = 10;
            var totalUploadedFree = await _context.InvoiceBatches
                .IgnoreQueryFilters()
                .Where(b => b.AccountId == accountId)
                .SumAsync(b => (int?)b.TotalFiles) ?? 0;

            var remainingFree = Math.Max(0, freeTrialLimit - totalUploadedFree);
            var overflowFreeUsed = Math.Max(0, totalUploadedFree - freeTrialLimit);
            var effectiveFreeExtra = Math.Max(0, rawExtraBalance - overflowFreeUsed);

            return new SubscriptionQuotaDto
            {
                PlanName = "Plan Free",
                IsUnlimited = false,
                MonthlyLimit = freeTrialLimit,
                UsedThisMonth = totalUploadedFree,
                ExtraCreditsBalance = effectiveFreeExtra,
                TotalAvailable = remainingFree + effectiveFreeExtra
            };
        }

        public async Task<(bool Allowed, string ErrorMessage, bool RequiresUpgrade, SubscriptionQuotaDto Quota)> ValidateBatchQuotaAsync(int incomingFilesCount)
        {
            var quota = await GetCurrentAccountQuotaAsync();

            if (quota.TotalAvailable <= 0)
            {
                var msg = $"Alcanzaste los documentos incluidos en tu {quota.PlanName} ({quota.UsedThisMonth}/{quota.MonthlyLimit}) y no tienes paquetes adicionales disponibles. Compra un paquete de 300, 700 o 1,500 documentos para continuar.";
                return (false, msg, true, quota);
            }

            if (incomingFilesCount > quota.TotalAvailable)
            {
                var msg = $"El lote tiene {incomingFilesCount} documento(s), pero solo tienes {quota.TotalAvailable} disponible(s) ({quota.ExtraCreditsBalance} extra). Compra un paquete adicional para procesar el lote completo.";
                return (false, msg, true, quota);
            }

            return (true, string.Empty, false, quota);
        }

        private async Task<string> ResolveActivePlanNameAsync(int accountId, DateTime nowUtc)
        {
            var accountUserIds = await _context.Users
                .IgnoreQueryFilters()
                .Where(u => u.AccountId == accountId)
                .Select(u => u.Id)
                .ToListAsync();

            if (accountUserIds.Count > 0)
            {
                var activeSubscription = await _context.UserSubscriptions
                    .IgnoreQueryFilters()
                    .Include(us => us.Plan)
                    .Where(us => accountUserIds.Contains(us.UserId) && us.IsActive && us.StartDate <= nowUtc && us.EndDate >= nowUtc)
                    .OrderByDescending(us => us.Id)
                    .FirstOrDefaultAsync();

                if (!string.IsNullOrWhiteSpace(activeSubscription?.Plan?.Name))
                {
                    return activeSubscription.Plan.Name.Trim();
                }
            }

            var approvedTxPlan = await _context.CreditTransactions
                .IgnoreQueryFilters()
                .Where(t => t.AccountId == accountId &&
                            t.TransactionType == "PLAN_SUBSCRIPTION" &&
                            t.Status == "APPROVED" &&
                            t.TargetPlanName != null)
                .OrderByDescending(t => t.ReviewedAt ?? t.CreatedAt)
                .ThenByDescending(t => t.Id)
                .Select(t => t.TargetPlanName!)
                .FirstOrDefaultAsync();

            return !string.IsNullOrWhiteSpace(approvedTxPlan)
                ? approvedTxPlan.Trim()
                : "Plan Free";
        }
    }
}