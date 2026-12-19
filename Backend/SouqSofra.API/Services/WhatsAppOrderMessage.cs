using System.Globalization;
using System.Text;
using SouqSofra.Domain.Entities;

namespace SouqSofra.API.Services
{
    /// <summary>Builds the WhatsApp order message from a saved order, in Arabic or English.</summary>
    public static class WhatsAppOrderMessage
    {
        public static string Build(Order order, bool english)
        {
            string T(string ar, string en) => english ? en : ar;
            string Money(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture) + " " + T("درهم", "AED");

            var sb = new StringBuilder();
            sb.AppendLine(T("طلب جديد من سوق وسفرة", "New order from Souq & Sofra"));
            sb.AppendLine($"{T("رقم الطلب", "Order number")}: {order.OrderNumber}");
            sb.AppendLine($"{T("اسم العميل", "Customer name")}: {order.CustomerName}");
            sb.AppendLine($"{T("رقم الهاتف", "Phone")}: {order.CustomerPhone}");
            sb.AppendLine($"{T("العنوان", "Address")}: {order.DeliveryAddress}");
            var pin = System.Text.RegularExpressions.Regex.Match(order.DeliveryAddress, @"(-?\d{1,3}\.\d+),\s*(-?\d{1,3}\.\d+)");
            if (pin.Success) sb.AppendLine($"{T("الموقع على الخريطة", "Map location")}: https://www.google.com/maps?q={pin.Groups[1].Value},{pin.Groups[2].Value}");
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

            if (order.PaymentMethod == PaymentMethods.WhatsApp)
            {
                sb.AppendLine();
                sb.AppendLine(T(
                    "سيرسل لك المطعم طريقة الدفع، ولن يبدأ تجهيز الطلب قبل تأكيد استلام المبلغ.",
                    "The restaurant will send you payment details. Preparation starts once payment is confirmed."));
                sb.AppendLine(T(
                    "تنبيه: لن نطلب منك أبداً بيانات بطاقتك عبر واتساب.",
                    "Note: we will never ask for your card details on WhatsApp."));
            }

            return sb.ToString().TrimEnd();
        }

        private static string PaymentLabel(Order order, bool english) => order.PaymentMethod switch
        {
            PaymentMethods.Card => english ? "Card (online)" : "بطاقة (أونلاين)",
            PaymentMethods.WhatsApp => english ? "Via WhatsApp (awaiting confirmation)" : "عبر واتساب (بانتظار التأكيد)",
            _ when order.CashCollectionPoint == CashCollectionPoints.Branch => english ? "Cash at the branch" : "نقداً في الفرع",
            _ => english ? "Cash to the driver" : "نقداً للمندوب عند التوصيل"
        };
    }
}
