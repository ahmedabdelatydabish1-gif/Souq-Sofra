# Customer accounts, My Orders & Order again

Customers sign in with Google, see all their orders with live status tracking, and can reorder a past order after a live availability and price check.

## 1. Setup

### Google OAuth client (one time)

1. Open [Google Cloud Console → APIs & Services → Credentials](https://console.cloud.google.com/apis/credentials).
2. If asked, configure the **OAuth consent screen** (External, app name "Souq & Sofra", support email, scopes `openid`, `email` and `profile`).
3. **Create credentials → OAuth client ID → Web application.**
4. **Authorized JavaScript origins**: add every site the storefront runs on, for example:
   - `http://localhost:4200` (development)
   - `https://YOUR-DOMAIN.com` and `https://www.YOUR-DOMAIN.com` (production)
5. **Authorized redirect URIs**: leave empty. The site uses the Google Identity Services popup and ID-token flow, so there is no redirect callback.
6. Copy the **Client ID**. No client secret is needed: the API verifies Google's signed ID token against Google's public keys.

### Configuration

| Setting | Environment variable | Default | Notes |
|---|---|---|---|
| `CustomerAuth:Google:ClientId` | `CustomerAuth__Google__ClientId` | *(empty)* | Required for Google sign-in. If it is empty, sign-in is turned off and guest checkout still works. |
| `CustomerAuth:Audience` | `CustomerAuth__Audience` | `SouqSofraCustomer` | Must differ from `Jwt:Audience` (staff). |
| `CustomerAuth:AccessTokenMinutes` | `CustomerAuth__AccessTokenMinutes` | `15` | Access-cookie lifetime (1–60). |
| `CustomerAuth:RefreshTokenDays` | `CustomerAuth__RefreshTokenDays` | `30` | How long a device stays signed in (1–90). |
| `Jwt:Key` | `Jwt__Key` | — | Existing setting. Customer tokens are also signed with it. |

For development, the shared team client ID is already committed in `appsettings.Development.json`, so it works after a pull as long as you open the site at `http://localhost:4200` and your Google account is allowed (a test user, or the app is published). The client ID is public, so committing it is safe; never commit a client secret. To use your own client instead, override it with user secrets (they take precedence):

```bash
cd Backend/SouqSofra.API
dotnet user-secrets set "CustomerAuth:Google:ClientId" "1234567890-abc.apps.googleusercontent.com"
```

The frontend needs no configuration: it gets the public client ID from `GET /api/customer-auth/providers`.

### Database migration

Migration `20261220115811_AddCustomerAccountsAndOrderTracking` only adds things. It creates the `Customers`, `CustomerAuthIdentities`, `CustomerSessions` and `OrderStatusHistory` tables, and adds nullable columns to `Orders` (`CustomerId`, `DeliveryType`, `DeliveryZoneId`, `DeliveryLatitude`, `DeliveryLongitude`, `DeliveryAddressDetails`). Existing orders are not changed.

The API applies migrations automatically at startup (`DbInitializer`). To apply the migration by hand:

```bash
cd Backend
dotnet ef database update -p SouqSofra.Infrastructure -s SouqSofra.API
```

### Deployment: cookies

Customer sessions use **HttpOnly, SameSite=Lax** cookies set by the API, and they are `Secure` outside development. The browser sends them only when the storefront and the API are on the **same site**:

- ✅ `shop.com` + `api.shop.com`, or `localhost:4200` + `localhost:2811`
- ❌ `shop.com` + `shop-api.azurewebsites.net` (different sites: the browser will not send the cookies)

Also, the storefront origin must be listed in `Cors:AllowedOrigins`. The existing policy already allows credentials and custom headers.

## 2. Architecture

```
Browser ──Google button──▶ Google (ID token, with our nonce)
   │
   ├─ POST /api/customer-auth/google/nonce   → nonce (also stored in an HttpOnly cookie)
   ├─ POST /api/customer-auth/google         → verify → find, link or create the account → set cookies
   ├─ POST /api/customer-auth/refresh        → rotate the refresh cookie
   ├─ GET  /api/customer/orders[?scope=active|past]
   ├─ GET  /api/customer/orders/{id}
   ├─ POST /api/customer/orders/{id}/reorder-preview
   └─ POST /api/orders                       → existing checkout; links CustomerId from the cookie
```

### Data model

- **`Customers`** holds profile data only (name, email, phone, avatar, verified flags). It has no credential columns, so new sign-in methods never change it. It is separate from `Users`, which is for staff.
- **`CustomerAuthIdentities`** has one row per sign-in method: `Provider` ∈ `google | email_password | phone_otp` (enforced by a check constraint) plus `ProviderSubject` (the Google `sub`, an email, or a phone number). `SecretHash` is nullable and is used only by email/password. `(Provider, ProviderSubject)` is unique.
- **`CustomerSessions`** stores refresh tokens as SHA-256 hashes. A token is rotated on every refresh. Replaying an already-rotated token revokes the whole session family (theft detection).
- **`OrderStatusHistory`** gets a timestamped row on every status change. It is written by checkout, by staff status updates, by no-show cancellations and by payment expiry.

### Account linking

`CustomerAccountService.SignInAsync` works in this order:

1. **Returning sign-in:** if `(provider, subject)` exists, sign in to that customer.
2. **Link:** otherwise, if the provider reports a **verified** email or phone that matches an existing customer, attach the new method to that customer. Unverified values never link, to prevent account takeover.
3. **Sign up:** otherwise, create a new customer.

### Security

- Two separate JWT schemes. Staff tokens use audience `SouqSofraApp` and are sent in the `Authorization` header. Customer tokens use audience `SouqSofraCustomer` and are read only from the `ss_cat` HttpOnly cookie. Neither scheme accepts the other's tokens.
- Each customer request checks that its session is still active (cached for 20 seconds). Logout, theft detection and disabled accounts therefore take effect almost at once.
- **CSRF:** the cookies are SameSite=Lax, and every state-changing customer request must send the `X-Customer-Request: 1` header. A cross-site page cannot send that header, because it would trigger a CORS preflight and CORS only allows our own origins.
- **Google:** the API checks the signature, issuer, audience (our client ID), expiry, `email_verified`, and a **single-use nonce** bound to the browser by an HttpOnly cookie, which also serves as OAuth state.
- **Order access:** every query in `/api/customer/orders` is filtered by `CustomerId` from the token. Another customer's order returns 404.
- **Prices:** the reorder preview is read-only. Placing the order still goes through `POST /api/orders`, which loads live products, variants, add-ons and delivery zones and prices everything on the server (`OrderPricingService`, shared with the preview). The browser's `unitPrice` is ignored.
- Rate limit: 30 sign-in or refresh calls per minute per IP address.

### Order again flow

1. `reorder-preview` re-checks each item against the live database and gives it one of these statuses:
   - `unavailable`: the product is removed, hidden, or its size no longer exists. The item is skipped.
   - `options_changed`: some add-ons are unavailable. They are dropped and the item is still ordered.
   - `price_changed`: the price is different today.
   - `ok`: nothing changed.

   It also re-prices the delivery fee for the original zone, works out VAT, and checks that the original payment method is still allowed.
2. The review page highlights every change and shows the old and new prices and totals. The customer can change quantities or remove items.
3. **Place order with same details** sends the original contact, address (zone and map pin), notes and payment method to `POST /api/orders`.
   **Edit details** moves the items into the cart and pre-fills checkout, where everything can be changed.
4. Orders placed before this release have no saved zone or map pin. Their preview reports `delivery.ready = false`, and the customer is sent to **Edit details** to set the address again.

## 3. Adding Email + Password or Phone OTP later

No schema change and no change to the account, session, token or orders code is needed:

1. Add a credential record in `Infrastructure/CustomerAuth/CustomerAuthProviders.cs`. Stubs are commented there, for example `EmailPasswordCredential(Email, Password)`.
2. Implement `ICustomerAuthProvider`:
   - **Email/password:** look up the `email_password` identity, verify `SecretHash` (reuse `PasswordHasher`), and return `VerifiedIdentity`. Sign-up should create the identity with a hashed password. Set `EmailVerified = true` only after an email verification step, so it cannot link to a Google account before that.
   - **Phone OTP:** issue a code through an SMS provider (needs a new `PhoneOtpChallenges` table or a cache, with rate limits). On a correct code, return `VerifiedIdentity` with `PhoneVerified = true` and the E.164 number as the subject.
3. Register it in `Program.cs` with `builder.Services.AddScoped<ICustomerAuthProvider, …>()`.
4. Add an endpoint in `CustomerAuthController` that builds the credential and calls the existing `CompleteSignInAsync`.
5. Frontend: the login page already shows a tab for each provider listed in `/providers`. Add the form for that tab in `customer-login.component.ts`.

## 4. Manual test checklist

- [ ] Sign in with Google for the first time: you get the "account created" message, and a `Customers` row and a `google` identity are created.
- [ ] Sign out and sign in again: the same `CustomerId` is used and no duplicate is created.
- [ ] Place an order while signed in: `Orders.CustomerId` is set, and the order appears under **My orders → In progress**.
- [ ] Staff move the order through Preparing → OutForDelivery → Completed: the tracker shows each step with its time.
- [ ] Open another customer's order id at `/account/orders/{id}`: you get "Order not found".
- [ ] Order again with no changes: the page shows "Everything is available", and placing the order creates it with the same address and payment method.
- [ ] Turn off a product and change another product's price, then use Order again: the first is shown as unavailable and skipped, and the second shows the old → new price and the new total.
- [ ] Choose Edit details: the cart is filled with the items, and checkout is pre-filled with the name, phone, zone, map pin, notes and payment method.
- [ ] Wait 15 minutes or more, then open My orders: the session refreshes silently.
- [ ] Remove `CustomerAuth:Google:ClientId`: the login page says sign-in is unavailable, and guest checkout still works.

## 5. WhatsApp confirmation, payment recovery and the checkout login gate

### Every order is confirmed on WhatsApp
| Payment | After placing the order | Message says |
|---|---|---|
| Cash | The status page asks the customer to **Confirm Order via WhatsApp** | "Cash payment - Cash at restaurant (pickup)" or "Cash payment - Cash on delivery" |
| WhatsApp | Same as before: send the order on WhatsApp to get payment details | Asks for payment details |
| Card (paid) | "Payment succeeded, but the order is not confirmed yet" with a **Confirm Order via WhatsApp** button | "Card - paid online ✓" |

- Tapping Confirm calls `POST /api/orders/{id}/whatsapp/confirm?token=…`, which records `Orders.WhatsAppConfirmedAt` (first time only) and returns the `wa.me` link. The app can only record that WhatsApp was *opened* with the message; the restaurant receiving it is the real confirmation.
- The kitchen rules have not changed: staff can still start an order without the WhatsApp confirmation.
- All messages come from one builder (`WhatsAppOrderMessage`) and always include the **signed-in account's name**. If the name typed at checkout is different, it is shown as "Recipient name".

### Customer actions (My Orders, computed by `CustomerOrdersController.ActionsFor`)
| Order state | Actions |
|---|---|
| Card paid, not confirmed, kitchen not started | Confirm Order · **Cancel order (refund)**. The refund goes through Stripe for the full amount and can stay "pending" until Stripe's webhook arrives. |
| Card unpaid (page closed, failed, or never opened), kitchen not started | Retry payment · Change to Cash or WhatsApp (same checks as checkout: method enabled, cash limit, no-shows) · Chat with the restaurant · Cancel |
| Cash or WhatsApp, not confirmed | Confirm on WhatsApp. Customers cannot cancel these themselves; they contact the restaurant. |

Endpoints: `POST /api/customer/orders/{id}/cancel` and `POST /api/customer/orders/{id}/payment-method` with body `{ "paymentMethod": "Cash" | "WhatsApp" }`.

### Payment failure flow
The Stripe cancel URL, and any error opening the card page (`reason=session_error`), lead to `/payment/cancel`. The order is kept, and the customer gets two options:
1. **Go to My Orders**: retry payment, change the payment method, or cancel.
2. **Chat with the restaurant**: `GET /api/orders/{id}/whatsapp?purpose=payment-issue&issue=…` builds a message with the customer's name, the full order and the problem. Issue codes are a fixed list (`cancelled | failed | session_error | expired`), so the browser cannot inject text into the message.

`/payment/success` keeps checking for up to about 50 seconds while Stripe's webhook arrives, then shows the paid-but-not-confirmed screen.

### Login gate at checkout
Guests can browse, customize items and edit the cart, which is saved in localStorage. In the cart, the checkout form is replaced by **Sign in and continue**, which returns to `/cart` after sign-in. The server enforces the same rule: `POST /api/orders` returns `401 { code: "login_required" }` without a customer session, whenever at least one sign-in method is configured. With none configured, guest checkout keeps working.

### Safety net for lost Stripe webhooks
The webhook is still the main signal, but the server no longer depends on it alone:
- **While the customer waits:** `/payment/success` calls `POST /api/payments/{id}/card/sync?token=…` on each check, and the order page calls it once on load. The API asks Stripe for the checkout's status and, if it's paid, applies it immediately.
- **In the background:** every minute, `PaymentExpiryJob` first asks Stripe about checkouts that have been open for at least 1 minute, and only then expires unpaid orders. A paid order is never cancelled as unpaid, even if the customer closed the browser.
- Both paths use the same code as the webhook (`CompleteCardCheckoutAsync`), which ignores repeats, so a payment is never counted twice. When this safety net recovers a payment, a warning is logged ("webhook did not arrive"). If you see that warning in production, check the Stripe webhook setup.
