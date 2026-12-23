using System.Globalization;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Domain;

namespace Documenta.Web.Exports;

/// <summary>
/// Generates turnkey Accounts Payable (AP) payment-clearance CSV exports for
/// Argentine (<c>Tango Gestión</c>) and Chilean (<c>Softland</c>) ERPs.
/// </summary>
public static class ApErpExportBuilder
{
    public static string BuildCsv(
        string template,
        IReadOnlyList<(ContractorOrgView Org, PaymentClearanceDecision Decision)> rows)
    {
        var norm = string.IsNullOrWhiteSpace(template) ? "tango" : template.Trim().ToLowerInvariant();
        return norm switch
        {
            "tango" => BuildTangoCsv(rows),
            "softland" => BuildSoftlandCsv(rows),
            _ => throw DomainError.Named("invalid-erp-template", $"Unsupported AP ERP export template '{template}'. Supported: tango, softland.")
        };
    }

    private static string BuildTangoCsv(IReadOnlyList<(ContractorOrgView Org, PaymentClearanceDecision Decision)> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("COD_PROVEE;RAZON_SOC;CUIT;PERIODO;ESTADO_PAGO;BLOQUEADO;MOTIVO_RETENCION;EVALUADO_UTC");
        foreach (var (org, d) in rows)
        {
            var blocked = d.IsPaymentCleared ? "N" : "S";
            var reasons = string.Join(" | ", d.BlockingReasons);
            sb.AppendLine(string.Join(';',
                CsvCell(org.ContractorOrgId),
                CsvCell(org.Name),
                CsvCell(org.TaxId),
                CsvCell(d.BillingPeriod),
                CsvCell(d.Status),
                CsvCell(blocked),
                CsvCell(reasons),
                CsvCell(d.EvaluatedAtUtc.ToString("O", CultureInfo.InvariantCulture))));
        }

        return sb.ToString();
    }

    private static string BuildSoftlandCsv(IReadOnlyList<(ContractorOrgView Org, PaymentClearanceDecision Decision)> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("CodAux,NomAux,RutAux,Periodo,EstadoPago,Retenido,Observaciones,FechaEvaluacionUtc");
        foreach (var (org, d) in rows)
        {
            var holdFlag = d.IsPaymentCleared ? "0" : "1";
            var reasons = string.Join(" | ", d.BlockingReasons);
            sb.AppendLine(string.Join(',',
                CsvCell(org.ContractorOrgId),
                CsvCell(org.Name),
                CsvCell(org.TaxId),
                CsvCell(d.BillingPeriod),
                CsvCell(d.Status),
                CsvCell(holdFlag),
                CsvCell(reasons),
                CsvCell(d.EvaluatedAtUtc.ToString("O", CultureInfo.InvariantCulture))));
        }

        return sb.ToString();
    }

    private static string CsvCell(string? value)
    {
        var raw = value ?? string.Empty;
        if (raw.Length > 0 && raw[0] is '=' or '+' or '-' or '@')
        {
            raw = "'" + raw;
        }

        return $"\"{raw.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
