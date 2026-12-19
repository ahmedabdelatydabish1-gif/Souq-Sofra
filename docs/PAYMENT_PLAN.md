# Payments Implementation Plan — Card, Cash, WhatsApp

Progress is tracked in [PAYMENT_CHECKLIST.md](PAYMENT_CHECKLIST.md).

Every payment method supports three abilities: **pay**, **pending handling**, and **refund**. All three methods share one payment model and one set of statuses. They differ only in **who** confirms each step: the card provider's server for card payments, or a staff member for cash and WhatsApp.

---

## Phase 0: Prerequisites (outside the code)
- Apply for a payment-provider account: **Stripe** or **N-Genius**. Needs the trade license, the business bank account and the website domain.
- Get a **WhatsApp Business** number for the restaurant (UAE +971).
- Publish the policy pages: refund and cancellation, delivery, terms, privacy.
- Confirm the restaurant's VAT tax registration number (TRN), if it is registered.

---

## Phase 1: Shared payment model (backend)

### 1.1 Statuses
These are kept apart from the existing `OrderStatus` (kitchen and delivery).

| Status | Meaning |
|---|---|
| Pending | Created, nothing requested yet (cash) |
| AwaitingPayment | Waiting for the customer to pay (card / WhatsApp) |
| Paid | Payment received |
| Failed | Card declined, or the restaurant rejected a WhatsApp payment |
| Expired | Timed out without being paid |
| Cancelled | Cancelled before payment |
| PartiallyRefunded | Part of the amount has been refunded |
| Refunded | The full amount has been refunded |

**Allowed transitions** (enforced in a single `PaymentStateMachine` service):
```
Pending           → Paid | Cancelled
AwaitingPayment   → Paid | Failed | Expired | Cancelled
Failed            → AwaitingPayment (retry) | Cancelled
Paid              → PartiallyRefunded | Refunded
PartiallyRefunded → PartiallyRefunded | Refunded
```
**Link to the kitchen:** an order may move to `Preparing` only if it is `Paid`, or it is a cash order that is `Pending`. Cancelling an order that has been paid automatically starts a refund.

### 1.2 Database (one EF migration)
**`Order` (new columns)**
- `PaymentMethod`: `Card`, `Cash` or `WhatsApp` (validated; the server stops forcing `CashOnDelivery`)
- `CashCollectionPoint`: `Branch` or `Driver` (cash orders only)
- `PaymentStatus`, `AmountPaid`, `AmountRefunded`
- `PaymentExpiresAt`, `PaidAt`
- `VatAmount`, and the date and time the receipt was issued

**`PaymentTransactions`** (new table; every movement of money is one row)
- `Id`, `OrderId`, `Type` (`Charge` or `Refund`), `Method`, `Amount`, `Currency` (AED)
- `Status` (`Pending`, `Succeeded` or `Failed`)
- `ProviderReference`: the card provider's payment or refund ID, or the transfer/receipt number for manual payments
- `ProcessedByUserId` (null when the webhook confirms it), `Reason`, `Notes`, `CreatedAt`

**`PaymentEvents`** (an audit log that is only ever added to)
- `OrderId`, `FromStatus`, `ToStatus`, `ActorUserId` or "provider", `Details`, `CreatedAt`

**`SiteSettings` (new keys)**
- `WhatsAppOrderNumber`
- `CashMaxOrderAmount`
- `CardPaymentTimeoutMinutes` (default 30)
- `WhatsAppPaymentTimeoutMinutes` (default 60)
- `PaymentMethodsEnabled`, so each method can be switched off

### 1.3 Services
- `IPaymentService`: `StartPayment`, `ConfirmPayment`, `FailPayment`, `ExpirePayment`, `Refund(orderId, amount, reason)`.
- Three strategies, one per method, behind that interface: `CardPaymentHandler`, `CashPaymentHandler`, `WhatsAppPaymentHandler`.
- `PaymentStateMachine`, as described in 1.1.
- `PaymentExpiryJob`: a background service that runs every minute and expires overdue `AwaitingPayment` orders.

