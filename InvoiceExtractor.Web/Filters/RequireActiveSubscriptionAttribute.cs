using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace InvoiceExtractor.Web.Filters
{
    public class RequireActiveSubscriptionAttribute : ActionFilterAttribute
    {
        public override void OnActionExecuting(ActionExecutingContext context)
        {
            // Simulación o lectura de Claim del usuario autenticado
            bool hasActiveSubscription = context.HttpContext.User.HasClaim("SubscriptionStatus", "Active");

            if (!hasActiveSubscription)
            {
                // Redirigir a la landing / selección de planes si no tiene suscripción activa
                context.Result = new RedirectToActionResult("Index", "Home", new { error = "subscription_required" });
            }

            base.OnActionExecuting(context);
        }
    }
}