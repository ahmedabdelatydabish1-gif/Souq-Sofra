# Going live: connecting the client's accounts

This guide is for the team deploying Souq & Sofra for the restaurant. It covers what the client must provide, how to connect their Stripe account, WhatsApp number and email, and the checks to make before real customers pay.

**Rule:** the live Stripe account belongs to the **restaurant**, not to us. Money is paid into the bank account attached to the Stripe account, and Stripe checks the business documents of the account holder. We only get **Developer** access to it.

No code changes are needed to switch accounts. Everything below is configuration.

---

## 1. What the client must provide

Ask the client for these before the launch date:

| Item | Used for |
|---|---|
| Stripe account, **activated** (see section 2) | Card payments |
| An invitation for us to their Stripe account as **Developer** | Getting the keys and setting up the webhook |
| WhatsApp Business number (+971…) | WhatsApp payment orders |
| Legal business name, tax number (TRN) or confirmation they are not VAT-registered, trade license number | Invoices, footer, policy pages |
| Support email and phone | Footer, policy pages, customer emails |
| Approved texts for the refund, delivery, terms and privacy pages | Policy pages (Stripe also checks these exist) |
| An email account for sending (SMTP: host, port, username, password, sender address) | Customer emails (optional; orders work without it) |
| The shop domain and API domain, for example `souqsofra.ae` and `api.souqsofra.ae` | Frontend build and server settings |

---

## 2. Client: open and activate the Stripe account

The client does this themselves, because it needs their documents. Activation can take a few days, so start early.

1. Sign up at https://dashboard.stripe.com/register with the restaurant's business email. Country: **United Arab Emirates**.
2. **Activate payments** and provide:
   - Trade license
   - Owner's Emirates ID or passport
   - The business's UAE bank account (IBAN)
   - The website address, with the policy pages already published
3. Settings → **Team** → invite our developer's email with the **Developer** role.
4. Optional: Settings → **Payment methods** → turn on **Apple Pay** and **Google Pay**. They then appear automatically on Stripe's payment page.

---

## 3. Us: connect Stripe

In the **client's** Stripe account, with **Test mode off**:

1. **Developers → API keys** → copy the **Secret key** (`sk_live_…`). Don't paste it in chat, email or git; put it straight into the server settings (section 5).
2. **Developers → Webhooks → Add endpoint**:
   - URL: `https://<api-domain>/api/payments/webhook/stripe`
   - Events:
     - `checkout.session.completed`
     - `checkout.session.async_payment_succeeded`
     - `checkout.session.async_payment_failed`
     - `checkout.session.expired`
     - `refund.created`
     - `refund.updated`
     - `charge.refund.updated`
   - Copy that endpoint's **Signing secret** (`whsec_…`).

   Use this dashboard endpoint in production, not the `stripe listen` secret from development.

---

## 4. Build the frontend

1. In `Frontend/src/environments/environment.prod.ts`, set the live API address (no trailing slash):
   ```ts
   apiOrigin: 'https://api.<client-domain>',
   ```
2. Build:
   ```
   ng build
   ```
3. Upload `Frontend/dist/souq-sofra-frontend/browser` to the web host.

   Configure the host to serve `index.html` for unknown paths. Otherwise links like `/order/123` and `/payment/success` return 404.

---

## 5. Server settings (environment variables)

Set these on the API server (IIS: environment variables or `web.config`; Azure: App settings). The double underscore `__` is the standard .NET way of writing `:` in a setting name.

```
ASPNETCORE_ENVIRONMENT=Production

# Database
ConnectionStrings__DefaultConnection=<production SQL Server connection string>

# Login signing key: a new random value, 64+ characters. Never reuse the development one.
Jwt__Key=<random>

# Sites allowed to call the API, and where Stripe sends customers back
Cors__AllowedOrigins__0=https://<client-domain>
Cors__AllowedOrigins__1=https://www.<client-domain>
PublicSite__BaseUrl=https://<client-domain>

# Stripe (client's live account)
Stripe__SecretKey=sk_live_...
Stripe__WebhookSecret=whsec_...
Stripe__Currency=aed

# Behind a proxy (IIS ARR, nginx, Cloudflare, Azure): so rate limits see each customer's real IP
ForwardedHeaders__KnownProxies__0=<proxy IP>
# or, only when the API cannot be reached except through the proxy (e.g. Azure App Service):
# ForwardedHeaders__TrustAllProxies=true

# Customer emails (optional)
Smtp__Host=...
Smtp__Port=587
Smtp__User=...
Smtp__Password=...
Smtp__From=orders@<client-domain>
Smtp__EnableSsl=true

# Admin accounts: set strong passwords. The demo admin's default password is public in the repo.
BootstrapUsers__Admin__Password=<strong>
BootstrapUsers__SuperAdmin__Password=<strong>
BootstrapUsers__Developer__Password=<strong>
BootstrapUsers__DemoAdmin__Password=<strong, or disable the account after first login>
```

To generate a random key in PowerShell:
```
[Convert]::ToBase64String((1..48 | % { Get-Random -Max 256 }))
```

The API won't start in Production without `Jwt__Key`. It also needs HTTPS (a certificate on the API domain), because Stripe only sends webhooks to `https://` addresses.

---

## 6. Admin settings (after the first start)

Log in to the admin on the live site:

1. **Store settings → Legal & business information:** legal name, TRN, trade license number, support email and phone, policies date.
2. **Store settings → Payment settings:**
   - WhatsApp number: the client's (+971…)
   - Methods: tick Cash, WhatsApp and Card
   - Check the time limits and the cash maximum with the client
3. Replace the policy page texts with the approved versions.
4. Change the password of every seeded admin account, and remove accounts that aren't needed.

---

## 7. Launch checks

Do these on the live site before announcing it:

- [ ] Open the site: products and images load, and the browser console shows no CORS errors.
- [ ] **Real card payment** of a small amount (e.g. 1 AED) with a real card → the order is **Paid** within seconds.
- [ ] Stripe → Developers → Webhooks → the endpoint shows the events delivered with status **200**.
- [ ] **Refund** that payment from the admin → **Refunded** in the admin and in Stripe.
- [ ] Cash order → Collect cash → Paid.
- [ ] WhatsApp order → the message opens to the **client's** number → Confirm → Paid.
- [ ] Customer email arrives (if SMTP is set).
- [ ] Invoice page shows the client's legal name and TRN.
- [ ] Place 6 orders quickly from two different phones: neither is blocked after another's orders (checks the proxy setting).

---

## 8. Handover to the client

- Explain where to see payouts: Stripe → **Balance / Payouts**. Stripe pays out to their IBAN on its payout schedule.
- Disputes and chargebacks arrive in Stripe → **Disputes**. The client must answer them there, by the deadline Stripe shows.
- Remove our developer access from their Stripe team when the support period ends, or keep it under the support contract.
- Keep the Stripe and server secrets only in the server settings and the client's password manager.
