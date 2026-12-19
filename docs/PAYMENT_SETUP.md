# Payments: what you need to do before going live

All the code for the three payment methods is written. This file lists what only you can do (accounts, keys, settings) and the tests to run before real customers pay. Work through it top to bottom and tick each box.

Progress on the code is in [PAYMENT_CHECKLIST.md](PAYMENT_CHECKLIST.md).

---

## 1. Card payments (Stripe)

Card payments stay hidden from customers until the server has both Stripe keys. Nothing breaks without them.

### 1.1 Create the account and get test keys (about 15 minutes)
- [ ] Sign up at https://dashboard.stripe.com/register using the restaurant's business email.
- [ ] Keep **Test mode** switched on (toggle at the top of the dashboard).
- [ ] Go to **Developers → API keys** and copy the **Secret key** (`sk_test_…`).

### 1.2 Put the keys on your computer (never in the code or git)
In a terminal, from `Backend/SouqSofra.API`:
```
dotnet user-secrets set "Stripe:SecretKey" "sk_test_..."
```

### 1.3 Receive webhooks locally with the Stripe CLI
Stripe tells the server that a payment succeeded by calling the webhook. On your own computer, the Stripe CLI forwards those calls to the API.
- [ ] Install the Stripe CLI: https://docs.stripe.com/stripe-cli (on Windows: `scoop install stripe`, or download the zip).
- [ ] Log in and start forwarding:
  ```
  stripe login
  stripe listen --forward-to https://localhost:2810/api/payments/webhook/stripe --skip-verify
  ```
- [ ] The command prints a secret (`whsec_…`). Save it:
  ```
  dotnet user-secrets set "Stripe:WebhookSecret" "whsec_..."
  ```
- [ ] Restart the API. Leave `stripe listen` running while you test.

### 1.4 Switch card on
- [ ] Admin → **Store settings → Payment settings** → tick **Card** → Save.
  (The Card box can only be ticked after the server has both keys.)

### 1.5 Test in test mode (use any future expiry date, any CVC)
| Card number | What happens |
|---|---|
| `4242 4242 4242 4242` | Payment succeeds |
| `4000 0000 0000 0002` | Declined: the customer stays on Stripe's page and can try another card |
| `4000 0027 6000 3184` | 3-D Secure: approve or fail it in the pop-up |
| `4000 0000 0000 9995` | Declined for insufficient funds |

- [ ] Order by card → Stripe page opens → pay with `4242…` → you return to the order page and it shows **Payment confirmed** within a few seconds.
- [ ] The order shows **Paid** in Admin → Orders, and the payment panel shows the payment with a `pi_…` reference.
- [ ] Declined card (`…0002`): order stays **Awaiting payment**; pay again with `4242…` and it works.
- [ ] 3-D Secure card (`…3184`): approve → Paid. Try again and fail it → not paid.
- [ ] Press **Back** on the Stripe page → the order page shows **Pay now**; pressing it opens a new Stripe page.
- [ ] Duplicate webhook: in the Stripe dashboard → **Developers → Events**, open a `checkout.session.completed` event and press **Resend**. The order is still paid once (one payment in the panel).
- [ ] Partial refund from the admin payment panel (e.g. 10 AED) → status **Partly refunded**; the refund appears in Stripe → Payments.
- [ ] Refund the rest → **Refunded**. The customer's invoice page now shows credit notes.
- [ ] Let a card order expire without paying (or set the card time limit to 30 minutes, the shortest Stripe allows, in settings) → it becomes **Expired**, and its Stripe page no longer accepts payment.

### 1.6 Apple Pay and Google Pay
- [ ] Stripe dashboard → **Settings → Payment methods** → turn on **Apple Pay** and **Google Pay**. They appear automatically on Stripe's page for customers whose phone or browser supports them. Nothing else to configure, because the payment page is hosted by Stripe.

### 1.7 Going live (when Stripe approves the account)
- [ ] In Stripe, complete **Activate payments**: trade license, owner's Emirates ID or passport, the UAE business bank account (IBAN) and the website address. Approval can take a few days.
- [ ] Turn **Test mode** off, then copy the **live** secret key (`sk_live_…`).
- [ ] Stripe dashboard → **Developers → Webhooks → Add endpoint**:
  - URL: `https://<your-api-domain>/api/payments/webhook/stripe`
  - Events: `checkout.session.completed`, `checkout.session.async_payment_succeeded`, `checkout.session.async_payment_failed`, `checkout.session.expired`, `refund.created`, `refund.updated`, `charge.refund.updated`
  - Copy that endpoint's **Signing secret** (`whsec_…`).
- [ ] On the production server, set these as environment variables (on IIS / Azure, add them as app settings):
  ```
  Stripe__SecretKey=sk_live_...
  Stripe__WebhookSecret=whsec_...
  PublicSite__BaseUrl=https://<your-shop-domain>
  ```
  `PublicSite:BaseUrl` is where Stripe sends customers back after paying, and the link used in emails.
- [ ] Make one real payment of a small amount, then refund it from the admin.

---

## 2. Cash

