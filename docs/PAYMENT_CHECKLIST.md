# Payments Checklist

Tracks [PAYMENT_PLAN.md](PAYMENT_PLAN.md). Tick each item when it is done.

## Phase 0: Prerequisites

### Owner / business actions
- [ ] Choose a card payment provider (Stripe or N-Genius)
- [ ] Apply for the provider account (trade license, business bank account, website domain)
- [ ] Provider account approved; test-mode and live API keys received
- [ ] Get a WhatsApp Business number for the restaurant (UAE +971)
- [ ] Confirm the VAT tax registration number (TRN), or confirm the restaurant is not VAT-registered
- [ ] Legal review of the policy page texts (refund, delivery, terms, privacy)
- [ ] Fill in the legal and business details in admin settings

### Code
- [x] Legal and business settings keys (legal name, TRN, trade license number, support email and phone, policies date)
- [x] "Legal & business information" section in admin settings
- [x] WhatsApp number read from settings, not hard-coded
- [x] Policy pages: refund, delivery, terms, privacy (Arabic and English)
- [x] Policy links in the footer, plus legal name and TRN
- [x] "By placing an order you agree…" line on the cart page

## Phase 1: Shared payment model (backend)
- [x] `PaymentMethod` values Card / Cash / WhatsApp, validated on the server
- [x] `PaymentStatus` with the full set of statuses
- [x] `PaymentStateMachine` with the allowed transitions
- [x] Kitchen rule: `Preparing` only if Paid, or a cash order that is Pending
- [x] Cancelling a paid order starts a refund
- [x] Migration: new `Order` columns (`CashCollectionPoint`, `AmountPaid`, `AmountRefunded`, `PaymentExpiresAt`, `PaidAt`, `VatAmount`, receipt date)
- [x] `PaymentTransactions` table
- [x] `PaymentEvents` audit table
- [x] Settings (the existing `WhatsApp` key is reused instead of a new `WhatsAppOrderNumber`): `CashMaxOrderAmount`, `CardPaymentTimeoutMinutes`, `WhatsAppPaymentTimeoutMinutes`, `PaymentMethodsEnabled`
- [x] `IPaymentService` with Card, Cash and WhatsApp handlers
- [x] `PaymentExpiryJob` background service
- [x] Order creation: validate the payment method and cash maximum
- [x] Order creation: validate the customer name and UAE phone number
- [x] Rate limit on `POST /api/orders`
- [x] Idempotency key on order creation
- [x] Starting payment status set per method
- [x] Response returns `nextAction` and an order view token
- [x] Remove the separate `/whatsapp` order route

## Phase 2: Pay, pending and refund for each method

### 2.1 Card
- [ ] Provider keys stored in user-secrets or environment variables
- [ ] `POST /api/payments/{orderId}/card/session`
- [ ] Webhook endpoint with signature check and duplicate protection
- [ ] Payment success sets the order to Paid; failure sets it to Failed
- [ ] Retry payment from a Failed order
- [ ] Expiry stops the provider session
- [ ] Full and partial refunds through the provider API
- [ ] Refund webhook updates the refund status
- [ ] Apple Pay / Google Pay enabled

### 2.2 Cash
- [x] Collection point set automatically (Branch for pickup, Driver for delivery)
- [x] `POST /api/admin/payments/{orderId}/cash/collect`
- [x] "Cash not collected" filter (API queue; admin screen in Phase 4)
- [x] Warning when an order is Completed but cash is still Pending (API queue `completed-unpaid`; admin screen in Phase 4)
- [x] No-show sets Cancelled and flags the phone number
- [x] Manual cash refund with a required reason
- [x] Daily cash reconciliation report per collection point and staff member (there is no driver record yet; staff who press "collect" are counted)

### 2.3 WhatsApp
- [x] Order held as AwaitingPayment (not sent to the kitchen)
- [x] Server builds the WhatsApp message from the saved order
- [x] `POST /api/admin/payments/{orderId}/manual/confirm` with a required reference
- [x] `POST .../manual/reject` with a reason
- [x] Admin queue of WhatsApp orders awaiting confirmation (API; countdown screen in Phase 4)
- [x] Expiry after the timeout; staff can extend the time once
- [x] Manual refund with a required reference
- [x] Message template states that card numbers are never requested

## Phase 3: Customer frontend
- [x] Payment-method selector (three cards; disabled methods hidden)
- [x] Cash label changes with fulfillment (pay at branch or pay the driver)
- [x] Remove the hard-coded payment method and the pop-up-first logic
- [x] Clear the cart only after the server saves the order
- [x] Order status page `/order/:orderId?t=token` (order ID, because order numbers restart every 48 hours)
- [x] Actions on the status page: Send on WhatsApp / Pay on arrival (card Pay now / Retry buttons come with Phase 2.1)
- [x] Status page checks the server for updates while payment is waiting
- [x] `/payment/success` and `/payment/cancel` pages
- [x] Payment types and fields in `models.ts`
- [x] Arabic and English text for every new label

## Phase 4: Admin dashboard
- [x] Payment-method and payment-status badges on order lists
- [x] Filters for payment method and payment status
- [x] "Needs action" tab (Orders page) and the Payments page queues, with the WhatsApp countdown
- [x] Payment panel in order details: transactions and event timeline
- [x] Buttons: Confirm, Reject, Collect cash, Extend time, Refund, Retry card link (the card link itself comes with Phase 2.1)
- [x] Permissions: `payments.view`, `payments.confirm`, `payments.refund`, `payments.reports`
- [x] Daily payments report by method (`GET /api/admin/payments/reports/daily`), with cash reconciliation
- [x] Payment columns in the Excel export
- [x] Settings page: methods on/off, WhatsApp number, timeouts, cash maximum (Card stays off until a provider is connected)

## Phase 5: Receipts and notifications
- [ ] VAT tax invoice for each Paid order
- [ ] Credit note for each refund
- [ ] Customer email or SMS: order received
- [ ] Customer email or SMS: payment confirmed
- [ ] Customer email or SMS: payment expired
- [ ] Customer email or SMS: refund issued
- [ ] Admin alert for new WhatsApp orders awaiting confirmation

## Phase 6: Security and reliability
- [ ] Webhook signature check and duplicate protection verified
- [ ] Order status page requires its token
- [ ] Payment actions run in database transactions and are logged in `PaymentEvents`
- [ ] Refund amount limited to `AmountPaid − AmountRefunded`
- [ ] Totals calculated only on the server
- [ ] No card data stored or passed through the restaurant's server

## Phase 7: Testing
- [ ] Unit tests: allowed and forbidden status changes
- [ ] Unit tests: refund amount limits
- [ ] Unit tests: expiry job
- [ ] Card test mode: success, declined, 3-D Secure, duplicate webhook, full and partial refund
- [ ] Manual flows: cash collect and refund
- [ ] Manual flows: WhatsApp confirm, reject, expire and refund
- [ ] End-to-end: each method from cart to order status page, in Arabic and English

## Done when
- [ ] Every order has exactly one payment method and a valid payment status
- [ ] Every money movement is a recorded transaction with a person or the provider attached
- [ ] Every method supports pay, pending with expiry, and full or partial refund from the admin
- [ ] Totals in the admin, receipts and Excel export match the transaction records
