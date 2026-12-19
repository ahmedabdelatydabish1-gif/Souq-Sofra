using System.Globalization;
using System.Net;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using SouqSofra.Infrastructure.Data;
using SouqSofra.Infrastructure.Payments;

namespace SouqSofra.API.Services
{
    /// <summary>
    /// Sends the customer emails queued by checkout and payment changes (Phase 5 of docs/PAYMENT_PLAN.md).
    /// Settings section "Smtp" (Host, Port, User, Password, From, EnableSsl). Without a Host the
    /// messages are only written to the log, so nothing breaks before email is set up.
    /// Orders without a customer email are skipped.
    /// </summary>
    public sealed class CustomerEmailWorker : BackgroundService
    {
        private readonly ICustomerNotificationQueue _queue;
        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _configuration;
        private readonly ILogger<CustomerEmailWorker> _logger;

        public CustomerEmailWorker(ICustomerNotificationQueue queue, IServiceScopeFactory scopes, IConfiguration configuration, ILogger<CustomerEmailWorker> logger)
        {
            _queue = queue;
            _scopes = scopes;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var notice in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await SendAsync(notice, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Could not send {Kind} email for order {OrderId}", notice.Kind, notice.OrderId);
                }
            }
        }

        private async Task SendAsync(CustomerNotice notice, CancellationToken cancellationToken)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var order = await db.Orders.AsNoTracking()
                .Where(o => o.OrderId == notice.OrderId)
                .Select(o => new { o.OrderId, o.OrderNumber, o.CustomerName, o.CustomerEmail, o.TotalAmount, o.AmountRefunded, o.PaymentMethod, o.ViewToken })
                .FirstOrDefaultAsync(cancellationToken);
            if (order == null || string.IsNullOrWhiteSpace(order.CustomerEmail)) return;

            var settings = await db.SiteSettings.AsNoTracking()
                .Where(s => s.SettingKey == "LegalBusinessNameEn" || s.SettingKey == "SupportPhone")
                .ToDictionaryAsync(s => s.SettingKey, s => s.SettingValue, cancellationToken);
            var shop = settings.GetValueOrDefault("LegalBusinessNameEn") is { Length: > 0 } name ? name : "Souq & Sofra";
            var site = (_configuration["PublicSite:BaseUrl"] ?? string.Empty).TrimEnd('/');
            var link = string.IsNullOrEmpty(site) ? null : $"{site}/order/{order.OrderId}?t={order.ViewToken}";
            var total = order.TotalAmount.ToString("0.00", CultureInfo.InvariantCulture);
            var refunded = order.AmountRefunded.ToString("0.00", CultureInfo.InvariantCulture);

            var (subject, arabic, english) = notice.Kind switch
            {
                CustomerNoticeKinds.OrderReceived => ($"Order #{order.OrderNumber} received | تم استلام طلبك",
                    $"استلمنا طلبك رقم {order.OrderNumber} بقيمة {total} درهم.",
                    $"We received your order #{order.OrderNumber} for AED {total}."),
                CustomerNoticeKinds.PaymentConfirmed => ($"Payment confirmed for order #{order.OrderNumber} | تم تأكيد الدفع",
                    $"تم تأكيد دفع {total} درهم للطلب رقم {order.OrderNumber}. نجهّز طلبك الآن، والفاتورة الضريبية متاحة من رابط الطلب.",
                    $"We confirmed your payment of AED {total} for order #{order.OrderNumber}. We are preparing it now; the tax invoice is on your order page."),
                CustomerNoticeKinds.PaymentExpired => ($"Order #{order.OrderNumber} was cancelled | انتهت مهلة الدفع",
                    $"انتهت مهلة الدفع للطلب رقم {order.OrderNumber} فتم إلغاؤه. لم يُخصم أي مبلغ، ويمكنك إرسال طلب جديد.",
                    $"Order #{order.OrderNumber} was cancelled because it was not paid in time. You were not charged; you can place a new order."),
                CustomerNoticeKinds.RefundIssued => ($"Refund for order #{order.OrderNumber} | تم الاسترداد",
                    $"تم استرداد {refunded} درهم للطلب رقم {order.OrderNumber}." + (order.PaymentMethod == "Card" ? " يظهر المبلغ في بطاقتك خلال 5 إلى 14 يوم عمل." : string.Empty),
                    $"We refunded AED {refunded} for order #{order.OrderNumber}." + (order.PaymentMethod == "Card" ? " It shows on your card within 5–14 business days." : string.Empty)),
                _ => (null, null, null)
            };
            if (subject == null) return;

            var body = $"""
                <div dir="rtl" style="font-family:Tahoma,Arial,sans-serif;font-size:15px;line-height:1.7">
                  <p>مرحباً {WebUtility.HtmlEncode(order.CustomerName)}،</p><p>{arabic}</p>
                </div>
                <hr>
                <div dir="ltr" style="font-family:Arial,sans-serif;font-size:15px;line-height:1.7">
                  <p>Hello {WebUtility.HtmlEncode(order.CustomerName)},</p><p>{english}</p>
                </div>
                {(link == null ? string.Empty : $"<p style=\"text-align:center\"><a href=\"{link}\">متابعة الطلب · View your order</a></p>")}
                <p style="color:#888;font-size:12px;text-align:center">{WebUtility.HtmlEncode(shop)}{(settings.GetValueOrDefault("SupportPhone") is { Length: > 0 } phone ? " · " + WebUtility.HtmlEncode(phone) : string.Empty)}</p>
                """;

            var smtp = _configuration.GetSection("Smtp");
            if (string.IsNullOrWhiteSpace(smtp["Host"]))
            {
                _logger.LogInformation("Email not sent (Smtp:Host is not set): {Kind} for order {OrderId}", notice.Kind, order.OrderId);
                return;
            }

            using var message = new MailMessage(smtp["From"] ?? smtp["User"]!, order.CustomerEmail!, subject, body) { IsBodyHtml = true };
            using var client = new SmtpClient(smtp["Host"], int.TryParse(smtp["Port"], out var port) ? port : 587)
            {
                EnableSsl = !string.Equals(smtp["EnableSsl"], "false", StringComparison.OrdinalIgnoreCase),
                Credentials = string.IsNullOrWhiteSpace(smtp["User"]) ? null : new NetworkCredential(smtp["User"], smtp["Password"])
            };
            await client.SendMailAsync(message, cancellationToken);
        }
    }
}
