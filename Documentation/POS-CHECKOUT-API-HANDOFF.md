# POS checkout API handoff

Hi POS team,

We’re connecting the Reservation staff checkout screen to your POS. When a party leaves, staff record departure and release the bays. They then use **Check POS** to verify that every bill linked to the reservation is settled before completing the visit in Reservation. POS continues to handle payments, receipts, voids, and refunds.

Please reply with the sandbox connection details, the API contract, and the test records below. If your API already exists and uses different fields or behavior, send the actual contract and sample responses so we can map them.

## 1. Sandbox connection

- Send the **full HTTPS lookup URL template**, including the HTTP method and where the public reservation ID goes. The current Reservation client is set up for a read-only `GET`, for example `https://pos-sandbox.example.test/api/v1/reservations/{reservationId}/checkout`.
- Confirm the **authentication method and read permission**. The current client sends a dedicated key in the `X-Api-Key` header. Share the sandbox credential through our agreed private channel. In your reply, include only the header name, credential scope, and expiry or rotation instructions.
- Include any sandbox network requirements, such as an IP allowlist or VPN. Let us know the typical response time and any rate limit. The current client times out after five seconds. Please include a POS contact for the joint test.
- If the endpoint also closes a bill or collects payment, describe those side effects and how a caller can safely retry after a timeout. Our current lookup assumes the call only reads status.

## 2. Reservation ID and response

Tell us how the POS receives and stores the **public Reservation ID** (`reservationId`, called `reservation_id` in parts of our API), and how every bill in a split checkout stays linked to it. Our lookup sends that exact public ID.

Please send an OpenAPI spec, Postman collection, or a request and real sandbox response for each outcome. The current client expects the following mapping.

| POS result | Expected response |
| --- | --- |
| Visit exists and payment has yet to start | HTTP `200`, exact `reservationId`, `status: "unpaid"` |
| Some payment received or a split bill is still open | HTTP `200`, exact `reservationId`, `status: "partially_settled"` |
| Entire visit settled across all linked bills | HTTP `200`, exact `reservationId`, `status: "fully_settled"`, plus the final evidence below |
| No matching POS record | HTTP `404` |
| Auth failure, rate limit, or service failure | Send the status codes your API uses and any retry guidance |

Example final response with synthetic values

```json
{
  "reservationId": "RES-EXAMPLE-001",
  "status": "fully_settled",
  "billReference": "POS-CHECKOUT-1842",
  "eventId": "POS-SETTLEMENT-6210",
  "verifiedAt": "2026-11-30T09:12:00Z"
}
```

For split bills, we need one reference and one event ID for the **entire reservation settlement**. Keep the bill reference, event ID, and original verification timestamp stable on repeated lookups. The current client accepts up to 100 characters each for the reference and event ID. Use ISO 8601 with an explicit offset for the verification timestamp, preferably UTC (`Z`). Reservation only needs the fields shown here.

## 3. What makes a settlement final?

- Confirm exactly when POS returns `fully_settled`. It should cover the entire balance across all linked bills, including any balance left after a deposit. Explain how POS treats open tabs, voids, and refunds when calculating that result.
- Can POS withdraw a final confirmation after returning it, before our staff complete checkout? Reservation keeps the first valid final confirmation and uses it for staff checkout. If POS can revoke it or add another bill during that window, tell us whether POS offers an idempotent finalization operation and how to recover after a timeout.
- For a void, refund, or correction after checkout, tell us which POS reference staff should use, where they can see what changed, and who handles reconciliation.

## 4. Sandbox records for a joint test

Please provide linked sandbox reservation IDs or a way to create or reset them. One reservation that can progress through the first three states is sufficient.

| Case | What we’ll verify together |
| --- | --- |
| Unpaid → partial → fully settled | Staff record departure on a two-bay visit. Both bays become bookable. The visit stays in the queue through partial payment and becomes ready only after full settlement. Staff complete checkout once, with the original departure time preserved. |
| Split payment or a deposit with a remaining balance | Checkout stays pending while any linked balance is open. Repeated final lookups return the same evidence once all bills close. |
| Unknown reservation ID | Reservation shows that POS has no matching record and leaves checkout pending. |
| Timeout or temporary service failure | A failed lookup leaves checkout pending. A later successful retry works without duplicate settlement or payment. |
| Void or refund example | Both teams confirm the expected lookup result and who handles reconciliation if a final confirmation was already issued. |

Please send the **sandbox URL and auth instructions**, **API spec or sample payloads**, **finality and reversal rules**, and **test IDs plus a POS contact**. We’ll use those to configure the sandbox and run the joint checkout test before enabling this at the venue.
