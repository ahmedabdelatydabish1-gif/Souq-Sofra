using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SouqSofra.Infrastructure.Data;
using SouqSofra.Infrastructure.Payments;
using Stripe;
using Stripe.Checkout;

namespace SouqSofra.API.Controllers
{
    /// <summary>
    /// Public card payment endpoints (Phase 2.1 of docs/PAYMENT_PLAN.md): open a checkout for an order,
    /// and receive the provider's webhook. The redirect back to the site never marks an order paid.
    /// </summary>
    [ApiController]
    [Route("api/payments")]
    public class CardPaymentsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IPaymentService _payments;
        private readonly StripeCardGateway _stripe;
        private readonly IConfiguration _configuration;
        private readonly ILogger<CardPaymentsController> _logger;

        public CardPaymentsController(AppDbContext context, IPaymentService payments, StripeCardGateway stripe, IConfiguration configuration, ILogger<CardPaymentsController> logger)
        {
            _context = context;
            _payments = payments;
            _stripe = stripe;
            _configuration = configuration;
            _logger = logger;
        }

        /// <summary>Customer: open the secure card page for an order. Needs the order's view token.</summary>
        [HttpPost("{orderId:int}/card/session")]
        [EnableRateLimiting("pageviews")]
        public async Task<IActionResult> CreateSession(int orderId, [FromQuery] string? token, CancellationToken cancellationToken)
        {
            var viewToken = await _context.Orders.AsNoTracking().Where(o => o.OrderId == orderId).Select(o => o.ViewToken).FirstOrDefaultAsync(cancellationToken);
            if (viewToken == null || !TokenMatches(viewToken, token)) return NotFound(new { message = "الطلب غير موجود." });

            var site = SiteBaseUrl();
            var query = $"orderId={orderId}&t={Uri.EscapeDataString(viewToken)}";
            var result = await _payments.StartCardCheckoutAsync(orderId, $"{site}/payment/success?{query}", $"{site}/payment/cancel?{query}", PaymentActor.Customer, cancellationToken);
            if (!result.Success) return result.Conflict ? Conflict(new { message = result.Error }) : BadRequest(new { message = result.Error });
            return Ok(new { url = result.RedirectUrl });
        }

        /// <summary>
        /// Customer: re-checks this order's open card checkout with Stripe now (used while the customer waits on the
        /// success page), so a lost or slow webhook does not leave a paid order looking unpaid. Needs the view token.
        /// </summary>
        [HttpPost("{orderId:int}/card/sync")]
        [EnableRateLimiting("pageviews")]
        public async Task<IActionResult> SyncCardPayment(int orderId, [FromQuery] string? token, CancellationToken cancellationToken)
        {
            var viewToken = await _context.Orders.AsNoTracking().Where(o => o.OrderId == orderId).Select(o => o.ViewToken).FirstOrDefaultAsync(cancellationToken);
            if (viewToken == null || !TokenMatches(viewToken, token)) return NotFound(new { message = "الطلب غير موجود." });
            var applied = await _payments.ReconcileCardCheckoutsAsync(orderId, TimeSpan.Zero, cancellationToken);
            if (applied > 0) _logger.LogWarning("Order {OrderId}: card payment applied by reconciliation; its webhook had not arrived.", orderId);
            var status = await _context.Orders.AsNoTracking().Where(o => o.OrderId == orderId).Select(o => o.PaymentStatus).FirstAsync(cancellationToken);
            return Ok(new { paymentStatus = status, recovered = applied > 0 });
        }

        /// <summary>Stripe webhook. Configure in the Stripe dashboard with the events listed in docs/PAYMENT_SETUP.md.</summary>
        [HttpPost("webhook/stripe")]
        public async Task<IActionResult> StripeWebhook(CancellationToken cancellationToken)
        {
            if (!_stripe.IsConfigured) return NotFound();
            using var reader = new StreamReader(Request.Body);
            var json = await reader.ReadToEndAsync(cancellationToken);

            Event stripeEvent;
            try
            {
                stripeEvent = _stripe.ParseWebhook(json, Request.Headers["Stripe-Signature"]);
            }
            catch (StripeException ex)
            {
                _logger.LogWarning("Rejected Stripe webhook with a bad signature: {Message}", ex.Message);
                return BadRequest();
            }

            PaymentResult? result = null;
            switch (stripeEvent.Type)
            {
                case "checkout.session.completed":
                case "checkout.session.async_payment_succeeded":
                    if (stripeEvent.Data.Object is Session paid && paid.PaymentStatus == "paid")
                        result = await _payments.CompleteCardCheckoutAsync(paid.Id, paid.PaymentIntentId, StripeCardGateway.FromMinorUnits(paid.AmountTotal), cancellationToken);
                    break;
                case "checkout.session.expired":
                case "checkout.session.async_payment_failed":
                    if (stripeEvent.Data.Object is Session ended)
                        result = await _payments.CardCheckoutEndedAsync(ended.Id, cancellationToken);
                    break;
                case "refund.updated":
                case "refund.created":
                case "charge.refund.updated":
                    if (stripeEvent.Data.Object is Refund refund)
                        result = await _payments.CompleteCardRefundAsync(refund.Id, refund.Status == "succeeded", refund.Status is "failed" or "canceled", cancellationToken);
                    break;
            }

            if (result is { Success: false })
            {
                // A clash with another update (e.g. the expiry job): ask Stripe to send it again.
                if (result.Conflict) return StatusCode(StatusCodes.Status503ServiceUnavailable);
                _logger.LogWarning("Stripe event {EventId} ({Type}) was not applied: {Error}", stripeEvent.Id, stripeEvent.Type, result.Error);
            }
            return Ok();
        }

        private string SiteBaseUrl()
        {
            var configured = _configuration["PublicSite:BaseUrl"];
            if (!string.IsNullOrWhiteSpace(configured)) return configured.TrimEnd('/');
            var origin = Request.Headers.Origin.ToString();
            return string.IsNullOrWhiteSpace(origin) ? $"{Request.Scheme}://{Request.Host}" : origin.TrimEnd('/');
        }

        private static bool TokenMatches(string expected, string? provided) =>
            !string.IsNullOrEmpty(expected) && provided != null &&
            System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(expected), System.Text.Encoding.UTF8.GetBytes(provided));
    }
}
