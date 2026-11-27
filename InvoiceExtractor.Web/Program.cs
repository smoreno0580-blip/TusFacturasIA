using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using InvoiceExtractor.Infrastructure.Services;
using InvoiceExtractor.Web.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);


// Antes de var app = builder.Build();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// 1. Configuración de la base de datos Supabase (PostgreSQL)
var connectionString = builder.Configuration.GetConnectionString("SupabaseConnection");
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// 2. Contexto de usuario actual, cuenta madre y autenticación por cookies
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
    });

builder.Services.AddAuthorization();

// 3. Inyección de Dependencias (Servicios de IA, Exportación, Cuentas, Lotes y Cupos)
builder.Services.AddScoped<IOpenAiService, GeminiService>();
builder.Services.AddScoped<IExcelExportService, ExcelExportService>();
builder.Services.AddScoped<AccountManagementService>();
builder.Services.AddScoped<BatchInvoiceService>();
builder.Services.AddScoped<SubscriptionQuotaService>();
builder.Services.AddScoped<SuperAdminService>();
builder.Services.AddScoped<BatchObservationService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AiModelConfigService>();
builder.Services.AddScoped<ITutorialService, TutorialService>();

// Límites para carga de carpetas con múltiples PDFs e imágenes
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 524_288_000; // 500 MB
    options.ValueLengthLimit = int.MaxValue;
    options.MultipartHeadersLengthLimit = int.MaxValue;
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 524_288_000;
});

// 4. Controladores y Vistas
builder.Services.AddControllersWithViews();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();
// Después de var app = builder.Build(); y antes de app.UseAuthentication();
app.UseForwardedHeaders();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();