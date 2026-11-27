using Microsoft.AspNetCore.Mvc;

namespace InvoiceExtractor.Web.Controllers
{
    public class HomeController : Controller
    {
        public IActionResult Index()
        {
            if (User?.Identity?.IsAuthenticated == true)
            {
                return RedirectToAction("Index", "BatchInvoices");
            }

            return View();
        }

        public IActionResult Privacy()
        {
            return View();
        }
    }
}