### 1.4 Order creation (`OrdersController.CreateOrder`)
- Accept and validate `PaymentMethod`, and check the method is switched on.
- For cash, also check `CashMaxOrderAmount`.
- Validate the customer name, and the phone number as UAE format `+9715XXXXXXXX`.
- Rate limit the endpoint (for example, 5 orders per 10 minutes per IP address and per phone number).
- Accept a unique key with each request (an `Idempotency-Key` header) so a double-click doesn't create two orders.
- Starting status depends on the method: card → `AwaitingPayment`; WhatsApp → `AwaitingPayment`; cash → `Pending`.
- The response returns the order number, the payment status, a `nextAction` (`redirect`, `whatsapp` or `none`) and a public **order view token**.
- Remove the separate `/whatsapp` route. The channel now comes from the payment method.

---

## Phase 2: Pay, pending and refund for each method

### 2.1 Card (Visa / Mastercard / Apple Pay / Google Pay)
| Ability | Implementation |
|---|---|
| **Pay** | `POST /api/payments/{orderId}/card/session` creates the provider checkout for the server-calculated total and returns its URL. The frontend sends the customer there. |
| **Confirm** | `POST /api/payments/webhook/{provider}` checks the provider's signature, records a `Charge` as Succeeded, and sets the order to `Paid`. Duplicate webhook calls are ignored. The redirect back to the site only **displays** the status; it never sets it. |
| **Pending** | The order stays `AwaitingPayment` until the webhook arrives. Failure → `Failed`, and the customer can press "Retry payment", which creates a new session. The expiry job moves it to `Expired` and stops the provider session. |
| **Refund** | Admin `POST /api/admin/payments/{orderId}/refund {amount, reason}` calls the provider's refund API and records a `Refund` as Pending. A refund webhook marks it Succeeded and sets `PartiallyRefunded` or `Refunded`. The money goes back to the original card. |

Configuration: the provider's secret key and webhook secret are stored in user-secrets or environment variables, never in the repo.

### 2.2 Cash (at the branch or to the driver)
| Ability | Implementation |
|---|---|
| **Pay** | The order is created as `Pending` and goes straight to the kitchen. The collection point is set automatically: `Branch` for pickup, `Driver` for delivery. |
| **Confirm** | Admin/driver `POST /api/admin/payments/{orderId}/cash/collect {amountReceived, notes}` records a `Charge` with the user who collected it and sets `Paid`. |
| **Pending** | Not paid yet means `Pending`. A "Cash not collected" filter shows them. If an order is marked `Completed` while still `Pending`, the dashboard shows a warning. Customer no-show → `Cancelled`, and the phone number is flagged. |
| **Refund** | `POST /api/admin/payments/{orderId}/refund {amount, reason, method: "Cash"}` records a manual `Refund` with the staff member, a required reason, and an optional reference or receipt number. It is marked Succeeded straight away. |
| **Reconciliation** | A daily cash report per branch and per driver: amount collected, amount refunded, and amount still owed. |

### 2.3 WhatsApp (the restaurant confirms manually)
| Ability | Implementation |
|---|---|
| **Pay** | The order is created as `AwaitingPayment` and is **held** (it does not go to the kitchen). The confirmation page has a "Send order on WhatsApp" button. The message is built by the **server** from the saved order and includes the order number, items, VAT, total and an order-status link. The number comes from `WhatsAppOrderNumber`. |
| **Confirm** | Staff take payment by their own means (a payment link, bank transfer or wallet app), then call `POST /api/admin/payments/{orderId}/manual/confirm {reference, amount, notes}`. A reference is **required**. The order becomes `Paid` and is released to the kitchen. |
| **Reject** | `POST .../manual/reject {reason}` sets `Failed`. The customer can try again. |
| **Pending** | A "WhatsApp awaiting confirmation" queue in the admin, with a countdown. The expiry job moves orders to `Expired` after the timeout. Staff can extend the time once. |
| **Refund** | Same as cash: a manual `Refund` with a required reference (the transfer ID) and a reason. |

Rule: card numbers are never asked for or accepted over WhatsApp. This is written in the message template.

---

