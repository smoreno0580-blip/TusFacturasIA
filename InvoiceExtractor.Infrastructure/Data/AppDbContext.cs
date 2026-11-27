using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace InvoiceExtractor.Infrastructure.Data
{
    public class AppDbContext : DbContext
    {
        private readonly ICurrentUserService _currentUser;

        public AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUserService currentUser)
            : base(options)
        {
            _currentUser = currentUser;
        }

        private int CurrentAccountId => _currentUser.IsAuthenticated ? _currentUser.AccountId : -1;

        public DbSet<Account> Accounts { get; set; } = null!;
        public DbSet<Client> Clients { get; set; } = null!;
        public DbSet<User> Users { get; set; } = null!;
        public DbSet<SubscriptionPlan> SubscriptionPlans { get; set; } = null!;
        public DbSet<UserSubscription> UserSubscriptions { get; set; } = null!;
        public DbSet<Invoice> Invoices { get; set; } = null!;
        public DbSet<InvoiceItem> InvoiceItems { get; set; } = null!;
        public DbSet<InvoiceBatch> InvoiceBatches { get; set; } = null!;
        public DbSet<InvoiceBatchException> InvoiceBatchExceptions { get; set; } = null!;
        public DbSet<DocumentPack> DocumentPacks => Set<DocumentPack>();
        public DbSet<AccountDocumentCredit> AccountDocumentCredits => Set<AccountDocumentCredit>();
        public DbSet<CreditTransaction> CreditTransactions => Set<CreditTransaction>();
        public DbSet<PaymentMethod> PaymentMethods { get; set; } = null!;
        public DbSet<SuperAdmin> SuperAdmins => Set<SuperAdmin>();
        public DbSet<AiModelConfig> AiModelConfigs => Set<AiModelConfig>();

        public DbSet<TutorialStep> TutorialSteps => Set<TutorialStep>();
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<TutorialStep>(entity =>
            {
                entity.ToTable("TutorialSteps");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.ModuleKey).HasMaxLength(64).IsRequired();
                entity.Property(e => e.ModuleLabel).HasMaxLength(100).IsRequired();
                entity.Property(e => e.Title).HasMaxLength(160).IsRequired();
                entity.Property(e => e.Description).IsRequired();
                entity.Property(e => e.TipText).HasMaxLength(300);
                entity.Property(e => e.TargetRoute).HasMaxLength(160);
                entity.Property(e => e.TargetRole).HasMaxLength(32).IsRequired();

                entity.HasData(
                    new TutorialStep
                    {
                        Id = 1,
                        ModuleKey = "BatchInvoices",
                        ModuleLabel = "Lotes e Informes",
                        StepOrder = 1,
                        Title = "Revisión de KPIs y lotes procesados",
                        Description = "Consulta en el panel principal los lotes procesados, facturas exitosas, excepciones detectadas y documentos disponibles por cliente.",
                        TipText = "Filtra por cliente y período antes de descargar el consolidado contable.",
                        TargetRoute = "/BatchInvoices",
                        TargetRole = "All",
                        IsActive = true,
                        UpdatedAt = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc)
                    },
                    new TutorialStep
                    {
                        Id = 2,
                        ModuleKey = "UploadFolder",
                        ModuleLabel = "Cargar Carpeta y Lote Manual",
                        StepOrder = 2,
                        Title = "Carga masiva de carpeta o registro manual",
                        Description = "Usa '+ Cargar Carpeta' para enviar múltiples facturas de una vez o '+ Lote manual' cuando necesites ingresar o corregir un lote puntual.",
                        TipText = "Revisa las excepciones detectadas para validar montos atípicos o datos faltantes.",
                        TargetRoute = "/BatchInvoices",
                        TargetRole = "All",
                        IsActive = true,
                        UpdatedAt = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc)
                    },
                    new TutorialStep
                    {
                        Id = 3,
                        ModuleKey = "Reports",
                        ModuleLabel = "Consolidado Mensual (.xlsx)",
                        StepOrder = 3,
                        Title = "Generación de reporte consolidado por cliente",
                        Description = "Selecciona el cliente, mes y año en Cierre y Reporte Contable para exportar el archivo Excel consolidado.",
                        TipText = "Verifica que los lotes del mes estén procesados antes de exportar.",
                        TargetRoute = "/BatchInvoices",
                        TargetRole = "Admin",
                        IsActive = true,
                        UpdatedAt = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc)
                    },
                    new TutorialStep
                    {
                        Id = 4,
                        ModuleKey = "SuperAdmin",
                        ModuleLabel = "Administración SuperAdmin",
                        StepOrder = 4,
                        Title = "Actualización del tutorial digital",
                        Description = "Desde el menú SUPERADMIN > Administración puedes crear, editar, reordenar o desactivar los pasos de este tutorial sin redesplegar el código.",
                        TipText = "Los cambios guardados se reflejan de inmediato en la guía de usuario.",
                        TargetRoute = "/Admin",
                        TargetRole = "SuperAdmin",
                        IsActive = true,
                        UpdatedAt = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc)
                    }
                );
            });

            // 0. ie_accounts (Cuenta madre / Firma contable)
            modelBuilder.Entity<Account>(entity =>
            {
                entity.ToTable("ie_accounts");
                entity.HasKey(a => a.Id);
                entity.Property(a => a.Name).IsRequired().HasMaxLength(200);
                entity.Property(a => a.Email).HasMaxLength(150);
                entity.Property(a => a.TaxId).HasMaxLength(60);
                entity.Property(a => a.Phone).HasMaxLength(50);
                entity.Property(a => a.Address).HasMaxLength(300);
                entity.Property(a => a.LogoPath).HasMaxLength(300);
                entity.HasQueryFilter(a => a.Id == CurrentAccountId);
            });

            // 0b. ie_clients (Clientes contables segregados por AccountId)
            modelBuilder.Entity<Client>(entity =>
            {
                entity.ToTable("ie_clients");
                entity.HasKey(c => c.Id);
                entity.Property(c => c.Name).IsRequired().HasMaxLength(200);
                entity.Property(c => c.TaxId).HasMaxLength(60);
                entity.Property(c => c.ContactEmail).HasMaxLength(150);
                entity.Property(c => c.Phone).HasMaxLength(50);
                entity.Property(c => c.Notes).HasMaxLength(500);
                entity.HasOne(c => c.Account)
                      .WithMany(a => a.Clients)
                      .HasForeignKey(c => c.AccountId)
                      .OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(c => new { c.AccountId, c.Name });
                entity.HasQueryFilter(c => c.AccountId == CurrentAccountId);
            });

            // 1. ie_users (Segregados por AccountId)
            modelBuilder.Entity<User>(entity =>
            {
                entity.ToTable("ie_users");
                entity.HasKey(u => u.Id);
                entity.Property(u => u.Email).IsRequired().HasMaxLength(150);
                entity.HasIndex(u => u.Email).IsUnique();
                entity.Property(u => u.FullName).IsRequired().HasMaxLength(100);
                entity.Property(u => u.Role).IsRequired().HasMaxLength(30);
                entity.HasOne(u => u.Account)
                      .WithMany(a => a.Users)
                      .HasForeignKey(u => u.AccountId)
                      .OnDelete(DeleteBehavior.Cascade);
                entity.HasQueryFilter(u => u.AccountId == CurrentAccountId);
            });

            // 2. ie_subscription_plans
            modelBuilder.Entity<SubscriptionPlan>(entity =>
            {
                entity.ToTable("ie_subscription_plans");
                entity.HasKey(sp => sp.Id);
                entity.Property(sp => sp.Name).IsRequired().HasMaxLength(100);
                entity.Property(sp => sp.Price).HasPrecision(18, 2);
            });

            // 3. ie_user_subscriptions (Segregadas por cuenta madre del usuario)
            modelBuilder.Entity<UserSubscription>(entity =>
            {
                entity.ToTable("ie_user_subscriptions");
                entity.HasKey(us => us.Id);
                entity.HasOne(us => us.User).WithMany(u => u.Subscriptions).HasForeignKey(us => us.UserId);
                entity.HasOne(us => us.Plan).WithMany().HasForeignKey(us => us.PlanId);
                entity.HasQueryFilter(us => us.User != null && us.User.AccountId == CurrentAccountId);
            });

            // 4. ie_invoices (Segregadas por AccountId)
            modelBuilder.Entity<Invoice>(entity =>
            {
                entity.ToTable("ie_invoices");
                entity.HasKey(i => i.Id);
                entity.Property(i => i.SupplierName).IsRequired().HasMaxLength(200);
                entity.Property(i => i.Subtotal).HasPrecision(18, 2);
                entity.Property(i => i.TaxAmount).HasPrecision(18, 2);
                entity.Property(i => i.TotalAmount).HasPrecision(18, 2);
                entity.HasOne(i => i.Account)
                      .WithMany(a => a.Invoices)
                      .HasForeignKey(i => i.AccountId)
                      .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(i => i.User).WithMany(u => u.Invoices).HasForeignKey(i => i.UserId);
                entity.HasOne(i => i.Batch)
                      .WithMany(b => b.Invoices)
                      .HasForeignKey(i => i.BatchId)
                      .OnDelete(DeleteBehavior.SetNull);
                entity.HasQueryFilter(i => i.AccountId == CurrentAccountId);
            });

            // 5. ie_invoice_items (Hereda segregación por AccountId vía Invoice)
            modelBuilder.Entity<InvoiceItem>(entity =>
            {
                entity.ToTable("ie_invoice_items");
                entity.HasKey(ii => ii.Id);
                entity.Property(ii => ii.Description).IsRequired().HasMaxLength(250);
                entity.Property(ii => ii.UnitPrice).HasPrecision(18, 2);
                entity.Property(ii => ii.Total).HasPrecision(18, 2);
                entity.HasOne(ii => ii.Invoice).WithMany(i => i.LineItems).HasForeignKey(ii => ii.InvoiceId);
                entity.HasQueryFilter(ii => ii.Invoice != null && ii.Invoice.AccountId == CurrentAccountId);
            });

            // 6. ie_invoice_batches (Segregados por AccountId y asociables a Client)
            modelBuilder.Entity<InvoiceBatch>(entity =>
            {
                entity.ToTable("ie_invoice_batches");
                entity.HasKey(b => b.Id);
                entity.Property(b => b.ClientName).IsRequired().HasMaxLength(200);
                entity.Property(b => b.FolderName).HasMaxLength(250);
                entity.Property(b => b.EstimatedCostUsd)
                      .HasColumnName("estimated_cost_usd")
                      .HasColumnType("numeric(12,6)")
                      .HasDefaultValue(0m);
                entity.Property(b => b.ActualCostUsd)
                      .HasColumnName("actual_cost_usd")
                      .HasColumnType("numeric(12,6)")
                      .HasDefaultValue(0m);
                entity.HasOne(b => b.Account)
                      .WithMany(a => a.Batches)
                      .HasForeignKey(b => b.AccountId)
                      .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(b => b.Client)
                      .WithMany(c => c.Batches)
                      .HasForeignKey(b => b.ClientId)
                      .OnDelete(DeleteBehavior.SetNull);
                entity.HasOne(b => b.User).WithMany().HasForeignKey(b => b.UserId);
                entity.HasQueryFilter(b => b.AccountId == CurrentAccountId);
            });

            // 7. ie_invoice_batch_exceptions (Hereda segregación por AccountId vía Batch)
            modelBuilder.Entity<InvoiceBatchException>(entity =>
            {
                entity.ToTable("ie_invoice_batch_exceptions");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.FileName).IsRequired().HasMaxLength(260);
                entity.Property(e => e.Reason).IsRequired().HasMaxLength(500);
                entity.HasOne(e => e.Batch)
                      .WithMany(b => b.Exceptions)
                      .HasForeignKey(e => e.BatchId)
                      .OnDelete(DeleteBehavior.Cascade);
                entity.HasQueryFilter(e => e.Batch != null && e.Batch.AccountId == CurrentAccountId);
            });

            // 8. ie_payment_methods (Catálogo global editable de métodos de pago)
            modelBuilder.Entity<PaymentMethod>(entity =>
            {
                entity.ToTable("ie_payment_methods");
                entity.HasKey(pm => pm.Id);
                entity.Property(pm => pm.Code).IsRequired().HasMaxLength(40);
                entity.HasIndex(pm => pm.Code).IsUnique();
                entity.Property(pm => pm.Name).IsRequired().HasMaxLength(100);
                entity.Property(pm => pm.Description).HasMaxLength(300);
                entity.Property(pm => pm.Instructions).HasMaxLength(1000);

                var seedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                entity.HasData(
                    new PaymentMethod
                    {
                        Id = 1,
                        Code = "BANK_TRANSFER",
                        Name = "Transferencia Bancaria",
                        Description = "Transferencia bancaria directa a la cuenta de la empresa.",
                        Instructions = "Banco: [Configurar] | Cuenta: [Configurar] | Titular: [Configurar]",
                        IsEnabled = true,
                        SortOrder = 1,
                        UpdatedAt = seedDate
                    },
                    new PaymentMethod
                    {
                        Id = 2,
                        Code = "YAPPY",
                        Name = "Yappy",
                        Description = "Pago móvil mediante Yappy.",
                        Instructions = "Yappy: [Configurar] | Titular: [Configurar]",
                        IsEnabled = true,
                        SortOrder = 2,
                        UpdatedAt = seedDate
                    },
                    new PaymentMethod
                    {
                        Id = 3,
                        Code = "PAYPAL",
                        Name = "PayPal",
                        Description = "Pago a través de PayPal.",
                        Instructions = "PayPal: [Configurar correo]",
                        IsEnabled = true,
                        SortOrder = 3,
                        UpdatedAt = seedDate
                    },
                    new PaymentMethod
                    {
                        Id = 4,
                        Code = "CARD",
                        Name = "Tarjeta",
                        Description = "Pago con tarjeta de crédito o débito (deshabilitado temporalmente).",
                        Instructions = "Método deshabilitado por el momento.",
                        IsEnabled = false,
                        SortOrder = 4,
                        UpdatedAt = seedDate
                    }
                );
            });

            // 9. ie_document_packs (Catálogo global editable de paquetes adicionales de documentos)
            modelBuilder.Entity<DocumentPack>(entity =>
            {
                entity.ToTable("ie_document_packs");
                entity.HasKey(dp => dp.Id);
                entity.Property(dp => dp.Id).HasColumnName("id");
                entity.Property(dp => dp.Code).HasColumnName("code").IsRequired().HasMaxLength(40);
                entity.HasIndex(dp => dp.Code).IsUnique();
                entity.Property(dp => dp.Name).HasColumnName("name").IsRequired().HasMaxLength(120);
                entity.Property(dp => dp.DocumentCredits).HasColumnName("document_credits");
                entity.Property(dp => dp.Price).HasColumnName("price").HasPrecision(18, 2);
                entity.Property(dp => dp.SortOrder).HasColumnName("sort_order");
                entity.Property(dp => dp.IsEnabled).HasColumnName("is_enabled");
                entity.Property(dp => dp.CreatedAt).HasColumnName("created_at");

                var seedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                entity.HasData(
                    new DocumentPack
                    {
                        Id = 1,
                        Code = "PACK_300",
                        Name = "Paquete +300 Documentos",
                        DocumentCredits = 300,
                        Price = 20.00m,
                        SortOrder = 1,
                        IsEnabled = true,
                        CreatedAt = seedDate
                    },
                    new DocumentPack
                    {
                        Id = 2,
                        Code = "PACK_700",
                        Name = "Paquete +700 Documentos",
                        DocumentCredits = 700,
                        Price = 50.00m,
                        SortOrder = 2,
                        IsEnabled = true,
                        CreatedAt = seedDate
                    },
                    new DocumentPack
                    {
                        Id = 3,
                        Code = "PACK_1500",
                        Name = "Paquete +1,500 Documentos",
                        DocumentCredits = 1500,
                        Price = 75.00m,
                        SortOrder = 3,
                        IsEnabled = true,
                        CreatedAt = seedDate
                    }
                );
            });

            // 10. ie_account_document_credits (Saldo de documentos extra por cuenta madre)
            modelBuilder.Entity<AccountDocumentCredit>(entity =>
            {
                entity.ToTable("ie_account_document_credits");
                entity.HasKey(adc => adc.Id);
                entity.Property(adc => adc.Id).HasColumnName("id");
                entity.Property(adc => adc.AccountId).HasColumnName("account_id");
                entity.Property(adc => adc.Balance).HasColumnName("balance");
                entity.Property(adc => adc.TotalPurchased).HasColumnName("total_purchased");
                entity.Property(adc => adc.TotalConsumed).HasColumnName("total_consumed");
                entity.Property(adc => adc.UpdatedAt).HasColumnName("updated_at");
                entity.HasIndex(adc => adc.AccountId).IsUnique();
                entity.HasQueryFilter(adc => adc.AccountId == CurrentAccountId);
            });

            // 11. ie_credit_transactions (Historial de compras, cambios de plan y consumos)
            modelBuilder.Entity<CreditTransaction>(entity =>
            {
                entity.ToTable("ie_credit_transactions");
                entity.HasKey(ct => ct.Id);
                entity.Property(ct => ct.Id).HasColumnName("id");
                entity.Property(ct => ct.AccountId).HasColumnName("account_id");
                entity.Property(ct => ct.TransactionType).HasColumnName("transaction_type").IsRequired().HasMaxLength(30);
                entity.Property(ct => ct.DocumentDelta).HasColumnName("document_delta");
                entity.Property(ct => ct.AmountPaid).HasColumnName("amount_paid").HasPrecision(18, 2);
                entity.Property(ct => ct.PaymentMethodName).HasColumnName("payment_method_name").HasMaxLength(100);
                entity.Property(ct => ct.PaymentReference).HasColumnName("payment_reference").HasMaxLength(150);
                entity.Property(ct => ct.BatchId).HasColumnName("batch_id");
                entity.Property(ct => ct.Notes).HasColumnName("notes").HasMaxLength(300);
                entity.Property(ct => ct.CreatedAt).HasColumnName("created_at");
                entity.Property(ct => ct.Status).HasColumnName("status").IsRequired().HasMaxLength(20);
                entity.Property(ct => ct.TargetPlanName).HasColumnName("target_plan_name").HasMaxLength(100);
                entity.Property(ct => ct.ReviewedByEmail).HasColumnName("reviewed_by_email").HasMaxLength(150);
                entity.Property(ct => ct.ReviewedAt).HasColumnName("reviewed_at");
                entity.HasQueryFilter(ct => ct.AccountId == CurrentAccountId);
            });

            // 12. ie_super_admins (Administradores generales de la plataforma)
            modelBuilder.Entity<SuperAdmin>(entity =>
            {
                entity.ToTable("ie_super_admins");
                entity.HasKey(sa => sa.Id);
                entity.Property(sa => sa.Id).HasColumnName("id");
                entity.Property(sa => sa.Email).HasColumnName("email").HasMaxLength(150);
                entity.Property(sa => sa.AccountId).HasColumnName("account_id");
                entity.Property(sa => sa.FullName).HasColumnName("full_name").HasMaxLength(120);
                entity.Property(sa => sa.IsActive).HasColumnName("is_active");
                entity.Property(sa => sa.Notes).HasColumnName("notes").HasMaxLength(250);
                entity.Property(sa => sa.CreatedAt).HasColumnName("created_at");
            });

            // 13. ie_ai_models (Catálogo global editable de modelos de IA)
            modelBuilder.Entity<AiModelConfig>(entity =>
            {
                entity.ToTable("ie_ai_models");
                entity.HasKey(m => m.Id);
                entity.Property(m => m.Id).HasColumnName("id");
                entity.Property(m => m.Provider).HasColumnName("provider").IsRequired().HasMaxLength(50);
                entity.Property(m => m.EndpointUrl).HasColumnName("endpoint_url").IsRequired().HasMaxLength(300);
                entity.Property(m => m.ModelCode).HasColumnName("model_code").IsRequired().HasMaxLength(120);
                entity.Property(m => m.DisplayName).HasColumnName("display_name").IsRequired().HasMaxLength(120);
                entity.Property(m => m.Purpose).HasColumnName("purpose").IsRequired().HasMaxLength(60);
                entity.Property(m => m.ApiKey).HasColumnName("api_key").HasMaxLength(300);
                entity.Property(m => m.Temperature).HasColumnName("temperature").HasPrecision(4, 2);
                entity.Property(m => m.MaxOutputTokens).HasColumnName("max_output_tokens");
                entity.Property(m => m.SortOrder).HasColumnName("sort_order");
                entity.Property(m => m.IsEnabled).HasColumnName("is_enabled");
                entity.Property(m => m.IsDefault).HasColumnName("is_default");
                entity.Property(m => m.Notes).HasColumnName("notes").HasMaxLength(300);
                entity.Property(m => m.CreatedAt).HasColumnName("created_at");
                entity.Property(m => m.UpdatedAt).HasColumnName("updated_at");
            });

            // Conversor global: garantiza que TODO DateTime enviado a PostgreSQL tenga Kind = Utc
            var utcDateTimeConverter = new ValueConverter<DateTime, DateTime>(
                v => v.Kind == DateTimeKind.Utc
                    ? v
                    : (v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc)),
                v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

            var nullableUtcDateTimeConverter = new ValueConverter<DateTime?, DateTime?>(
                v => !v.HasValue
                    ? v
                    : (v.Value.Kind == DateTimeKind.Utc
                        ? v.Value
                        : (v.Value.Kind == DateTimeKind.Local ? v.Value.ToUniversalTime() : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc))),
                v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTime))
                    {
                        property.SetValueConverter(utcDateTimeConverter);
                    }
                    else if (property.ClrType == typeof(DateTime?))
                    {
                        property.SetValueConverter(nullableUtcDateTimeConverter);
                    }
                }
            }
        }
    }
}