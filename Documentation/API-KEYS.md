# API keys and subsystem integration

Hole In Hub exposes a versioned HTTP API for other subsystems. Use it from your backend to read services, rates, reservations, bays, and coach availability. Keys with additional permissions can manage service offerings, create customer contact records, or retrieve contact details a signed-in customer has approved for sharing.

## Get connected

1. Ask a Hole In Hub administrator for the base URL, a key for your subsystem and environment, and the permissions required for your endpoints. Use HTTPS for deployed environments. A `localhost` URL only works on the machine running that preview.
2. Save the full key in your backend's secret store or inject it as `HOLE_IN_HUB_API_KEY`. Keep it out of frontend code, source control, URLs, and logs. Treat the admin screen's **Download key & guide** file as a secret because it includes the full key.
3. Send the full key as `X-Api-Key` on every API request. The full value includes both parts of the key and the dot. Start with a GET route your key is allowed to call.

For example, with `services.read` and both environment variables set in PowerShell:

```powershell
$baseUrl = $env:HOLE_IN_HUB_BASE_URL.TrimEnd('/')
$headers = @{ 'X-Api-Key' = $env:HOLE_IN_HUB_API_KEY }
Invoke-RestMethod -Uri "$baseUrl/api/v1/services" -Headers $headers
```

JSON responses use camelCase field names. Collection endpoints return arrays except for the paginated reservation list. Successful requests in this guide return HTTP `200`, including creates and updates. Treat IDs as opaque strings and use the returned ID when making follow-up requests.

## Endpoint and permission reference

All paths in this table start with `/api/v1`. Permissions are checked individually. For example, a key with `services.read` needs `rates.read` as well to call `/service-rates`.

| Method and path | Required permission | Success response |
| --- | --- | --- |
| `GET /services` | `services.read` | Active services with `id`, `title`, `summary`, `bookingService`, `maxPax` |
| `GET /service-rates` | `rates.read` | Active services with `id`, `title`, `rateText`. Join to `/services` by `id`. `rateText` is display text. |
| `POST /services` | `services.create` | `{ "id": "…" }` for the new unpublished service |
| `GET /services/{id}/details` | `services.update` | `id`, `title`, `summary`, `details`, `revision` |
| `PUT /services/{id}/details` | `services.update` | `{ "id": "…" }` after saving the service text |
| `GET /services/{id}/rate` | `rates.update` | `revision`, `baseRate` as a number in Philippine pesos |
| `PUT /services/{id}/rate` | `rates.update` | `{ "id": "…" }` after updating the base rate |
| `GET /services/{id}/publication` | `services.publish` | `id`, `active`, `revision` |
| `PUT /services/{id}/publication` | `services.publish` | `{ "id": "…" }` after publishing or withdrawing the service |
| `GET /reservations?date=YYYY-MM-DD&page=1` | `reservations.read` | `page`, `total`, `items`. Each item has `id`, `reference`, `service`, `status`, `startUtc`, `endUtc`. |
| `GET /reservations/{id}` | `reservations.read` | A single reservation with the same fields as a list item. The path accepts the API `id` or the visible booking `reference`. |
| `GET /reservations/{id}/bays` | `reserved-bays.read` | Reservation `id` and `bayIds` array, plus `coachId` and `coachName` for coaching bookings |
| `PUT /reservations/{id}/deposit` | `deposits.write` | Reservation `reservationId` and `status` of `confirmed` or `requires_reconciliation` |
| `GET /bays` | `bays.read` | Bay directory with `id`, `name`, `service`, `active`, `maxPlayers`, `maxTotalGuests` |
| `GET /coach-availability?serviceId=…&date=YYYY-MM-DD&startTime=14:00&durationMinutes=60` | `coach-availability.read` | Available coaches with `id` and `name` |
| `POST /customers` | `customers.create` | `{ "customerId": "…" }` for the contact record |
| `POST /customers/shared-profile` | `customer-profile.read` | Approved `accountId`, `firstName`, `lastName`, `email`, `phone`. Email and phone can be null. |