Already usable today.
- [ ] Admin → Store settings → Payment settings: **Cash** is ticked. Optionally set a **maximum cash order**.
- [ ] Admin → Users & roles: drivers and branch staff who take cash have **Confirm payments and collect cash**. Only managers should have **Issue refunds**.
- [ ] Test: place a cash delivery order → Admin → Payments → **Cash not collected** → open it → **Collect cash** (enter e.g. 200 for a 150 order; it shows 50 change) → order becomes **Paid**.
- [ ] Test a cash refund with a reason → **Partly refunded** / **Refunded**.
- [ ] Test **Customer no-show** on another order → order cancelled. After 2 no-shows in 90 days, that phone number can no longer choose cash.
- [ ] At the end of a day, check Admin → Payments → **Cash reconciliation**: each staff member's amount to hand in.

## 3. WhatsApp

- [ ] Get a **WhatsApp Business** number (UAE +971) and install WhatsApp Business on the restaurant's phone.
- [ ] Admin → Store settings → **WhatsApp number**: enter it as `+971 5X XXX XXXX`. Orders are sent to this number.
- [ ] Optionally change the **WhatsApp payment time limit** (default 60 minutes).
- [ ] Decide how staff take the money (payment link from your bank, bank transfer, or a wallet app). Never take card numbers over WhatsApp; the message already tells customers this.
- [ ] Test: order with WhatsApp → press **Send on WhatsApp** → the message arrives on the restaurant phone.
- [ ] Admin: the **Payments** item in the sidebar shows a red count and plays a sound when a new WhatsApp order is waiting (the browser may need one click on the page before it can play sound).
- [ ] **Confirm payment** with the transfer reference → **Paid**, and the kitchen can start.
- [ ] **Reject** another order with a reason → customer sees "Payment not confirmed".
- [ ] Let one run out of time → **Expired**. Try **Extend 30 min** on another (allowed once).
- [ ] Refund a WhatsApp order with the transfer reference of the money you sent back.

---

## 4. Customer emails

The customer gets an email when the order is received, the payment is confirmed, the payment time runs out, and a refund is made. Emails go only to customers who typed an email at checkout. The email field is optional. Until SMTP is set up, emails are only written to the API log.

- [ ] Choose a sender. Easiest options:
  - **Microsoft 365 / Outlook business mailbox**: host `smtp.office365.com`, port 587.
  - **Google Workspace / Gmail**: host `smtp.gmail.com`, port 587. Needs an *App password* (Google account → Security → 2-Step Verification → App passwords).
  - **A sending service** (SendGrid, Brevo, Amazon SES) for better delivery. Each one shows its SMTP host, user and password.
- [ ] Set the values (locally with user-secrets; in production as `Smtp__Host` and so on):
  ```
  dotnet user-secrets set "Smtp:Host" "smtp.office365.com"
  dotnet user-secrets set "Smtp:Port" "587"
  dotnet user-secrets set "Smtp:User" "orders@yourdomain.ae"
  dotnet user-secrets set "Smtp:Password" "..."
  dotnet user-secrets set "Smtp:From" "orders@yourdomain.ae"
  ```
- [ ] Place an order with your own email and check all 4 emails arrive (and not in spam).
- SMS is not built. If you want it, choose an SMS provider (for example Twilio or a UAE SMS gateway) and ask for it to be added to the same message queue.

## 5. Tax invoice (VAT)

Every paid order has an invoice page: customers open it from the **Tax invoice** button on their order page, and staff open it from the payment panel. It can be printed or saved as PDF. Each refund adds a credit note.

- [ ] Admin → Store settings → **Legal & business information**: fill in the legal name (Arabic and English), **TRN**, trade license number, support phone and email. Without a TRN, the page shows "Invoice" instead of "Tax Invoice".
- [ ] Check **VAT percentage** in settings (5%). Prices are treated as **including** VAT.
- [ ] Ask your accountant to look at one invoice and one credit note and confirm they meet the UAE FTA requirements for your business.

## 6. Security before going live

- [ ] **Move the JWT key out of the code.** `Backend/SouqSofra.API/appsettings.json` and `Program.cs` contain a fixed `Jwt:Key`, and it is in git history. Set a new random key (at least 64 characters) as `Jwt__Key` on the server. Every staff member then logs in again once.
- [ ] Serve both the shop and the API over **HTTPS** (Stripe requires HTTPS for live webhooks).
- [ ] Set `PublicSite__BaseUrl` to the real shop address.
- [ ] Turn on automatic database backups.
- [ ] Never send anyone the `sk_live_…` or `whsec_…` values.

## 7. Final run-through (each in Arabic and in English)

- [ ] Card: cart → Stripe → order page → invoice → admin refund.
- [ ] Cash delivery and cash pickup: cart → order page shows "Pay the driver" / "Pay at the branch" → admin collect → invoice.
- [ ] WhatsApp: cart → send message → admin confirm → order page updates by itself → invoice.
- [ ] Excel export (Admin → Export → Orders) shows payment method, status, amounts and reference, and the totals match Admin → Payments → daily report.
- [ ] Automated tests pass: from `Backend`, run `dotnet test` (37 tests).
