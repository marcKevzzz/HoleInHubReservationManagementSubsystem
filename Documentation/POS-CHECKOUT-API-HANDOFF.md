# POS checkout pilot handoff

Hi POS team,

We verified that our key can read rates on the live POS. We’d like to run a joint checkout test using one synthetic two-bay Regular reservation. Reservation displays its own booking price. Your cashier opens and calculates the bill in POS using POS rates and any extras or discounts. The integration uses the Reservation API’s `id` to link the booking, billing lookup, and settlement callback.

## Test setup

- Please share the sandbox HTTPS API base URL and a POS contact for the walkthrough. If a sandbox is unavailable, please identify an approved test record and a no-charge payment method that can exercise partial and full settlement.
- Please confirm the POS key has `billings:read` in that environment. We’ll provide a separate Reservation credential for reservation reads and the final settlement callback through our private channel.
- Before the walkthrough, please confirm that a failed callback can be replayed with the original event ID, bill reference, and timestamp. Let us know who handles reconciliation if a bill changes after POS confirms final settlement.

## POS implementation

1. Let the cashier enter the visible Reservation reference, for example `HIH-EXAMPLE`. Call `GET /api/v1/reservations/{id}` with that reference or with an API ID already selected in POS. Send the Reservation-issued key as `X-Api-Key`. The lookup requires `reservations.read`.
2. Use the response's exact `id` as the bill's `externalId` and for bay lookups and the settlement callback. Display the returned `reference` to the cashier. Start billing only for `Checked-In` or `Awaiting settlement` bookings, and calculate the bill using POS rules. Link every split bill to the same `externalId`.
3. When every linked bill is paid, send `PUT /api/v1/reservations/{id}/final-settlement` with the Reservation-issued key granted `settlements.write`. Send `status: "fully_settled"`, `eventId`, `billReference`, and the original UTC `verifiedAt`. Treat HTTP `200` as acknowledgement. To replay a failed delivery, use the same ID, event, bill reference, and timestamp.

## Joint walkthrough

| Step | Expected result |
| --- | --- |
| Create a two-bay Regular booking and check in. The cashier opens it using the visible Reservation reference. | Reservation displays its own booking price. POS uses the returned API ID to find the assigned bays and calculates its test bill independently. |
| End the session in Reservation and leave part of the test balance open in POS. | Both bays become bookable. **Check POS** shows an open balance. Complete checkout stays unavailable. |
| Settle every test bill in POS. | POS sends `PUT /api/v1/reservations/{id}/final-settlement` with `fully_settled`. Reservation acknowledges the callback with HTTP `200`. |
| Complete checkout in Reservation, then replay the same callback. | Reservation completes the visit once, preserves the departure time, and returns HTTP `200` for the replay. |

The [checkout and callback contract](specs/pos-settlement-checkout.md) has the lookup and callback fields. Please send the test-environment details and a time that works for your team.

## Reservation deposits

The booking lookup `GET /api/v1/reservations/{id}` includes a `billing` object for the cashier. All amounts are in PHP. `reservationTotal` is the saved Reservation price, or null for a booking without a saved price. `depositRequired` is the saved deposit amount, or zero when none is required. `depositCollected` comes from a verified POS payment or an authorized staff receipt. `depositRefunded` comes from a verified POS refund or a completed refund recorded by a manager or admin. `depositStatus` can report `RefundPending` for cancelled paid bookings, `Refunded` after a completed return, or `DepositRetained` for paid no-shows. Preview deposits report `Unverified` and zero collected.

For final billing, calculate the bill with POS rates and apply only the available deposit credit from the POS ledger. The Reservation price and deposit fields provide context for the cashier.

Use the Reservation-issued key with `deposits.write`. Look up the customer's `HIH-…` reference through `GET /api/v1/reservations/{reference}/deposit`. The response contains `id`, `reference`, `amount`, `currency`, and `deadline`. A 404 means there is no active deposit hold to collect. Use the exact amount in PHP. Use the returned `id` to link the POS credit to final billing.

Report verified collection through `PUT /api/v1/reservations/{reference}/deposit` with `status: "held"`, `amount`, `currency: "PHP"`, `paymentReference`, `eventId`, and `verifiedAt` in UTC. Verification confirms an eligible reservation automatically and returns `confirmed`. Late or conflicting payments that are accepted as evidence return `requires_reconciliation`. Replay with the original evidence after a delivery failure. A replay of evidence originally accepted for staff review can still return `pending_review`. The existing `paid` callback remains supported.

For a POS-originated full refund on an expired, cancelled, or rejected booking, POS can report `status: "refunded"`, the original amount and payment reference, and a new refund event ID and timestamp. Reservation acknowledges this as `refunded`. A new refund for a no-show is rejected. A previously recorded refund can still be replayed.

Reservation rollout uses `ReservationPolicy__ReservationDepositsEnabled`, which defaults to false. Apply the reservation deposit migration and verify the joint flow in an isolated environment before enabling the flag. The customer gives staff their reservation reference and follows the venue's POS payment instructions.

### Deposits collected before POS checkout

For the pilot, a venue manager or admin uses **Record a deposit receipt** on the staff booking page after verifying the original receipt. Reservation saves the exact receipt and confirms an eligible hold, then sends `POST /deposits` using the POS-issued key with `orders:write`. It sends the Reservation API's `id` as `externalId`, `source: "reservation"`, the customer name and phone, the exact PHP amount, the actual payment method, and the original payment reference. If acknowledgement fails, **Retry POS delivery** resends the saved payload. The cashier applies the credit shown in POS. The isolated payment preview creates no POS credit.

Apply `037_StaffDepositReceipts` through the Migrator before deploying this build. The pilot uses `ReservationPolicy__StaffDepositReceiptsEnabled` alongside `ReservationPolicy__ReservationDepositsEnabled`. Configure `PosCheckout__BaseUrl` and `PosCheckout__ApiKey` privately. With no POS sandbox available, keep real delivery disabled until the POS team approves an isolated test or a no-charge walkthrough. Confirm Regular, VIP, and other enabled services, a replay after a lost acknowledgement, and the credit on the final POS bill.

### Cancellations and refunds

Ordinary customers can cancel online at least one hour before the session. Staff decide whole-shop cancellation requests. A manager or admin can accept a late request before the session starts. A cancelled reservation with a verified deposit shows **Refund pending**. An authorized manager or admin returns the full amount through the venue’s payment channel and records the completed refund in Reservation. Reservation updates the original deposit entry to **Deposit refunded** without a POS callback. No-show bookings retain the deposit. A simulated payment creates no refund obligation.

The cancellation is committed with its outbound event. Reservation releases the bays immediately and sends the event independently. The supplied guide does not define a cancellation receiver. Agree with the POS team on the HTTPS POST path and key scope before setting `PosCheckout__CancellationPath` relative to `PosCheckout__BaseUrl`. The payload contains `externalId` (the exact API `id`), `reference`, `eventId`, `cancelledAt` (UTC), `status: "cancelled"`, and `source: "reservation"`. The same `eventId` is also sent as `Idempotency-Key`. HTTP 200, 201, or 204 acknowledges delivery. Pending events retry with the same payload and event ID. The POS should treat that ID idempotently and prevent credit from being applied to a cancelled booking, even if an earlier in-flight deposit arrives after the cancellation. A cancellation event does not tell POS to issue a refund.

Apply `038_CancellationRefunds` through the Migrator before deploying. Leave the POS path unset until a joint test verifies duplicate delivery and that cancelled reservations and their unused credits are handled correctly.
