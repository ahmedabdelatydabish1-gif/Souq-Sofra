import { LanguageService } from '../../../core/services/language.service';

/** Labels and badge colours for payment methods and statuses, shared by the admin pages. */

const METHOD_LABELS: Record<string, [string, string]> = {
  Card: ['بطاقة', 'Card'],
  Cash: ['نقدًا', 'Cash'],
  CashOnDelivery: ['نقدًا', 'Cash'],
  WhatsApp: ['واتساب', 'WhatsApp']
};

const METHOD_CLASSES: Record<string, string> = {
  Card: 'bg-indigo-50 text-indigo-700',
  Cash: 'bg-emerald-50 text-emerald-700',
  CashOnDelivery: 'bg-emerald-50 text-emerald-700',
  WhatsApp: 'bg-green-100 text-green-800'
};

const STATUS_LABELS: Record<string, [string, string]> = {
  Pending: ['لم يُدفع بعد', 'Unpaid'],
  AwaitingPayment: ['بانتظار الدفع', 'Awaiting payment'],
  Paid: ['مدفوع', 'Paid'],
  Failed: ['فشل الدفع', 'Failed'],
  Expired: ['منتهي الصلاحية', 'Expired'],
  Cancelled: ['ملغي', 'Cancelled'],
  PartiallyRefunded: ['مسترد جزئيًا', 'Partly refunded'],
  Refunded: ['مسترد', 'Refunded']
};

const STATUS_CLASSES: Record<string, string> = {
  Pending: 'bg-amber-50 text-amber-800',
  AwaitingPayment: 'bg-orange-100 text-orange-800',
  Paid: 'bg-green-100 text-green-800',
  Failed: 'bg-rose-100 text-rose-700',
  Expired: 'bg-slate-200 text-slate-700',
  Cancelled: 'bg-slate-100 text-slate-600',
  PartiallyRefunded: 'bg-sky-50 text-sky-700',
  Refunded: 'bg-sky-100 text-sky-800'
};

export const PAYMENT_METHOD_OPTIONS = ['Card', 'Cash', 'WhatsApp'] as const;
export const PAYMENT_STATUS_OPTIONS = ['Pending', 'AwaitingPayment', 'Paid', 'Failed', 'Expired', 'Cancelled', 'PartiallyRefunded', 'Refunded'] as const;

export function normalizeMethod(method?: string | null): string {
  return method === 'CashOnDelivery' ? 'Cash' : (method || '');
}

export function paymentMethodLabel(language: LanguageService, method?: string | null): string {
  const label = METHOD_LABELS[method || ''];
  return label ? language.t(label[0], label[1]) : (method || '—');
}

export function paymentMethodClass(method?: string | null): string {
  return METHOD_CLASSES[method || ''] || 'bg-slate-100 text-slate-700';
}

export function paymentStatusLabel(language: LanguageService, status?: string | null): string {
  const label = STATUS_LABELS[status || ''];
  return label ? language.t(label[0], label[1]) : (status || '—');
}

export function paymentStatusClass(status?: string | null): string {
  return STATUS_CLASSES[status || ''] || 'bg-slate-100 text-slate-700';
}

/**
 * An order needs staff action when a WhatsApp payment waits for confirmation,
 * cash has not been collected, a payment failed, or it was delivered unpaid.
 */
export function needsPaymentAction(order: { paymentMethod: string; paymentStatus?: string | null; orderStatus: string }): boolean {
  const method = normalizeMethod(order.paymentMethod);
  const status = order.paymentStatus || '';
  if (order.orderStatus === 'Cancelled') return false;
  if (method === 'WhatsApp' && status === 'AwaitingPayment') return true;
  if (method === 'Cash' && status === 'Pending') return true;
  if (status === 'Failed') return true;
  return order.orderStatus === 'Completed' && (status === 'Pending' || status === 'AwaitingPayment');
}
