using System.Globalization;
using System.Text;
using SouqSofra.Domain.Entities;

namespace SouqSofra.API.Services
{
    /// <summary>Why the customer is opening WhatsApp.</summary>
    public enum WhatsAppPurpose
    {
        /// <summary>Order confirmation (all payment methods; for WhatsApp payments it also asks for payment details).</summary>
        Confirm,
        /// <summary>Something went wrong with an online payment; the customer asks the restaurant for help.</summary>
        PaymentIssue
    }

    /// <summary>Known payment problems. A fixed list, so the browser cannot inject arbitrary text into the message.</summary>
    public static class WhatsAppPaymentIssues
    {
        public const string Cancelled = "cancelled";
        public const string Failed = "failed";
        public const string SessionError = "session_error";
        public const string Expired = "expired";
        public const string Unknown = "unknown";

        public static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
        {
            Cancelled => Cancelled,
            Failed => Failed,
            SessionError => SessionError,
            Expired => Expired,
            _ => Unknown
        };
    }

    /// <summary>
    /// The single builder for every WhatsApp message sent to the restaurant: confirmations for Cash, Card and WhatsApp
    /// payments, and payment-problem support requests. Built only from what the server stored, never from the browser's cart.
    /// </summary>
    public static class WhatsAppOrderMessage
    {
        /// <param name="accountName">Full name of the signed-in customer account that owns the order, if any.</param>
        /// <param name="issue">For <see cref="WhatsAppPurpose.PaymentIssue"/>: one of <see cref="WhatsAppPaymentIssues"/>.</param>
        public static string Build(Order order, bool english, WhatsAppPurpose purpose = WhatsAppPurpose.Confirm, string? accountName = null, string? issue = null)
        {
            string T(string ar, string en) => english ? en : ar;
            string Money(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture) + " " + T("درهم", "AED");

            var sb = new StringBuilder();
            sb.AppendLine(purpose == WhatsAppPurpose.PaymentIssue
                ? T("⚠️ مشكلة في الدفع - سوق وسفرة", "⚠️ Payment problem - Souq & Sofra")
                : order.PaymentMethod == PaymentMethods.Card
                    ? T("✅ تأكيد طلب (مدفوع أونلاين) - سوق وسفرة", "✅ Order confirmation (paid online) - Souq & Sofra")
                    : T("✅ تأكيد طلب جديد - سوق وسفرة", "✅ New order confirmation - Souq & Sofra"));
            sb.AppendLine($"{T("رقم الطلب", "Order number")}: #{order.OrderNumber} (ID {order.OrderId})");

            // The account name always appears; the name typed at checkout is shown too when it is someone else (e.g. a gift).
            var account = string.IsNullOrWhiteSpace(accountName) ? null : accountName.Trim();
            sb.AppendLine($"{T("اسم العميل", "Customer name")}: {account ?? order.CustomerName}");
            if (account != null && !string.Equals(account, order.CustomerName.Trim(), StringComparison.OrdinalIgnoreCase))
                sb.AppendLine($"{T("اسم المستلم", "Recipient name")}: {order.CustomerName}");
            sb.AppendLine($"{T("رقم الهاتف", "Phone")}: {order.CustomerPhone}");

            var isPickup = IsPickup(order);
            sb.AppendLine($"{T("طريقة الاستلام", "Fulfillment")}: {(isPickup ? T("استلام من المطعم", "Pickup at the restaurant") : T("توصيل", "Delivery"))}");
            if (!isPickup)
            {
                sb.AppendLine($"{T("العنوان", "Address")}: {order.DeliveryAddress}");
                var pin = order.DeliveryLatitude.HasValue && order.DeliveryLongitude.HasValue
                    ? $"{order.DeliveryLatitude.Value.ToString("F6", CultureInfo.InvariantCulture)},{order.DeliveryLongitude.Value.ToString("F6", CultureInfo.InvariantCulture)}"
                    : LegacyPin(order.DeliveryAddress);
                if (pin != null) sb.AppendLine($"{T("الموقع على الخريطة", "Map location")}: https://www.google.com/maps?q={pin}");
            }
            sb.AppendLine($"{T("طريقة الدفع", "Payment method")}: {PaymentLabel(order, english)}");
            if (!string.IsNullOrWhiteSpace(order.Notes)) sb.AppendLine($"{T("ملاحظات", "Notes")}: {order.Notes}");

            sb.AppendLine();
            sb.AppendLine(T("المنتجات:", "Items:"));
            foreach (var item in order.Items)
            {
                var name = english && !string.IsNullOrWhiteSpace(item.ProductNameEn) ? item.ProductNameEn : item.ProductNameAr;
                var variant = english && !string.IsNullOrWhiteSpace(item.VariantNameEn) ? item.VariantNameEn : item.VariantNameAr;
                sb.Append($"• {name}");
                if (!string.IsNullOrWhiteSpace(variant)) sb.Append($" - {variant}");
                sb.AppendLine($" × {item.Quantity} | {Money(item.TotalPrice)}");
                if (item.Addons.Count > 0)
                {
                    var addons = string.Join(english ? ", " : "، ", item.Addons.Select(addon =>
                        $"+ {(english && !string.IsNullOrWhiteSpace(addon.NameEn) ? addon.NameEn : addon.NameAr)} ({Money(addon.Price)})"));
                    sb.AppendLine($"  {T("الإضافات", "Extras")}: {addons}");
                }
            }

            sb.AppendLine();
            sb.AppendLine($"{T("المجموع الفرعي", "Subtotal")}: {Money(order.SubTotal)}");
            sb.AppendLine($"{T("رسوم التوصيل", "Delivery fee")}: {Money(order.DeliveryFee)}");
            if (order.VatAmount > 0) sb.AppendLine($"{T("منها ضريبة القيمة المضافة", "Includes VAT")}: {Money(order.VatAmount)}");
            sb.AppendLine($"{T("الإجمالي", "Total")}: {Money(order.TotalAmount)}");
            if (order.AmountPaid > 0) sb.AppendLine($"{T("المدفوع", "Paid")}: {Money(order.AmountPaid)}");

            sb.AppendLine();
            if (purpose == WhatsAppPurpose.PaymentIssue)
            {
                sb.AppendLine($"{T("المشكلة", "Problem")}: {IssueText(WhatsAppPaymentIssues.Normalize(issue), english)}");
                sb.AppendLine(T("أرجو مساعدتي في إتمام الدفع أو تغيير طريقة الدفع.", "Please help me complete the payment or change the payment method."));
            }
            else if (order.PaymentMethod == PaymentMethods.WhatsApp)
            {
                sb.AppendLine(T(
                    "أرجو تأكيد الطلب وإرسال طريقة الدفع. أعلم أن التجهيز يبدأ بعد تأكيد استلام المبلغ.",
                    "Please confirm my order and send payment details. I understand preparation starts once payment is confirmed."));
                sb.AppendLine(T("تنبيه: لن نطلب منك أبداً بيانات بطاقتك عبر واتساب.", "Note: we will never ask for your card details on WhatsApp."));
            }
            else if (order.PaymentMethod == PaymentMethods.Card)
            {
                sb.AppendLine(order.AmountPaid > 0
                    ? T("تم الدفع بالبطاقة بنجاح. أرجو تأكيد الطلب.", "I have paid by card successfully. Please confirm my order.")
                    : T("أرجو تأكيد الطلب.", "Please confirm my order."));
            }
            else
            {
                sb.AppendLine(isPickup
                    ? T("أرجو تأكيد الطلب. سأدفع نقداً عند الاستلام من المطعم.", "Please confirm my order. I will pay cash when I pick it up at the restaurant.")
                    : T("أرجو تأكيد الطلب. سأدفع نقداً عند التوصيل.", "Please confirm my order. I will pay cash on delivery."));
            }

            return sb.ToString().TrimEnd();
        }

