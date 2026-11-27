using System.Security.Claims;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class SuperAdminService
    {
        private readonly AppDbContext _context;
        private readonly ICurrentUserService _currentUser;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public SuperAdminService(
            AppDbContext context,
            ICurrentUserService currentUser,
            IHttpContextAccessor httpContextAccessor)
        {
            _context = context;
            _currentUser = currentUser;
            _httpContextAccessor = httpContextAccessor;
        }

        public async Task<string?> GetCurrentUserEmailAsync()
        {
            var claimEmail = _httpContextAccessor.HttpContext?.User?
                .FindFirstValue(ClaimTypes.Email);

            if (!string.IsNullOrWhiteSpace(claimEmail))
                return claimEmail.Trim().ToLowerInvariant();

            if (_currentUser.UserId > 0)
            {
                var dbEmail = await _context.Users
                    .IgnoreQueryFilters()
                    .Where(u => u.Id == _currentUser.UserId)
                    .Select(u => u.Email)
                    .FirstOrDefaultAsync();

                if (!string.IsNullOrWhiteSpace(dbEmail))
                    return dbEmail.Trim().ToLowerInvariant();
            }

            return null;
        }

        public async Task<bool> IsCurrentUserSuperAdminAsync()
        {
            if (!_currentUser.IsAuthenticated)
                return false;

            var normalizedEmail = await GetCurrentUserEmailAsync();
            var accountId = _currentUser.AccountId;

            return await _context.SuperAdmins
                .AsNoTracking()
                .AnyAsync(sa => sa.IsActive &&
                    ((!string.IsNullOrEmpty(normalizedEmail) && sa.Email != null && sa.Email.ToLower() == normalizedEmail) ||
                     (accountId > 0 && sa.AccountId.HasValue && sa.AccountId.Value == accountId)));
        }

        public async Task<List<SuperAdmin>> GetAllAsync()
        {
            return await _context.SuperAdmins
                .OrderByDescending(sa => sa.IsActive)
                .ThenBy(sa => sa.Id)
                .ToListAsync();
        }

        public async Task<(bool Ok, string Error)> AddAsync(string? email, int? accountId, string? fullName, string? notes)
        {
            var cleanEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();
            var cleanAccountId = accountId.HasValue && accountId.Value > 0 ? accountId : null;

            if (cleanEmail is null && cleanAccountId is null)
                return (false, "Debes indicar al menos un correo electrónico o un ID de cuenta madre.");

            var exists = await _context.SuperAdmins.AnyAsync(sa =>
                (cleanEmail != null && sa.Email != null && sa.Email.ToLower() == cleanEmail) ||
                (cleanAccountId != null && sa.AccountId == cleanAccountId));

            if (exists)
                return (false, "Ese correo o cuenta ya está registrado en la tabla de SuperAdmins.");

            _context.SuperAdmins.Add(new SuperAdmin
            {
                Email = cleanEmail,
                AccountId = cleanAccountId,
                FullName = fullName?.Trim(),
                Notes = notes?.Trim(),
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();
            return (true, string.Empty);
        }

        public async Task ToggleActiveAsync(int id)
        {
            var entry = await _context.SuperAdmins.FirstOrDefaultAsync(sa => sa.Id == id);
            if (entry is null) return;

            entry.IsActive = !entry.IsActive;
            await _context.SaveChangesAsync();
        }
    }
}