using System.Security.Claims;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using Microsoft.AspNetCore.Http;

namespace InvoiceExtractor.Web.Services
{
    public class CurrentUserService : ICurrentUserService
    {
        private readonly IHttpContextAccessor _httpContextAccessor;

        public CurrentUserService(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        public bool IsAuthenticated =>
            _httpContextAccessor.HttpContext?.User?.Identity?.IsAuthenticated == true;

        public string Role =>
            _httpContextAccessor.HttpContext?.User?.FindFirstValue(ClaimTypes.Role) ?? UserRoles.User;

        public bool IsAdmin =>
            IsAuthenticated && string.Equals(Role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);

        public string? Email =>
            _httpContextAccessor.HttpContext?.User?.FindFirstValue(ClaimTypes.Email)
            ?? _httpContextAccessor.HttpContext?.User?.FindFirstValue("Email");

        public int UserId
        {
            get
            {
                var rawId = _httpContextAccessor.HttpContext?.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                         ?? _httpContextAccessor.HttpContext?.User?.FindFirstValue("UserId");

                return int.TryParse(rawId, out var userId) && userId > 0
                    ? userId
                    : throw new UnauthorizedAccessException("Usuario no autenticado.");
            }
        }

        public int AccountId
        {
            get
            {
                var rawAccountId = _httpContextAccessor.HttpContext?.User?.FindFirstValue("AccountId");

                return int.TryParse(rawAccountId, out var accountId) && accountId > 0
                    ? accountId
                    : throw new UnauthorizedAccessException("El usuario no tiene una cuenta madre asociada.");
            }
        }
    }
}