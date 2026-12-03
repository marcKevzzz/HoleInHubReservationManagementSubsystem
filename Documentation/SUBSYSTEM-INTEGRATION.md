# Hole In Hub API guide for POS and Ordering

**Live base URL** · `https://holeinhub.runasp.net`

The **POS** and **Ordering** keys each expire 30 days after creation. Store your subsystem’s key in your backend’s secret store as `HOLE_IN_HUB_API_KEY` and send it as the `X-Api-Key` header. Set `HOLE_IN_HUB_BASE_URL` to the live base URL above. REST endpoints start with `/api/v1`. Send JSON bodies with `Content-Type: application/json`.

After setting both environment variables, the POS developer can verify their key with this read-only request:

```powershell
$baseUrl = $env:HOLE_IN_HUB_BASE_URL.TrimEnd('/')
$headers = @{ 'X-Api-Key' = $env:HOLE_IN_HUB_API_KEY }
Invoke-RestMethod -Uri "$baseUrl/api/v1/services" -Headers $headers
```

## POS

| Permission on the POS key | What it allows |
| --- | --- |
| `services.read` | `GET /api/v1/services` lists active services with their public IDs and booking types. |
| `rates.read` | `GET /api/v1/service-rates` returns display rate text. Join to services by `id`. |
| `reservations.read` | `GET /api/v1/reservations?date=YYYY-MM-DD&page=1` or `GET /api/v1/reservations/{id}`. The list uses Manila dates, returns up to 20 items per page, and reports session timestamps in UTC. |
| `reserved-bays.read` | `GET /api/v1/reservations/{id}/bays` returns assigned bay IDs. Match them against the bay directory. |
| `bays.read` | `GET /api/v1/bays` returns bay names and capacities. An active bay may already be booked. |
| `coach-availability.read` | `GET /api/v1/coach-availability?serviceId=YOUR_SERVICE_ID&date=YYYY-MM-DD&startTime=14:00&durationMinutes=60`. Use Manila date and time. An empty result means no coach matched. |
| `deposits.write` | `PUT /api/v1/reservations/{id}/deposit` verifies a paid whole-shop deposit. |
| `settlements.write` | `PUT /api/v1/reservations/{id}/final-settlement` confirms final payment when the checkout pilot is enabled. |
| `customer-profile.read` | `POST /api/v1/customers/shared-profile` reads customer-approved contact details. See [profile sharing](#customer-approved-profile-sharing). |

Use the public reservation ID returned by the API in `{id}`.

### Verify a whole-shop deposit

Call `PUT /api/v1/reservations/{id}/deposit` after POS verifies payment for the exact saved deposit amount in Philippine pesos. Send a body like this:

```json
{
  "paymentReference": "pos-payment-812",
  "eventId": "pos-event-3901",
  "amount": 5000.00,
  "currency": "PHP",
  "verifiedAt": "2026-12-01T06:00:00Z",
  "status": "paid"
}
```

Use unique POS payment and event references. On retry, send the same evidence. A `200` with `confirmed` means the booking’s active hold was confirmed. A `200` with `requires_reconciliation` means the payment evidence was saved and the booking could not be confirmed, for example because the hold expired. A different amount or reused reference can return `409`. Migration `035_PosDeposits` is applied on the live site, and an active key already granted `deposits.write` can call this endpoint.

### Report final settlement

Call `PUT /api/v1/reservations/{id}/final-settlement` after POS confirms settlement of every bill linked to the visit, including split bills. Send `billReference`, `eventId`, `verifiedAt` in ISO 8601 UTC, and `status` set to `fully_settled`. Reuse the evidence on retry. Staff record departure and complete checkout in Hole In Hub. POS handles payment collection, receipts, refunds, and reconciliation.

## Ordering

| Permission on the Ordering key | What it allows |
| --- | --- |
| `ordering.sign-in` | Authenticates the configured OpenID Connect client during sign-in. |
| `customers.create` | `POST /api/v1/customers` creates a customer contact profile. |
| `customer-profile.read` | `POST /api/v1/customers/shared-profile` reads customer-approved contact details. |
| `ordering.profile.read` | `POST /api/v1/customers/shared-full-profile` reads the separately approved full profile. |

### Create a customer contact

Call `POST /api/v1/customers` with a new hyphenated UUID in `Idempotency-Key`. On retry, use the same API key, UUID, and body. First name, last name, and phone are required. Email, birthdate, address, and profile photo are optional. Send a body like this:

```json
{
  "firstName": "Alex",
  "lastName": "Reyes",
  "phone": "+639171234567",
  "email": "alex@example.test",
  "birthdate": "1990-01-01",
  "address": "50 Holy Spirit Drive"
}
```

For a photo, add `profilePhoto` with a `data` field containing standard Base64 image bytes without a data-URL prefix. The decoded image limit is 4 MiB. Supported formats are PNG, JPEG, WebP, AVIF, and GIF. Sending a different photo when one is already saved returns `400`. Save the returned `customerId` as the contact record ID.

### Sign in

For **Continue with Hole In Hub**, register the exact HTTPS callback with the Hole In Hub administrator and use the key with `ordering.sign-in` as the OIDC client secret. Discover the provider at `https://holeinhub.runasp.net/.well-known/openid-configuration` when enabled. Use authorization code flow with `openid`, PKCE S256, state, and nonce. Store the verified issuer and `sub` together as the customer identity.

## Customer-approved profile sharing

Use the public approval link from your subsystem’s private key export, or replace `{keyId}` with that key’s public ID from API Keys. The customer signs in and chooses whether to share.

| Flow | Customer approval URL | API request |
| --- | --- | --- |
| Contact details · POS or Ordering | `https://holeinhub.runasp.net/my-profile/share/{keyId}` | `POST /api/v1/customers/shared-profile` returns `accountId`, first and last name, email, and phone. |
| Full profile · Ordering | `https://holeinhub.runasp.net/my-profile/share/{keyId}?full=true` | `POST /api/v1/customers/shared-full-profile` also returns optional address, birthdate, and a photo object with `contentType` and Base64 `data`. |

Within five minutes of approval, send the request with your subsystem key in `X-Api-Key` and the one-time code in `X-Customer-Approval`. The request has no JSON body. Ask for a fresh approval to retrieve updated details or replace an expired or used code. If Ordering uses sign-in, match the returned `accountId` to the signed-in `sub` before attaching profile details.

## Handling busy responses

- On `429`, wait at least the number of seconds in `Retry-After` before sending another request with that key.
- On a capacity `503`, honor `Retry-After`. For a transient `503` without that header or a network timeout, use a growing delay with a small random offset and cap the retry attempts. A persistent `503` can require a service or database configuration fix.
- For supported idempotent writes with an uncertain outcome, retry with the same API key, route, operation identifier, and payload. Keep the same `Idempotency-Key` for customer and service writes or the same `eventId` for POS evidence. For a shared-profile request that may have redeemed its one-time code, get a new approval if redemption fails.

## Troubleshooting

- `400` · Check body fields, formats, or the required idempotency header.
- `401` · Check whether the key is valid, active, and issued for the live environment.
- `403` · Check the endpoint’s permission and, where required, the customer approval code.
- `404` · Check the public reservation ID and route.
- `409` · Compare the payment evidence with the saved booking or prior event before retrying.
- `429` · The API key reached its minute quota. Wait for `Retry-After`.
- `503` · The API may be busy or a dependency or feature may be unavailable. Follow the retry guidance above and share the correlation ID if the issue persists.

When asking for help, share the route, HTTP status, and `X-Correlation-ID` response header. Keep keys, approval codes, and customer data out of chat and logs.
