using System.Globalization;
using SouqSofra.Domain.Entities;

namespace SouqSofra.Infrastructure.Payments
{
    /// <summary>Payment-related values read from the SiteSettings table, with safe defaults.</summary>
    public sealed record PaymentSettings(
        IReadOnlyCollection<string> EnabledMethods,
        decimal? CashMaxOrderAmount,
        int CardTimeoutMinutes,
        int WhatsAppTimeoutMinutes,
        decimal VatPercent)
    {
        /// <summary>Card stays off until a payment provider is configured (Phase 2).</summary>
        public const string DefaultEnabledMethods = "Cash,WhatsApp";

        public bool IsEnabled(string method) => EnabledMethods.Contains(method, StringComparer.Ordinal);

        public static PaymentSettings From(IReadOnlyDictionary<string, string> settings)
        {
            string? Get(string key) => settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

            var enabled = (Get("PaymentMethodsEnabled") ?? DefaultEnabledMethods)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(PaymentMethods.Normalize)
                .Where(method => method != null)
                .Select(method => method!)
                .Distinct()
                .ToArray();

            return new PaymentSettings(
                enabled,
                ParseDecimal(Get("CashMaxOrderAmount")) is { } max && max > 0 ? max : null,
                ParseInt(Get("CardPaymentTimeoutMinutes"), 30, 5, 24 * 60),
                ParseInt(Get("WhatsAppPaymentTimeoutMinutes"), 60, 5, 24 * 60),
                ParseDecimal(Get("VATPercentage")?.Replace("%", string.Empty)) is { } vat && vat >= 0 && vat < 100 ? vat : 5m);
        }

        private static decimal? ParseDecimal(string? value) =>
            decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var result) ? result : null;

        private static int ParseInt(string? value, int fallback, int min, int max) =>
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? Math.Clamp(result, min, max) : fallback;
    }
}
