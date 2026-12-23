using System.Globalization;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Domain;

namespace Documenta.Web.Exports;

/// <summary>
/// Generates turnkey Accounts Payable (AP) payment-clearance exports for
/// Tango Gestión (AR), Softland (CL), SAP S/4HANA / ECC, and TOTVS Protheus.
/// </summary>
public static class ApErpExportBuilder
{
    public sealed record ApClearanceErpItem(
        string Template,
        string VendorCode,
        string LegalName,
        string TaxId,
        string BillingPeriod,
        string ClearanceStatus,
        string PaymentBlockCode,
        bool IsPaymentCleared,
        IReadOnlyList<string> BlockingReasons,
        DateTimeOffset EvaluatedAtUtc);

    public static string BuildCsv(
        string template,
        IReadOnlyList<(ContractorOrgView Org, PaymentClearanceDecision Decision)> rows)
    {
        var norm = NormalizeTemplate(template);
        return norm switch
        {
            "tango" => FormatCsv(rows, ';', "COD_PROVEE;RAZON_SOC;CUIT;PERIODO;ESTADO_PAGO;BLOQUEADO;MOTIVO_RETENCION;EVALUADO_UTC", c => c ? "N" : "S"),
            "softland" => FormatCsv(rows, ',', "CodAux,NomAux,RutAux,Periodo,EstadoPago,Retenido,Observaciones,FechaEvaluacionUtc", c => c ? "0" : "1"),
            "sap" => FormatCsv(rows, ',', "LIFNR,NAME1,STCD1,GJAHR_MONAT,CLEARANCE_STATUS,ZLSPR,BLOCK_REASON,EVALUATED_UTC", c => c ? string.Empty : "A"),
            "totvs" => FormatCsv(rows, ';', "A2_COD;A2_NOME;A2_CGC;PERIODO;E2_STATLIB;BLOQUEIO;MOTIVO;EVALUADO_UTC", c => c ? "N" : "S"),
            _ => throw DomainError.Named("invalid-erp-template", $"Unsupported AP ERP export template '{template}'. Supported: tango, softland, sap, totvs.")
        };
    }

    public static IReadOnlyList<ApClearanceErpItem> BuildJsonItems(
        string template,
        IReadOnlyList<(ContractorOrgView Org, PaymentClearanceDecision Decision)> rows)
    {
        var norm = NormalizeTemplate(template);
        if (norm is not ("tango" or "softland" or "sap" or "totvs"))
        {
            throw DomainError.Named("invalid-erp-template", $"Unsupported AP ERP export template '{template}'. Supported: tango, softland, sap, totvs.");
        }

        return rows.Select(r => new ApClearanceErpItem(
            norm,
            r.Org.ContractorOrgId,
            r.Org.Name,
            r.Org.TaxId,
            r.Decision.BillingPeriod,
            r.Decision.Status,
            PaymentBlockCode: r.Decision.IsPaymentCleared ? string.Empty : (norm == "sap" ? "A" : "HOLD"),
            r.Decision.IsPaymentCleared,
            r.Decision.BlockingReasons,
            r.Decision.EvaluatedAtUtc)).ToList();
    }

    private static string NormalizeTemplate(string? template) =>
        string.IsNullOrWhiteSpace(template) ? "tango" : template.Trim().ToLowerInvariant();

    private static string FormatCsv(
        IReadOnlyList<(ContractorOrgView Org, PaymentClearanceDecision Decision)> rows,
        char separator,
        string header,
        Func<bool, string> blockFlagSelector)
    {
        var sb = new StringBuilder();
        sb.AppendLine(header);
        foreach (var (org, d) in rows)
        {
            var reasons = string.Join(" | ", d.BlockingReasons);
            sb.AppendLine(string.Join(separator,
                CsvCell(org.ContractorOrgId),
                CsvCell(org.Name),
                CsvCell(org.TaxId),
                CsvCell(d.BillingPeriod),
                CsvCell(d.Status),
                CsvCell(blockFlagSelector(d.IsPaymentCleared)),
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