## Phase 3: Customer frontend (Angular)
- **Cart and checkout** (`cart-page.component.ts`):
  - A payment-method selector with three cards. Each shows a short line on what happens next, and disabled methods are hidden.
  - For cash, the label changes with fulfillment: "Pay at branch" for pickup, "Pay the driver" for delivery.
  - Remove the hard-coded `paymentMethod`, the WhatsApp number and the pop-up-first logic.
  - Clear the cart **only** after the server has saved the order.
- **New route `/order/:orderNumber?t=token`**: an order status page.
  - Shows the order, the payment status, a timeline and the time left before an unpaid order expires.
  - Shows the right action for the state: "Pay now" or "Retry" (card), "Send on WhatsApp" (WhatsApp), or "Pay on arrival" (cash).
  - Checks the server for status updates every few seconds while payment is waiting.
- **Card return pages** `/payment/success` and `/payment/cancel`: these only send the customer on to the order status page.
- **Models** (`models.ts`): add the payment-method and payment-status types, `PaymentTransaction`, and the new response fields.
- Arabic and English text for every new label.

---

## Phase 4: Admin dashboard
- **Orders and All-orders pages**: a payment-method badge and payment-status badge, filters for both, and a "Needs action" tab for pending WhatsApp confirmations and cash not yet collected.
- **Order details: a Payment panel**
  - The transaction history and the event timeline.
  - Context buttons, shown according to status and permission: *Confirm payment*, *Reject*, *Collect cash*, *Extend time*, *Refund* (full or partial, with a required reason), *Retry card link*.
- **Permissions** (extend the existing permission system):
  - `payments.view`
  - `payments.confirm`, to confirm payments and collect cash
  - `payments.refund`, for managers only
  - `payments.reports`
- **Reports**: a daily payments summary by method, cash reconciliation, refunds, and expired or failed orders.
- **Excel export**: add the payment method, payment status, amount paid, amount refunded and payment reference columns.
- **Settings page**: switch each method on or off, the WhatsApp number, the timeouts, and the cash maximum.

---

## Phase 5: Receipts and notifications
- A VAT tax-invoice PDF or page for each `Paid` order, with a credit note for each refund.
- An email or SMS to the customer at these points: order received, payment confirmed, payment expired, refund issued.
- An admin alert, as a sound or a dashboard badge, for new WhatsApp orders awaiting confirmation.

---

## Phase 6: Security and reliability
- Card webhook: check the signature and ignore duplicate deliveries.
- Order status page: access needs the token; it is not open to anyone who guesses the order number.
- All payment actions run in database transactions and are written to `PaymentEvents`.
- Refund amount can never be more than `AmountPaid − AmountRefunded`.
- Prices and totals are calculated only on the server, as they already are.
- No card data ever reaches the restaurant's own server, so it doesn't have to meet the card-security (PCI) rules itself.

---

## Phase 7: Testing
- **Unit tests**: every allowed and forbidden status change, the refund-amount limits, and the expiry job.
- **Card integration**: the provider's test mode, covering success, declined card, 3-D Secure, duplicate webhooks, and full and partial refunds.
- **Manual flows**: cash collect and refund; WhatsApp confirm, reject, expire and refund.
- **Frontend end-to-end**: each method from cart to order status page, in Arabic and English.

---

## Delivery order and rough size
| Step | Scope | Estimate |
|---|---|---|
| 1 | Phase 1: model, migration, status rules, validation, rate limit | 2–3 days |
| 2 | Cash: pay, collect, refund, plus the admin panel basics | 2 days |
| 3 | WhatsApp: hold, confirm or reject, expiry, refund | 2 days |
| 4 | Customer checkout selector and order status page | 2–3 days |
| 5 | Card: provider session, webhook, refund, Apple Pay | 3–4 days (once the provider account is approved) |
| 6 | Reports, export, receipts and VAT, notifications | 2–3 days |
| 7 | Testing and hardening | 2 days |

## Checks that it is done
- Every order has exactly one payment method and a valid payment status.
- Every money movement is a recorded transaction with a person or the provider attached.
- Every method supports **pay**, **pending with expiry**, and **full or partial refund**, all from the admin dashboard.
- Totals in the admin, the receipts and the Excel export match the transaction records.
