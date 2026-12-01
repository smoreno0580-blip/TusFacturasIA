using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class AccountManagementService
    {
        private readonly AppDbContext _context;
        private readonly ICurrentUserService _currentUser;
        private readonly PasswordHasher<User> _passwordHasher = new();

        public AccountManagementService(AppDbContext context, ICurrentUserService currentUser)
        {
            _context = context;
            _currentUser = currentUser;
        }

        public async Task<(bool Ok, string Error, User? User)> RegisterAccountWithAdminAsync(RegisterAccountDto dto)
        {
            var normalizedEmail = dto.Email.Trim().ToLowerInvariant();

            var emailExists = await _context.Users
                .IgnoreQueryFilters()
                .AnyAsync(u => u.Email.ToLower() == normalizedEmail);

            if (emailExists)
                return (false, "Ya existe un usuario registrado con ese correo electrónico.", null);

            var rawPlan = dto.SelectedPlan?.Trim() ?? string.Empty;
            var planName = rawPlan.Equals("Plan Contador Pro", StringComparison.OrdinalIgnoreCase)
                ? "Plan Contador Pro"
                : rawPlan.Equals("Plan PyME", StringComparison.OrdinalIgnoreCase)
                    ? "Plan PyME"
                    : "Plan Free";

            var (defaultPrice, defaultDescription, defaultMaxDocs) = planName switch
            {
                "Plan Contador Pro" => (
                    100.00m,
                    "Plan mensual hasta 1,500 documentos con recargas adicionales disponibles.",
                    1500
                ),
                "Plan PyME" => (
                    50.00m,
                    "Plan mensual hasta 500 documentos con recargas adicionales disponibles.",
                    500
                ),
                _ => (
                    0.00m,
                    "Prueba gratuita hasta 10 documentos cargados.",
                    10
                )
            };

            await using var transaction = await _context.Database.BeginTransactionAsync();

            var account = new Account
            {
                Name = dto.AccountName.Trim(),
                Email = normalizedEmail,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };

            _context.Accounts.Add(account);
            await _context.SaveChangesAsync();

            var adminUser = new User
            {
                AccountId = account.Id,
                FullName = dto.FullName.Trim(),
                Email = normalizedEmail,
                Role = UserRoles.Admin,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };

            adminUser.PasswordHash = _passwordHasher.HashPassword(adminUser, dto.Password);

            _context.Users.Add(adminUser);
            await _context.SaveChangesAsync();

            var plan = await _context.SubscriptionPlans
                .FirstOrDefaultAsync(p => p.Name.ToLower() == planName.ToLower());

            if (plan is null)
            {
                plan = new SubscriptionPlan
                {
                    Name = planName,
                    Description = defaultDescription,
                    Price = defaultPrice,
                    MaxInvoicesPerMonth = defaultMaxDocs,
                    IsActive = true
                };
                _context.SubscriptionPlans.Add(plan);
                await _context.SaveChangesAsync();
            }

            var nowUtc = DateTime.UtcNow;
            var subscription = new UserSubscription
            {
                UserId = adminUser.Id,
                PlanId = plan.Id,
                StartDate = nowUtc,
                EndDate = nowUtc.AddMonths(1),
                IsActive = true
            };

            _context.UserSubscriptions.Add(subscription);
            await _context.SaveChangesAsync();

            await transaction.CommitAsync();

            adminUser.Account = account;
            return (true, string.Empty, adminUser);
        }

        public async Task<(bool Ok, string Error, User? User)> ValidateCredentialsAsync(string email, string password)
        {
            var normalizedEmail = email.Trim().ToLowerInvariant();

            var user = await _context.Users
                .IgnoreQueryFilters()
                .Include(u => u.Account)
                .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail);

            if (user is null || !user.IsActive)
                return (false, "Credenciales inválidas o usuario inactivo.", null);

            if (user.Account is null || !user.Account.IsActive)
                return (false, "La cuenta madre asociada se encuentra inactiva.", null);

            if (!user.AccountId.HasValue || user.AccountId.Value <= 0)
                return (false, "El usuario no tiene una cuenta madre asignada.", null);

            var verification = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
            if (verification == PasswordVerificationResult.Failed)
                return (false, "Credenciales inválidas.", null);

            return (true, string.Empty, user);
        }

        public async Task<List<User>> GetCurrentAccountUsersAsync()
        {
            if (!_currentUser.IsAdmin)
                throw new UnauthorizedAccessException("Solo el rol Admin puede listar los usuarios de la cuenta.");

            return await _context.Users
                .OrderByDescending(u => u.Role == UserRoles.Admin)
                .ThenBy(u => u.FullName)
                .ToListAsync();
        }

        public async Task<(bool Ok, string Error)> CreateUserInCurrentAccountAsync(CreateAccountUserDto dto)
        {
            if (!_currentUser.IsAdmin)
                return (false, "Solo un administrador puede crear usuarios dentro de la cuenta madre.");

            var normalizedEmail = dto.Email.Trim().ToLowerInvariant();

            var emailExists = await _context.Users
                .IgnoreQueryFilters()
                .AnyAsync(u => u.Email.ToLower() == normalizedEmail);

            if (emailExists)
                return (false, "Ya existe un usuario registrado con ese correo electrónico.");

            var assignedRole = string.Equals(dto.Role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase)
                ? UserRoles.Admin
                : UserRoles.User;

            var newUser = new User
            {
                AccountId = _currentUser.AccountId,
                FullName = dto.FullName.Trim(),
                Email = normalizedEmail,
                Role = assignedRole,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };

            newUser.PasswordHash = _passwordHasher.HashPassword(newUser, dto.Password);

            _context.Users.Add(newUser);
            await _context.SaveChangesAsync();

            return (true, string.Empty);
        }

        public async Task<(bool Ok, string Error)> UpdateAccountUserAsync(
            int userId,
            string fullName,
            string role,
            bool isActive,
            string? newPassword,
            int? actingUserId)
        {
            if (!_currentUser.IsAdmin)
                return (false, "Solo un administrador puede editar usuarios dentro de la cuenta madre.");

            if (_currentUser.AccountId <= 0)
                return (false, "Cuenta madre no identificada.");

            if (string.IsNullOrWhiteSpace(fullName))
                return (false, "El nombre completo es obligatorio.");

            var targetUser = await _context.Users
                .FirstOrDefaultAsync(u => u.Id == userId && u.AccountId == _currentUser.AccountId);

            if (targetUser is null)
                return (false, "Usuario no encontrado en la cuenta madre actual.");

            var normalizedRole = string.Equals(role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase)
                ? UserRoles.Admin
                : UserRoles.User;

            // Evitar que el usuario actual se desactive o se quite su propio rol Admin
            if (actingUserId.HasValue && actingUserId.Value == targetUser.Id)
            {
                if (!isActive || normalizedRole != UserRoles.Admin)
                    return (false, "No puedes desactivar tu propia cuenta ni quitarte el rol Admin.");
            }

            // Garantizar que siempre quede al menos un Admin activo en la cuenta
            if (string.Equals(targetUser.Role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase)
                && (normalizedRole != UserRoles.Admin || !isActive))
            {
                var otherActiveAdmins = await _context.Users
                    .CountAsync(u => u.AccountId == _currentUser.AccountId
                                  && u.Id != targetUser.Id
                                  && u.Role == UserRoles.Admin
                                  && u.IsActive);

                if (otherActiveAdmins == 0)
                    return (false, "Debe permanecer al menos un usuario Admin activo en la cuenta madre.");
            }

            targetUser.FullName = fullName.Trim();
            targetUser.Role = normalizedRole;
            targetUser.IsActive = isActive;

            if (!string.IsNullOrWhiteSpace(newPassword))
            {
                if (newPassword.Trim().Length < 6)
                    return (false, "La nueva contraseña debe tener al menos 6 caracteres.");

                targetUser.PasswordHash = _passwordHasher.HashPassword(targetUser, newPassword.Trim());
            }

            await _context.SaveChangesAsync();
            return (true, string.Empty);
        }

        public async Task<(bool Ok, string Error)> DeleteAccountUserAsync(int userId, int? actingUserId)
        {
            if (!_currentUser.IsAdmin)
                return (false, "Solo un administrador puede eliminar usuarios dentro de la cuenta madre.");

            if (_currentUser.AccountId <= 0)
                return (false, "Cuenta madre no identificada.");

            var targetUser = await _context.Users
                .FirstOrDefaultAsync(u => u.Id == userId && u.AccountId == _currentUser.AccountId);

            if (targetUser is null)
                return (false, "Usuario no encontrado en la cuenta madre actual.");

            // Evitar auto-eliminación
            if (actingUserId.HasValue && actingUserId.Value == targetUser.Id)
                return (false, "No puedes eliminar tu propio usuario mientras tienes sesión iniciada.");

            // Evitar eliminar al único Admin activo
            if (string.Equals(targetUser.Role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase))
            {
                var otherActiveAdmins = await _context.Users
                    .CountAsync(u => u.AccountId == _currentUser.AccountId
                                  && u.Id != targetUser.Id
                                  && u.Role == UserRoles.Admin
                                  && u.IsActive);

                if (otherActiveAdmins == 0)
                    return (false, "No puedes eliminar al único usuario Admin activo de la cuenta madre.");
            }

            _context.Users.Remove(targetUser);
            await _context.SaveChangesAsync();
            return (true, string.Empty);
        }
    }
}