        private static bool IsPickup(Order order) =>
            order.DeliveryType == "pickup" ||
            (order.DeliveryType == null && order.CashCollectionPoint == CashCollectionPoints.Branch);

        private static string? LegacyPin(string address)
        {
            var match = System.Text.RegularExpressions.Regex.Match(address, @"(-?\d{1,3}\.\d+),\s*(-?\d{1,3}\.\d+)");
            return match.Success ? $"{match.Groups[1].Value},{match.Groups[2].Value}" : null;
        }

        private static string PaymentLabel(Order order, bool english)
        {
            string T(string ar, string en) => english ? en : ar;
            return order.PaymentMethod switch
            {
                PaymentMethods.Card when order.AmountPaid > 0 && order.AmountRefunded >= order.AmountPaid => T("بطاقة (تم الاسترداد)", "Card (refunded)"),
                PaymentMethods.Card when order.AmountPaid > 0 => T("بطاقة - تم الدفع أونلاين ✓", "Card - paid online ✓"),
                PaymentMethods.Card => T("بطاقة - لم يكتمل الدفع", "Card - payment not completed"),
                PaymentMethods.WhatsApp => T("عبر واتساب (بانتظار التأكيد)", "Via WhatsApp (awaiting confirmation)"),
                _ => IsPickup(order)
                    ? T("دفع نقدي - نقداً في المطعم (استلام)", "Cash payment - Cash at restaurant (pickup)")
                    : T("دفع نقدي - الدفع عند التوصيل", "Cash payment - Cash on delivery")
            };
        }

        private static string IssueText(string issue, bool english)
        {
            string T(string ar, string en) => english ? en : ar;
            return issue switch
            {
                WhatsAppPaymentIssues.Cancelled => T("لم أكمل الدفع بالبطاقة (تم إلغاء صفحة الدفع أو إغلاقها).", "I did not complete the card payment (the payment page was cancelled or closed)."),
                WhatsAppPaymentIssues.Failed => T("فشلت عملية الدفع بالبطاقة.", "The card payment failed."),
                WhatsAppPaymentIssues.SessionError => T("تعذر فتح صفحة الدفع بالبطاقة.", "The card payment page could not be opened."),
                WhatsAppPaymentIssues.Expired => T("انتهت مهلة الدفع قبل إتمامه.", "The payment time ran out before I could pay."),
                _ => T("واجهت مشكلة أثناء الدفع.", "I had a problem while paying.")
            };
        }
    }
}
