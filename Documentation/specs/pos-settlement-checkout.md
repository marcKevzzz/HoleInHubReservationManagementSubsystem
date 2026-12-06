# POS settlement and reservation checkout

## Rollout and ownership

By default staff check-out records departure, releases bays and completes attendance in one transaction. The reservation-side split is implemented behind ReservationPolicy__RequirePosSettlement, which defaults to false. Apply migration 023 through the Migrator before enabling the switch in an isolated acceptance environment. Whole-shop deposit verification is a separate booking-approval concern. The proposed workflow separates physical departure from financial completion. The venue must approve releasing the bays on departure while a balance is outstanding.

| Action | Reservation outcome | Bay availability | Financial evidence |
| --- | --- | --- | --- |
| Staff check in guest | Checked-In | Occupied | Existing deposit rules apply |
| Staff confirm the guest has vacated all booked bays | Awaiting settlement, actual departure recorded | Released at departure | May still be unpaid or unknown |
| POS verifies the entire reservation balance is settled | Eligible for staff checkout once departure is recorded | Released | Persist authoritative POS bill reference, status and confirmation time |
| Authorized staff complete checkout | Completed, completion time and actor recorded | Released | Settlement covers all linked bills |

A settlement arriving before departure may be recorded. It must never release a bay or complete the visit. A deposit, receipt upload, partial payment or browser-supplied payment claim cannot satisfy the final settlement rule. For split bills POS determines when the entire reservation balance is settled. POS owns amounts, collection, discounts, refunds and financial receipts. The reservation confirmation identifies the booking.

## Reservation-side implementation design

Use the opaque `id` from the Reservation read API as the POS `externalId`. Resolve it to the saved reservation reference when storing settlement evidence, and continue accepting reference-based settlement callbacks. Store departure, final checkout time and trusted settlement evidence independently. A POS outage leaves the visit awaiting settlement and offers staff a retry of the status lookup. A repeated callback with the same evidence is acknowledged without updating the record.

Reuse the attendance transaction, revision checks, command IDs and history for staff actions. The checkout decision must evaluate authoritative settlement and attendance state in the transaction. Authenticate POS independently of staff sessions. Agree on message identity, ordering and reversal handling before allowing a POS update to replace newer evidence. Keep secrets out of source control and audit records.

Staff booking details should show actual departure, settlement status, POS bill reference and checkout availability. Attendance and usage reports use actual departure for time on site. Financial completion reports use checkout completion time. All bays in a multi-bay booking release together on departure. Historical completed records retain their original meaning without inventing payment evidence.

Inventory and Online Ordering require no direct Reservation changes for this rule. POS is responsible for including any relevant sales in its final settlement decision.

With the switch enabled, End session records CheckedOutUtc and the Awaiting settlement state. Complete checkout requires FinalSettlement with the same reservation ID, a bill reference and a valid verification timestamp. It records CheckoutCompletedUtc separately and preserves departure. No public or staff endpoint accepts settlement claims. The POS writer is available for acceptance testing. Keep the switch off for operational use until the POS sandbox and reconciliation workflow pass acceptance. Turning the switch off does not implicitly complete visits already awaiting settlement.

## POS reservation and Bay Board reads

POS reads `GET /api/v1/reservations?date=YYYY-MM-DD&page=N` using a Manila calendar date and follows all pages. For Confirmed and Checked-In visits, it resolves the `bayIds` in `GET /api/v1/reservations/{id}/bays` against `GET /api/v1/bays` and matches the directory names exactly to its Bay Board. The bay-assignment response includes the assigned coach ID and name for coaching bookings when available. For cashier-started billing, `GET /api/v1/reservations/{id}` accepts the visible booking reference or API ID. Store the returned `id` as `externalId` for Checked-In or Awaiting settlement visits.

## POS confirmation API

Send `PUT /api/v1/reservations/{id}/final-settlement` with a dedicated `X-Api-Key` granted `settlements.write`. Use the exact `id` returned by the Reservation read API and stored as the POS `externalId`. Send JSON with `eventId`, `billReference`, `verifiedAt` (UTC ISO 8601), and `status` set to `fully_settled`. POS sends this only after confirming that all bills linked to the visit are fully settled.

A 200 response acknowledges the evidence. A retry with the same event ID, bill reference and verification timestamp succeeds for the same reservation, including after checkout. A 409 indicates incompatible evidence or attendance state, a 404 indicates an unknown reservation, and a 503 indicates a disabled pilot. The API accepts new evidence while checked in or awaiting settlement. Reservation retains the first accepted confirmation. Disputes, reversals and corrections go through POS reconciliation. Staff open or refresh booking details to complete checkout once departure and settlement are recorded.

## Staff lookup through the POS checkout API

Open **Review queue → Awaiting settlement** to find departed visits. On booking details, **Check POS** follows up through a server-to-server `GET /reservation-billings/{externalId}`. Configure `PosCheckout__BaseUrl` with the full HTTPS API base URL, including its path prefix, and supply the separate POS-issued credential as `PosCheckout__ApiKey` through the hosting secret settings or Web Development user secrets (`PosCheckout:ApiKey`). Reservation sends it as `X-Api-Key`.

The lookup checks the exact `externalId` and the boolean `allPaid`. An open balance stays pending. An all-paid lookup without a recorded callback tells staff that confirmation is pending. Staff can refresh after the callback arrives or ask a supervisor to reconcile the visit and replay the original POS event. A 404 identifies missing billing. Reservation allows 30 seconds per request and retries once on a network failure, timeout, 408, or 5xx.

Confirm the POS URL, credential environment, callback replay, and finality rules with the POS team in the sandbox. If POS can withdraw its confirmation before staff checkout, agree on a finalization procedure before rollout. Reconcile outstanding visits before turning off the settlement feature because the switch disables new evidence collection.
