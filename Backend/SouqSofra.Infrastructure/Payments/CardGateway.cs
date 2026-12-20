using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Stripe;
using Stripe.Checkout;

namespace SouqSofra.Infrastructure.Payments
{
    public sealed record CardSession(string SessionId, string Url);
    public sealed record CardRefund(string RefundId, bool Succeeded, bool Failed);

    /// <summary>
    /// The card provider seen from the restaurant's server. Card numbers never reach this server:
    /// the customer pays on the provider's hosted page and the provider tells us the result by webhook.
    /// </summary>
    public interface ICardPaymentGateway
    {
        /// <summary>True when provider keys are configured. Card stays unavailable otherwise.</summary>
        bool IsConfigured { get; }

        Task<CardSession> CreateCheckoutAsync(int orderId, string orderNumber, decimal amount, string? customerEmail,
            DateTime expiresAtUtc, string successUrl, string cancelUrl, CancellationToken cancellationToken);

        /// <summary>Stops an open checkout so it can no longer be paid. Ignores sessions that already ended.</summary>
        Task ExpireCheckoutAsync(string sessionId, CancellationToken cancellationToken);

        Task<CardRefund> RefundAsync(string paymentIntentId, decimal amount, int orderId, string reason, CancellationToken cancellationToken);

        /// <summary>
        /// Asks the provider for a checkout's current state, so a payment is not lost when its webhook never arrives.
        /// Null when the provider cannot say (not configured, or unknown session).
        /// </summary>
        Task<CardCheckoutState?> GetCheckoutStateAsync(string sessionId, CancellationToken cancellationToken) => Task.FromResult<CardCheckoutState?>(null);
    }

    /// <param name="Paid">The customer paid.</param>
    /// <param name="Ended">The checkout can no longer be paid (expired, or completed without payment).</param>
    public sealed record CardCheckoutState(bool Paid, bool Ended, string? PaymentIntentId, decimal AmountTotal);

    /// <summary>Settings section "Stripe" (user-secrets or environment variables, never the repo).</summary>
    public sealed class StripeOptions
    {
        public string? SecretKey { get; set; }
        public string? WebhookSecret { get; set; }
        public string Currency { get; set; } = "aed";
    }

    public sealed class StripeCardGateway : ICardPaymentGateway
    {
        private readonly StripeOptions _options;
        private readonly ILogger<StripeCardGateway> _logger;
        private readonly StripeClient? _client;

        public StripeCardGateway(IConfiguration configuration, ILogger<StripeCardGateway> logger)
        {
            var section = configuration.GetSection("Stripe");
            _options = new StripeOptions
            {
                SecretKey = section["SecretKey"],
                WebhookSecret = section["WebhookSecret"],
                Currency = string.IsNullOrWhiteSpace(section["Currency"]) ? "aed" : section["Currency"]!.Trim().ToLowerInvariant()
            };
            _logger = logger;
            if (!string.IsNullOrWhiteSpace(_options.SecretKey)) _client = new StripeClient(_options.SecretKey);
        }

        public bool IsConfigured => _client != null && !string.IsNullOrWhiteSpace(_options.WebhookSecret);

        public async Task<CardSession> CreateCheckoutAsync(int orderId, string orderNumber, decimal amount, string? customerEmail,
            DateTime expiresAtUtc, string successUrl, string cancelUrl, CancellationToken cancellationToken)
        {
            var client = RequireClient();
            // Stripe accepts an expiry between 30 minutes and 24 hours from now.
            var now = DateTime.UtcNow;
            var expires = expiresAtUtc < now.AddMinutes(31) ? now.AddMinutes(31) : expiresAtUtc > now.AddHours(23) ? now.AddHours(23) : expiresAtUtc;
            var metadata = new Dictionary<string, string> { ["orderId"] = orderId.ToString(System.Globalization.CultureInfo.InvariantCulture) };

            var options = new SessionCreateOptions
            {
                Mode = "payment",
                ClientReferenceId = metadata["orderId"],
                CustomerEmail = customerEmail,
                ExpiresAt = expires,
                SuccessUrl = successUrl,
                CancelUrl = cancelUrl,
                Metadata = metadata,
                PaymentIntentData = new SessionPaymentIntentDataOptions { Metadata = metadata },
                LineItems =
                [
                    new SessionLineItemOptions
                    {
                        Quantity = 1,
                        PriceData = new SessionLineItemPriceDataOptions
                        {
                            Currency = _options.Currency,
                            UnitAmount = ToMinorUnits(amount),
                            ProductData = new SessionLineItemPriceDataProductDataOptions { Name = $"Souq & Sofra order #{orderNumber}" }
                        }
                    }
                ]
            };
            var requestOptions = new RequestOptions { IdempotencyKey = $"checkout-{orderId}-{Guid.NewGuid():N}" };
            var session = await new SessionService(client).CreateAsync(options, requestOptions, cancellationToken);
            return new CardSession(session.Id, session.Url);
        }

        public async Task ExpireCheckoutAsync(string sessionId, CancellationToken cancellationToken)
        {
            if (_client == null) return;
            try
            {
                await new SessionService(_client).ExpireAsync(sessionId, cancellationToken: cancellationToken);
            }
            catch (StripeException ex)
            {
                // Already completed or expired: nothing to stop.
                _logger.LogInformation("Stripe session {SessionId} was not expired: {Message}", sessionId, ex.Message);
            }
        }

        public async Task<CardRefund> RefundAsync(string paymentIntentId, decimal amount, int orderId, string reason, CancellationToken cancellationToken)
        {
            var client = RequireClient();
            var refund = await new RefundService(client).CreateAsync(new RefundCreateOptions
            {
                PaymentIntent = paymentIntentId,
                Amount = ToMinorUnits(amount),
                Reason = "requested_by_customer",
                Metadata = new Dictionary<string, string>
                {
                    ["orderId"] = orderId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["reason"] = reason.Length > 450 ? reason[..450] : reason
                }
            }, new RequestOptions { IdempotencyKey = $"refund-{orderId}-{Guid.NewGuid():N}" }, cancellationToken);
            return new CardRefund(refund.Id, refund.Status == "succeeded", refund.Status is "failed" or "canceled");
        }

        public async Task<CardCheckoutState?> GetCheckoutStateAsync(string sessionId, CancellationToken cancellationToken)
        {
            if (_client == null || string.IsNullOrWhiteSpace(sessionId)) return null;
            try
            {
                var session = await new SessionService(_client).GetAsync(sessionId, cancellationToken: cancellationToken);
                var paid = session.PaymentStatus == "paid";
                return new CardCheckoutState(
                    paid,
                    Ended: !paid && session.Status is "expired" or "complete",
                    session.PaymentIntentId,
                    FromMinorUnits(session.AmountTotal));
            }
            catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing")
            {
                return null;
            }
        }

        /// <summary>Checks the webhook signature and parses the event. Throws <see cref="StripeException"/> when the signature is wrong.</summary>
        public Event ParseWebhook(string json, string? signatureHeader) =>
            EventUtility.ConstructEvent(json, signatureHeader, _options.WebhookSecret, throwOnApiVersionMismatch: false);

        public static long ToMinorUnits(decimal amount) => (long)decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);
        public static decimal FromMinorUnits(long? amount) => (amount ?? 0) / 100m;

        private StripeClient RequireClient() =>
            _client ?? throw new InvalidOperationException("Card payments are not configured (Stripe:SecretKey is missing).");
    }
}
