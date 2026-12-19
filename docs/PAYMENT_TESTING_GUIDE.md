# Testing the payment feature

This guide is for a teammate reviewing the payments pull request. It takes you from a fresh pull to testing all three payment methods (Cash, WhatsApp, Card) on your own computer. Allow about 1 hour.

Card payments use Stripe in **test mode**: no real money moves, and you pay with Stripe's test card numbers.

---

## 1. Get the code and start the app

1. Check out the PR branch and pull:
   ```
   git fetch origin
   git checkout Updates
   git pull
   ```
2. Start the API from `Backend/SouqSofra.API` (it listens on https://localhost:2810 and http://localhost:2811):
   ```
   dotnet run
   ```
   On start-up the API applies the new database migration (`AddPaymentTracking`) automatically. Your existing local database keeps its data.
3. Start the frontend from `Frontend`:
   ```
   npm install
   ng serve
   ```
4. Log in to the admin at http://localhost:4200 with the demo admin account:
   - Email: `demo.admin@souqsofra.com`
   - Password: `SouqSofra@Demo2026`

   If you were logged in before, log in again: the local login signing key changed in this PR.

Cash and WhatsApp work now. Card needs the Stripe setup in step 2.

---

## 2. Set up Stripe test mode (for Card only)

You need two keys, stored on your own computer only. **Never commit them or paste them in chat or in the PR.**

1. **Secret key** (`sk_test_…`): ask the project owner to invite you to the team's Stripe sandbox (Stripe dashboard → Settings → Team, role **Developer**). Then copy the key from **Developers → API keys**. You can also make your own free Stripe account and use its test key.
2. Save it, running this in `Backend/SouqSofra.API`:
   ```
   dotnet user-secrets set "Stripe:SecretKey" "sk_test_..."
   ```
3. Install the Stripe CLI: https://docs.stripe.com/stripe-cli. On Windows you can use `scoop install stripe`, or download the zip and add it to your PATH.
4. Log in. This opens a browser so you can approve the CLI:
   ```
   stripe login
   ```
5. Get your **webhook secret** (`whsec_…`) and save it. Each computer has its own webhook secret, so you can't use someone else's:
   ```
   stripe listen --print-secret
   dotnet user-secrets set "Stripe:WebhookSecret" "whsec_..."
   ```
6. Start forwarding webhooks. Keep this window open the whole time you test cards:
   ```
   stripe listen --forward-to https://localhost:2810/api/payments/webhook/stripe --skip-verify
   ```
7. **Restart the API** so it reads the keys.

---

## 3. Turn the payment methods on

Admin → **Store settings → Payment settings**:
- Tick **Cash**, **WhatsApp** and **Card**. Card can only be ticked once the API has both Stripe keys.
- Enter a WhatsApp number in UAE format, for example `+9715XXXXXXXX`. Your own number is fine for testing.
- Keep the default time limits and cash maximum.
- Save.

---

## 4. Test cases

Do each case once in **Arabic** and once in **English**. Tick the box when the result matches; if it doesn't, note the order ID and what you saw.

### 4.1 Cash
- [ ] **Pickup + Cash:** the label reads "pay at branch". After you place the order, the status page shows **Pending**, the cart is empty, and the order appears in Admin → Orders.
- [ ] The order can move to **Preparing** while still unpaid.
- [ ] Payment panel → **Collect cash** → **Paid**. The panel shows who collected it.
- [ ] **Refund** 10 AED with a reason → **Partly refunded**. Refund the rest → **Refunded**.
- [ ] **Delivery + Cash:** the label reads "pay the driver".
- [ ] **No-show** → **Cancelled**, and the phone number is flagged.
- [ ] An order above the cash maximum (if one is set) is refused with a clear message.

### 4.2 WhatsApp
- [ ] Place an order with WhatsApp → status **Awaiting payment**. The order does **not** go to the kitchen.
- [ ] **Send on WhatsApp** opens WhatsApp with the order details. The message says card numbers are never requested.
- [ ] The admin sidebar shows a badge and plays a sound for the new order. Payments page → it's in the WhatsApp queue with a countdown.
- [ ] **Confirm** without a reference → refused. With a reference → **Paid**.
- [ ] New order → **Reject** with a reason → not paid, and the customer page shows it.
- [ ] New order → **Extend time** works once only.
- [ ] New order → let it run out of time → **Expired**.
- [ ] Paid WhatsApp order → **Refund** with a reference → **Refunded**.

### 4.3 Card (Stripe)
Use any future expiry date, any CVC and any name.

| Card number | Result |
|---|---|
| `4242 4242 4242 4242` | Succeeds |
| `4000 0000 0000 0002` | Declined |
| `4000 0027 6000 3184` | Asks for 3-D Secure |
| `4000 0000 0000 9995` | Insufficient funds |

- [ ] Choose Card → Stripe's page opens → pay with `4242…` → you return to the order page, which shows **Payment confirmed** within a few seconds. The `stripe listen` window shows `checkout.session.completed [200]`.
- [ ] Admin: the order is **Paid**, and the payment panel shows a `pi_…` reference.
- [ ] Declined card (`…0002`) → you stay on Stripe's page; pay again with `4242…` → **Paid**.
- [ ] 3-D Secure (`…3184`): approve → **Paid**. On a new order, choose fail → not paid.
- [ ] Press **Back** on Stripe's page → the order page shows **Pay now**, which opens a new Stripe page.
- [ ] Duplicate webhook: Stripe dashboard → Developers → Events → open a `checkout.session.completed` event → **Resend**. The order is still paid once (one payment in the panel).
- [ ] Partial refund (10 AED) → **Partly refunded**, and the refund appears in Stripe → Payments. Refund the rest → **Refunded**.
- [ ] Invoice page (`/order/:id/receipt`) shows the tax invoice, and credit notes after refunds.
- [ ] Card expiry: set the card time limit to 30 minutes, leave an order unpaid → **Expired**, and its Stripe page no longer accepts payment.

### 4.4 General
- [ ] With a method turned off in settings, it disappears from the cart.
- [ ] The Excel export includes the payment columns.
- [ ] Payments → Daily report totals match the orders you made.

---

## 5. Problems?

| Symptom | Likely cause |
|---|---|
| Card box can't be ticked | One of the two Stripe keys is missing, or the API wasn't restarted |
| Paid on Stripe, but the order stays "Awaiting payment" | `stripe listen` isn't running, the API isn't on https://localhost:2810, or the webhook secret is another computer's |
| `stripe listen` shows `[400]` | Webhook secret mismatch: run step 2.5 again and restart the API |
| Login fails right after pulling | Log out and in again (new local signing key) |
| API won't start: "Jwt:Key is missing" | The API isn't running in Development. Use `dotnet run` |

Report results in the PR: list the ticked cases and anything that failed, with the order ID.
