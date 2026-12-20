import { LanguageService } from '../../core/services/language.service';
import { CustomerOrderStatus, PaymentMethod, PaymentStatus } from '../../core/models/models';

export function orderStatusLabel(language: LanguageService, status: string, deliveryType?: string | null): string {
  switch (status as CustomerOrderStatus) {
    case 'Pending': return language.t('تم استلام الطلب', 'Order received');
    case 'Preparing': return language.t('قيد التجهيز', 'Preparing');
    case 'OutForDelivery': return language.t('في الطريق إليك', 'Out for delivery');
    case 'Completed': return deliveryType === 'pickup' ? language.t('تم الاستلام', 'Picked up') : language.t('تم التوصيل', 'Delivered');
    case 'Cancelled': return language.t('ملغي', 'Cancelled');
    default: return status;
  }
}

export function orderStatusTone(status: string): string {
  switch (status) {
    case 'Completed': return 'bg-emerald-50 text-emerald-700 ring-emerald-200';
    case 'Cancelled': return 'bg-rose-50 text-rose-700 ring-rose-200';
    case 'OutForDelivery': return 'bg-sky-50 text-sky-700 ring-sky-200';
    case 'Preparing': return 'bg-amber-50 text-amber-800 ring-amber-200';
    default: return 'bg-orange-50 text-primary ring-orange-200';
  }
}

export function paymentMethodLabel(language: LanguageService, method: PaymentMethod | string): string {
  if (method === 'Card') return language.t('بطاقة', 'Card');
  if (method === 'WhatsApp') return language.t('واتساب', 'WhatsApp');
  return language.t('نقداً', 'Cash');
}

export function paymentStatusLabel(language: LanguageService, status: PaymentStatus | string): string {
  const labels: Record<string, [string, string]> = {
    Pending: ['بانتظار الدفع', 'Payment pending'],
    AwaitingPayment: ['بانتظار الدفع', 'Awaiting payment'],
    Paid: ['مدفوع', 'Paid'],
    Failed: ['فشل الدفع', 'Payment failed'],
    Expired: ['انتهت مهلة الدفع', 'Payment expired'],
    Cancelled: ['ملغي', 'Cancelled'],
    PartiallyRefunded: ['مسترد جزئياً', 'Partly refunded'],
    Refunded: ['مسترد', 'Refunded'],
  };
  const label = labels[status];
  return label ? language.t(label[0], label[1]) : status;
}

export function money(language: LanguageService, value: number | null | undefined): string {
  const amount = Math.round((Number(value) || 0) * 100) / 100;
  return `${amount} ${language.isEnglish() ? 'AED' : 'درهم'}`;
}

/** Local date-time in the visitor's language (Intl; no Angular locale data needed). */
export function formatDateTime(language: LanguageService, iso: string | null | undefined, timeOnly = false): string {
  if (!iso) return '';
  const date = new Date(iso);
  if (isNaN(date.getTime())) return '';
  const locale = language.isEnglish() ? 'en-AE' : 'ar-AE';
  return timeOnly
    ? date.toLocaleTimeString(locale, { hour: 'numeric', minute: '2-digit' })
    : date.toLocaleString(locale, { day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' });
}
