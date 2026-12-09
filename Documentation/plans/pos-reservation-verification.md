# Reservation verification plan for POS checkout and deposits

Prove the Reservation flow locally before asking the POS team to investigate, change its software, or run a joint test. Use the cashier-led billing route in sections 2, 5, and 7 of the POS guide and the whole-shop deposit flow in section 6. The cashier opens bills in POS, POS owns collection, and Reservation records attendance and verified payment evidence.

## 1. Confirm the contract in Reservation

| Exchange | Reservation behavior to verify |
| --- | --- |
| Find a booking and its bays | The lookup accepts the guest-facing `HIH-…` reference and returns the public `id`. The assigned-bay lookup uses that `id`. Every POS bill for the visit must use that same ID as its `externalId`. |
| Check the bill | **Check POS** asks for the billing record by `externalId`. It uses `allPaid` across the linked bills. An all-paid response without a recorded callback displays confirmation pending. |
| Receive final confirmation | The callback uses the public `id`, a dedicated key with `settlements.write`, and the original event ID, bill reference, and UTC verification time. Exact replays return success. Staff finish checkout after departure and verified payment are both recorded. |
| Receive a deposit or refund | The callback uses the visible reservation reference and a key with `deposits.write`. The guide's `held` and `refunded` samples can omit `currency`. The saved deposit sets the amount in PHP. Test the exact guide payload as well as the documented Reservation replies. |
| Send a staff-recorded deposit | When opted into the staff receipt workflow, Reservation can send a verified receipt to the POS deposit endpoint with the same booking ID and original payment reference. Exercise this path only if the pilot includes payments collected outside POS. |

[Reservation checkout specification](../specs/pos-settlement-checkout.md) · [Technical handoff](../POS-CHECKOUT-API-HANDOFF.md)

## 2. Verify locally with synthetic bookings

1. **Run the checks that need no database.** Build the solution and assets, run the unit and web smoke suites, and check the existing `PosCheckoutClientTests` cases for open, fully paid, missing, and mismatched billing responses, timeouts, and staff receipt delivery.
2. **Prepare an isolated MongoDB replica set.** Confirm it has a writable primary. Set the Migrator and Web connection explicitly to the local test database, apply migrations through the Migrator, and verify `/health/ready` before a manual walkthrough. Check `023_SettlementCheckout`, `035_PosDeposits`, and `036_ReservationDeposits` for the core pilot. Check `037_StaffDepositReceipts` if testing staff receipts and `038_CancellationRefunds` if testing the cancellation workflow. Enable checkout and deposit settings in the isolated run. Use synthetic credentials and payment references. [Developer onboarding](../ONBOARDING.md#configuration-scope-and-secrets)
3. **Exercise checkout end to end.** Run `PosSettlementApiTests` and `AttendanceTests` with the local replica set. Use a checked-in, two-bay booking and simulate an open split bill. **End session** must release both bays and leave checkout pending. Simulate all bills paid with its confirmation missing, then deliver the guide's final-settlement message. Check the successful response and request log, complete checkout, then replay the original message and verify one completion and the original departure time. Check that a key without settlement access, a partial-payment message, and a conflicting replay are rejected.
4. **Exercise deposits separately.** Use a whole-shop booking with an active hold. Verify the amount due, report `held` using the POS sample format, and verify confirmation plus one deposit record after replay. Submit a wrong amount and test a verified payment reported after the deadline. Check that the latter is recorded for reconciliation without confirming the booking. For a cancelled paid booking, confirm that a full `refunded` report records the refund against the original payment. Verify deposit evidence alone leaves final settlement empty.
5. **Record evidence and fix any Reservation defect first.** Save the expected and observed outcome for each case, including the response status and sanitized request reference. If a local case fails, trace it to configuration, data, or code. Make the smallest verified correction, add coverage for any code regression, and rerun the affected checks.

Run these focused tests when the replica set is ready.

```powershell
dotnet test tests/HoleInHub.Tests.Web --filter "FullyQualifiedName~PosCheckoutClientTests|FullyQualifiedName~PosSettlementApiTests"
dotnet test tests/HoleInHub.Tests.Integration --filter "FullyQualifiedName~AttendanceTests"
```

## 3. Review the Reservation deployment before a joint test

After the local checkout and deposit scenarios pass, verify the target deployment's release version, migration records, and feature settings. Confirm Reservation can use its configured POS billing URL and that the Reservation-issued POS key has the intended booking, bay, deposit, and settlement permissions in the same environment. Record only setting names, permission names, and status. Use **Administration → Request logs** to look for an existing affected settlement callback and identify whether it was delivered, rejected, or accepted. Keep pilot changes in an isolated environment until rollout is agreed.

Once Reservation is ready, use a no-charge joint walkthrough to prove the cross-system booking link, the fully paid callback, and a PayMongo test deposit applied once to the correct bill. Ask POS for a delivery trace only if the failure remains on the exchange between the systems. Agreement on automatic bill creation, customer detail prefilling, and cancellation notification delivery can follow the core pilot as separate decisions.

[Request log guide](../API-KEYS.md#troubleshooting)

## Verification results on December 8 2026

| Check | Result |
| --- | --- |
| Solution and frontend builds | Passed. The solution built from cached packages. NuGet vulnerability data was unreachable. |
| Unit and web smoke tests | All 209 web smoke tests passed. The unit run passed 296 of 300. Four Migrator CLI cases timed out in that run, then all five cases in the CLI test class passed on a focused retry. |
| POS client tests with simulated responses | All 18 passed, including split-bill status handling, retries, and staff receipt delivery. |
| Settlement queue and attendance JavaScript tests | All 3 passed. |
| Reservation callback and attendance tests with MongoDB | Pending. Docker and a reachable local MongoDB replica set were unavailable. |

## Verification results on December 9 2026

| Check | Result |
| --- | --- |
| Isolated database and migration readiness | The existing loopback-only MongoDB 8.0.38 replica set reported a writable primary. A fresh test database applied all 41 migrations. The rerun applied zero. The isolated Reservation app returned HTTP 200 from `/health/ready`. |
| Attendance and settlement workflow | All 27 attendance tests passed. They cover release of both bays, checkout remaining pending until settlement is recorded, and preserving departure on replay. |
| Deposit and settlement HTTP callbacks | Both cases passed against separate fresh test databases, then passed again after adding coverage for the POS guide’s exact `held` deposit payload and the settlement request log’s correlation ID. They also cover access permissions, replay, late deposit reconciliation, and refunds. |
| Published reservation schema parity | The broad run found a property order mismatch between both published JSON files and the migrated validator. The order now matches the applied migrations, and the focused parity test passed. |
| Full MongoDB integration suite | The initial run passed 308, failed 15, and skipped one. The schema parity check passed after the documentation correction. The broad run inherited pilot flags, and all three targeted demo checkout cases passed after restoring their normal policy. Other failures included booking and class assertions, MongoDB timeouts, and the unavailable local SMTP service. |
| Deployed Reservation site | Public `/health/ready` returned HTTP 200. The request logs returned an admin sign-in redirect. The deployment’s POS settings and delivery for the affected checkout still need authenticated verification. |
| Deployed API access with the newer Reservation-issued POS key export | Services read returned HTTP 200. A synthetic deposit reference reached the authorized deposit lookup and returned its expected no-payable-deposit response. The key installed in POS and its live settlement permission still need confirmation. |

Use the deployed request log’s status and correlation ID for an affected checkout before deciding whether the next action belongs to Reservation hosting or POS delivery.