`settlements.write` authorizes the POS final settlement endpoint when the checkout pilot is enabled. See the [POS confirmation contract](specs/pos-settlement-checkout.md#pos-confirmation-api). Customer registration and sign-in go through the shared account flow. If you need to read a signed-in customer's contact details, use the approval flow below.

### Verify a whole-shop deposit

After POS verifies that the saved deposit was paid in full, send `PUT /api/v1/reservations/{id}/deposit` with the public reservation ID, `X-Api-Key`, and JSON:

```json
{"paymentReference":"pos-payment-812","eventId":"pos-event-3901","amount":5000.00,"currency":"PHP","verifiedAt":"2026-12-01T06:00:00Z","status":"paid"}
```

Use the exact saved deposit amount in Philippine pesos. Use a stable, unique POS event ID and payment reference, and retry with the same evidence. A valid, pending booking with a current hold becomes confirmed. A verified payment that cannot confirm the booking is recorded for reconciliation, and the response status is `requires_reconciliation`. An exact retry returns the same outcome. A reused event or payment reference on another booking, conflicting evidence, or a mismatch with the saved amount returns `409`. A missing reservation returns `404`. Requests return `503` until migration `035_PosDeposits` is applied. POS owns collection and receipts.

For rollout, apply the migration with the Migrator before enabling POS calls. In the POS sandbox, verify an exact replay, a changed amount, and a payment reported after the hold expires. Give POS an environment-specific key with `deposits.write`. Previously issued keys with that scope continue to work until expiry or revocation. The existing whole-shop booking and checkout configuration still controls how deposit holds are created.

### Read a schedule or check availability

- **Reservations** accepts a Manila calendar date (`Asia/Manila`, UTC+8) between 2000 and 2100. It returns bookings overlapping that day, up to 20 per page, with `page` defaulting to `1` and `total` counting matching bookings across all pages. `startUtc` and `endUtc` are UTC. Use the returned `id` for lookups and `reference` when displaying a booking reference to staff.
- **Bays** returns the resource directory. Match a reservation's `bayIds` against directory `id` values. The directory's `active` flag describes the resource's configuration. It does not indicate time-slot availability.
- **Coach availability** takes an active individual coaching service ID (`PhilippineCoach` or `KpgaPro` booking type), a Manila date and start time, and a duration in minutes. The slot must satisfy the service's booking rules, including lead time. An empty array means no matching coach is available. The check does not reserve capacity or guarantee a bay.

### Create or update data

For `POST /services`, `POST /customers`, and the service `PUT` routes, send `Content-Type: application/json` and an `Idempotency-Key` header containing a UUID with hyphens. Generate a new UUID for each distinct operation. If a request times out or the connection drops, retry with the same API key, UUID, route, and body. Service and customer creation are tied to the issuing key's ID, so reconcile any uncertain creates before rotating credentials.

| Operation | Example JSON body |
| --- | --- |
| Create service | `{"title":"Weekday simulator practice","summary":"Indoor simulator practice","details":"One practice session in a regular bay.","bookingService":"Regular"}` |
| Edit service text | `{"revision":3,"title":"Weekday simulator practice","summary":"Indoor simulator practice","details":"Bring your own clubs or ask staff about rentals."}` |
| Edit base rate | `{"revision":3,"baseRate":800}` |
| Publish or withdraw service | `{"revision":3,"active":true}` |
| Create customer contact | `{"firstName":"Alex","lastName":"Reyes","phone":"+639171234567","email":"alex@example.com","birthdate":"1990-01-01","address":"50 Holy Spirit Drive"}` |

Customer creation also accepts an optional `profilePhoto` object with a `data` field containing standard Base64 image bytes without a data-URL prefix. The server detects PNG, JPEG, WebP, AVIF, or GIF from the bytes and accepts up to 4 MiB of decoded data. Email, birthdate, address, and profile photo may all be omitted. An existing customer photo is preserved. Supplying a different photo for the same customer returns HTTP `400`.

For example, to create a draft with `services.create`, keep `$writeHeaders` and `$body` for retries of this same operation:

```powershell
$writeHeaders = $headers.Clone()
$writeHeaders['Idempotency-Key'] = [guid]::NewGuid().ToString('D')
$body = @{
    title = 'Weekday simulator practice'
    summary = 'Indoor simulator practice'
    details = 'One practice session in a regular bay.'
    bookingService = 'Regular'
} | ConvertTo-Json
Invoke-RestMethod -Method Post -Uri "$baseUrl/api/v1/services" `
    -Headers $writeHeaders -ContentType 'application/json' -Body $body
```

- **Create a service.** `bookingService` must be `Regular`, `VIP`, `PhilippineCoach`, `KpgaPro`, `KpgaGroup`, or `WholeShop`. The new service starts unpublished with the venue cover and default pricing for its booking type. Save its returned ID and review the pricing before publishing.
- **Update a service.** GET the relevant `/details`, `/rate`, or `/publication` route and include its current `revision` in the PUT body. These routes use the same service revision. Re-read before another edit, even if the previous edit touched a different field. Rate updates preserve the other pricing settings. To withdraw a service, send `"active": false`.
- **Handle a conflict.** On `409`, fetch the service again and compare the latest values before sending a new edit with a new UUID. If the response says upcoming bookings require review, ask Hole In Hub staff to review the change.
- **Create a customer contact.** Send `firstName`, `lastName`, and a valid `phone`. Omit `email` if unavailable. Save the returned `customerId` as the identifier of the contact record. Creating a contact record does not create a sign-in account.

### Read customer-approved contact details

1. Send the customer to `<base-url>/my-profile/share/<key-id>`, using the key ID before the dot in the full API key. Keep the secret after the dot private. The customer signs in, sees the integration's key name, and chooses whether to share their contact details.
2. Receive the approval code from the customer and have your backend send `POST /api/v1/customers/shared-profile` with both `X-Api-Key` and `X-Customer-Approval`. This request has no JSON body or idempotency header.
3. Redeem the code within five minutes using the same integration key the customer approved. Codes are single-use and held in the issuing app instance's memory, so an app restart or a request routed to another instance can invalidate the flow. Ask for a fresh approval if the code has expired, was consumed, or cannot be redeemed.
4. Store `accountId` on your linked customer record if you need to recognize the same account when contact details change. `accountId` identifies the signed-in account, while `customerId` from `POST /customers` identifies a contact record. Request new approval to read updated details. Keep approval codes and returned contact data out of request logs.

```powershell
$approvalHeaders = $headers.Clone()
$approvalHeaders['X-Customer-Approval'] = $customerApprovalCode
Invoke-RestMethod -Method Post -Uri "$baseUrl/api/v1/customers/shared-profile" `
    -Headers $approvalHeaders
```

## Full profile sharing for Ordering

Issue `ordering.profile.read` to Ordering. Send the customer to `/my-profile/share/{keyId}?full=true` with the public ID of that key. After the customer approves, call `POST /api/v1/customers/shared-full-profile` with the same `X-Api-Key` and the one-time `X-Customer-Approval` value. The code expires after five minutes.

The response contains `accountId`, `firstName`, `lastName`, `email`, `phone`, `address`, `birthdate` (YYYY-MM-DD), and `profilePhoto` with `contentType` and base64 `data`. Address, birthdate, and photo can be null. Ordering checks that the returned account ID matches the signed-in customer before storing the profile.

## Key lifecycle and administrator handoff

- **Issue.** An administrator opens **Administration → API keys → Create API key**, gives it a name the recipient and customers will recognize, chooses 30, 60, or 90 days, and selects individual permissions. Use a separate key for each subsystem and environment so access and request logs can be managed independently.
- **Deliver.** Copy the key from the one-time receipt and hand it off through a private secret-sharing channel. The receipt expires after a minute if unopened. Hole In Hub persists a digest, so an administrator must issue a replacement if the full key is lost.
- **Rotate.** Before expiry, issue a replacement, update the integration secret, and verify a permitted request succeeds. Once the integration has switched, use **Delete API key** on the old key in **API keys**. If a key leaks, delete it promptly and issue a replacement.

## Troubleshooting

| Status | What to check |
| --- | --- |
| `400 Bad Request` | Check the response for validation details. Verify required fields, query formats, booking rules, and the UUID header where required. |
| `401 Unauthorized` | Check that the correct environment received the full `X-Api-Key` value. Missing, invalid, expired, and deleted keys return `401`. |
| `403 Forbidden` | Check the route's permission. For shared profiles, this also occurs when the approval code is missing, expired, consumed, or paired with the wrong key. |
| `404 Not Found` | Check the API version and path, then verify the service or reservation ID exists in that environment. |
| `409 Conflict` | Re-read the service revision and inspect the response before submitting another edit. Some changes require staff review. |
| `429 Too Many Requests` | The API key reached its minute quota. Wait at least the number of seconds in `Retry-After`. |
| `503 Service Unavailable` with `api_key_paused` | An administrator paused this key. The request log marks the call as **Key paused**. Suspend polling for at least the number of seconds in `Retry-After`. Keep pending writes in the subsystem's queue and reuse their original idempotency identifiers when sending them after the pause. |
| `5xx` | Capture the HTTP status, timestamp, route, and correlation ID. For a failed write with an uncertain outcome, follow the idempotency procedure above. For a shared-profile request with an uncertain outcome, obtain a new approval if redemption fails. |

See [Handling busy responses](SUBSYSTEM-INTEGRATION.md#handling-busy-responses) for transient `503` and timeout retry guidance.

Use the response's `X-Correlation-ID` to help the administrator find the request under **Administration → Request logs**. Share the key name, method, path, status, and approximate time. Keep API keys, approval codes, and personal data out of support messages. Error bodies vary by failure and can be empty, text, or validation problem details. Use HTTP status for control flow and reserve body text for diagnostics.

For implementation reference, see the [API controller](../HoleInHub.Web/Controllers/ApiAccessController.cs), [permission catalog](../HoleInHub.Business/Services/IntegrationAccess.cs), and [customer approval code service](../HoleInHub.Web/Accounts/CustomerShareCode.cs).
