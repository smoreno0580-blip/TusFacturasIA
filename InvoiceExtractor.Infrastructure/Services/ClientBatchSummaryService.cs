using System.Text;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class ClientEmailSummaryBuilder
    {
        public string BuildClientProcessingEmail(
            string clientName,
            int batchId,
            DateTime batchDate,
            int totalFiles,
            int observationsCount,
            decimal totalAmount,
            string currency = "USD",
            string? customNotes = null)
        {
            var sb = new StringBuilder();

            sb.AppendLine($"Asunto: Resumen de procesamiento de facturas – {clientName} (Lote #{batchId})");
            sb.AppendLine();
            sb.AppendLine($"Estimado/a {clientName},");
            sb.AppendLine();
            sb.AppendLine($"Le compartimos el resumen del procesamiento de documentos realizado para el lote #{batchId} (fecha de referencia: {batchDate:dd/MM/yyyy}):");
            sb.AppendLine();
            sb.AppendLine("• Documentos procesados en el lote: " + totalFiles);
            sb.AppendLine($"• Monto total consolidado: {currency} {totalAmount:N2}");
            sb.AppendLine("• Observaciones / alertas detectadas: " + observationsCount);

            if (observationsCount > 0)
            {
                sb.AppendLine("  (Se identificaron hallazgos como posibles duplicados, diferencias de cuadre, fechas o campos a verificar en el detalle del lote).");
            }
            else
            {
                sb.AppendLine("  (No se detectaron observaciones críticas en los documentos validados de este lote).");
            }

            if (!string.IsNullOrWhiteSpace(customNotes))
            {
                sb.AppendLine();
                sb.AppendLine("Notas adicionales:");
                sb.AppendLine(customNotes.Trim());
            }

            sb.AppendLine();
            sb.AppendLine("El detalle completo de las facturas y observaciones se encuentra disponible en el informe exportado a Excel.");
            sb.AppendLine();
            sb.AppendLine("Quedamos atentos a cualquier consulta o aclaración.");
            sb.AppendLine();
            sb.AppendLine("Saludos cordiales,");
            sb.AppendLine("Equipo de Contabilidad / Administración");

            return sb.ToString().Trim();
        }
    }
}