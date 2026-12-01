using System.Security.Claims;
using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using InvoiceExtractor.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Web.Controllers
{
    public class AccountController : Controller
    {
        private readonly AccountManagementService _accountService;

        public AccountController(AccountManagementService accountService)
        {
            _accountService = accountService;
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult Login(string? returnUrl = null)
        {
            ViewData["ReturnUrl"] = returnUrl;
            return View(new LoginDto());
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginDto model, string? returnUrl = null)
        {
            if (!ModelState.IsValid)
                return View(model);

            var (ok, error, user) = await _accountService.ValidateCredentialsAsync(model.Email, model.Password);
            if (!ok || user is null)
            {
                ModelState.AddModelError(string.Empty, error);
                return View(model);
            }

            await SignInUserAsync(user);

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);

            return RedirectToAction("Index", "BatchInvoices");
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult Register(string? plan = null)
        {
            var normalized = plan?.Trim() ?? string.Empty;
            var selectedPlan = normalized.Equals("Plan Contador Pro", StringComparison.OrdinalIgnoreCase)
                ? "Plan Contador Pro"
                : normalized.Equals("Plan PyME", StringComparison.OrdinalIgnoreCase)
                    ? "Plan PyME"
                    : "Plan Free";

            return View(new RegisterAccountDto { SelectedPlan = selectedPlan });
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(RegisterAccountDto model)
        {
            if (!ModelState.IsValid)
                return View(model);

            var requestedPlan = string.IsNullOrWhiteSpace(model.SelectedPlan)
                ? "Plan Free"
                : model.SelectedPlan.Trim();

            // Se crea la cuenta madre inicialmente con Plan Free (hasta 10 documentos);
            // los planes pagos se activan tras confirmar el pago en Billing/Checkout.
            model.SelectedPlan = "Plan Free";

            var (ok, error, adminUser) = await _accountService.RegisterAccountWithAdminAsync(model);
            if (!ok || adminUser is null)
            {
                model.SelectedPlan = requestedPlan;
                ModelState.AddModelError(string.Empty, error);
                return View(model);
            }

            await SignInUserAsync(adminUser);

            if (requestedPlan.Equals("Plan PyME", StringComparison.OrdinalIgnoreCase) ||
                requestedPlan.Equals("Plan Contador Pro", StringComparison.OrdinalIgnoreCase))
            {
                return RedirectToAction("Checkout", "Billing", new { plan = requestedPlan });
            }

            return RedirectToAction("Index", "BatchInvoices");
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult AccessDenied()
        {
            return View();
        }

        [HttpGet]
        [Authorize(Roles = UserRoles.Admin)]
        public async Task<IActionResult> Company(
            [FromServices] AppDbContext context,
            [FromServices] ICurrentUserService currentUser)
        {
            var account = await context.Accounts
                .FirstOrDefaultAsync(a => a.Id == currentUser.AccountId);

            if (account is null)
                return NotFound();

            return View(account);
        }

        [HttpPost]
        [Authorize(Roles = UserRoles.Admin)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Company(
            Account model,
            IFormFile? logoFile,
            [FromServices] AppDbContext context,
            [FromServices] ICurrentUserService currentUser,
            [FromServices] IWebHostEnvironment env)
        {
            var account = await context.Accounts
                .FirstOrDefaultAsync(a => a.Id == currentUser.AccountId);

            if (account is null)
                return NotFound();

            var companyName = model.Name?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(companyName))
            {
                TempData["ErrorMessage"] = "El nombre de la empresa o firma contable es obligatorio.";
                return View(account);
            }

            account.Name = companyName;
            account.Email = string.IsNullOrWhiteSpace(model.Email) ? null : model.Email.Trim();
            account.TaxId = string.IsNullOrWhiteSpace(model.TaxId) ? null : model.TaxId.Trim();
            account.Phone = string.IsNullOrWhiteSpace(model.Phone) ? null : model.Phone.Trim();
            account.Address = string.IsNullOrWhiteSpace(model.Address) ? null : model.Address.Trim();

            if (logoFile is not null && logoFile.Length > 0)
            {
                const long maxBytes = 2 * 1024 * 1024; // 2 MB
                var allowedExtensions = new[] { ".png", ".jpg", ".jpeg", ".webp" };
                var ext = Path.GetExtension(logoFile.FileName).ToLowerInvariant();

                if (!allowedExtensions.Contains(ext))
                {
                    TempData["ErrorMessage"] = "Solo se permiten logos en formato PNG, JPG, JPEG o WEBP.";
                    return View(account);
                }

                if (logoFile.Length > maxBytes)
                {
                    TempData["ErrorMessage"] = "El archivo del logo no debe superar los 2 MB.";
                    return View(account);
                }

                var folderRelative = Path.Combine("uploads", "accounts", account.Id.ToString());
                var folderPhysical = Path.Combine(env.WebRootPath, folderRelative);
                Directory.CreateDirectory(folderPhysical);

                var fileName = $"logo{ext}";
                var physicalPath = Path.Combine(folderPhysical, fileName);

                await using var stream = new FileStream(physicalPath, FileMode.Create);
                await logoFile.CopyToAsync(stream);

                account.LogoPath = $"/{folderRelative.Replace('\\', '/')}/{fileName}";
            }

            account.UpdatedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();

            // Refresca el claim AccountName en la sesión actual si cambió el nombre
            var currentClaims = User.Claims.Where(c => c.Type != "AccountName").ToList();
            currentClaims.Add(new Claim("AccountName", account.Name));
            var identity = new ClaimsIdentity(currentClaims, CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(identity),
                new AuthenticationProperties
                {
                    IsPersistent = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddDays(7)
                });

            TempData["SuccessMessage"] = "Información de la empresa actualizada correctamente.";
            return RedirectToAction(nameof(Company));
        }

        [HttpGet]
        [Authorize(Roles = UserRoles.Admin)]
        public async Task<IActionResult> Users()
        {
            var users = await _accountService.GetCurrentAccountUsersAsync();
            return View(users);
        }

        [HttpPost]
        [Authorize(Roles = UserRoles.Admin)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateUser(CreateAccountUserDto model)
        {
            if (!ModelState.IsValid)
            {
                var users = await _accountService.GetCurrentAccountUsersAsync();
                return View("Users", users);
            }

            var (ok, error) = await _accountService.CreateUserInCurrentAccountAsync(model);
            if (!ok)
            {
                ModelState.AddModelError(string.Empty, error);
                var users = await _accountService.GetCurrentAccountUsersAsync();
                return View("Users", users);
            }

            TempData["SuccessMessage"] = "Usuario creado dentro de la cuenta madre.";
            return RedirectToAction(nameof(Users));
        }

        [HttpPost]
        [Authorize(Roles = UserRoles.Admin)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditUser(
            int id,
            string fullName,
            string role,
            bool isActive,
            string? newPassword)
        {
            int? actingUserId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid)
                ? uid
                : null;

            var (ok, error) = await _accountService.UpdateAccountUserAsync(
                id, fullName, role, isActive, newPassword, actingUserId);

            if (!ok)
            {
                TempData["ErrorMessage"] = error;
                return RedirectToAction(nameof(Users));
            }

            TempData["SuccessMessage"] = "Usuario actualizado correctamente.";
            return RedirectToAction(nameof(Users));
        }

        [HttpPost]
        [Authorize(Roles = UserRoles.Admin)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteUser(int id)
        {
            int? actingUserId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid)
                ? uid
                : null;

            var (ok, error) = await _accountService.DeleteAccountUserAsync(id, actingUserId);

            if (!ok)
            {
                TempData["ErrorMessage"] = error;
                return RedirectToAction(nameof(Users));
            }

            TempData["SuccessMessage"] = "Usuario eliminado de la cuenta madre.";
            return RedirectToAction(nameof(Users));
        }

        private async Task SignInUserAsync(User user)
        {
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim("AccountId", user.AccountId!.Value.ToString()),
                new Claim("AccountName", user.Account?.Name ?? string.Empty),
                new Claim(ClaimTypes.Name, user.FullName),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(ClaimTypes.Role, string.IsNullOrWhiteSpace(user.Role) ? UserRoles.User : user.Role)
            };

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties
                {
                    IsPersistent = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddDays(7)
                });
        }
    }
}