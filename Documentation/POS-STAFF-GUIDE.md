# Hole In Hub POS guide for reservation payments and checkout

For the POS lead, cashiers, and venue supervisors. Use this guide to agree on the handoff between POS and Hole In Hub Reservation, then walk through it together before using it with guests.

POS collects payments through its existing PayMongo setup, issues receipts, and keeps the bill and deposit credit. Hole In Hub Reservation manages the booking, the bays, and the guest’s attendance. Both teams use the same `HIH-…` booking reference when discussing a visit.

## What the POS team needs to arrange

1. **Open the correct reservation.** Let the cashier find the booking from the guest’s `HIH-…` reference and see that same reference while billing. Ask your POS developer to keep every bill and deposit tied to the same booking, including bills split between guests or bays.
2. **Make the current balance available.** Reservation staff need to be able to check whether a linked bill exists and whether every part of it has been paid. Include extras, discounts, and any usable deposit credit in POS’s calculation.
3. **Set up two automatic confirmations.** Ask your POS developer to send a deposit confirmation when POS verifies the advance payment, and a final payment confirmation when every bill for the visit is settled. If delivery fails, the POS team should be able to resend the original confirmation for the same transaction.
4. **Name a person to resolve exceptions.** Share who can check a payment, resend a confirmation, or help match a payment to the correct booking. Agree with the venue supervisor on who handles refunds and what to do if a bill is reopened after POS confirms final payment.
5. **Arrange a joint walkthrough.** Choose a test environment or an approved no-charge test setup, a POS cashier and developer, and a Reservation supervisor. Reservation will prepare the test bookings and enable the agreed workflow in the test environment. Share any access details privately. Give your developer the [technical handoff](POS-CHECKOUT-API-HANDOFF.md).

## When a guest needs to pay a deposit

1. **Find the amount.** Ask the guest for their `HIH-…` reference. Look up the booking’s current deposit amount and payment deadline. If there is no active deposit to collect, ask Reservation staff to check the booking before taking payment.
2. **Collect through POS.** Use the existing PayMongo payment flow for the exact deposit amount in pesos. Tell the guest how to pay and which receipt or payment reference to keep.
3. **Verify and confirm.** Once POS verifies the payment succeeded, save it as a deposit on that booking and send the payment confirmation to Reservation. A guest’s screenshot or a payment page showing a pending transaction should prompt a check in POS. Wait for verified payment before confirming it.
4. **Check the booking outcome.** Reservation confirms an eligible booking with a current hold. If the payment is recorded but the hold has expired or the booking needs review, bring the original payment reference to the venue supervisor. Keep the payment linked to the booking while the teams resolve it, and ask the guest to wait for the booking confirmation before making plans.
5. **Use the credit on the visit.** Apply the available deposit credit shown in POS to the final bill once. For example, a ₱1,500 bill with a ₱500 deposit credit leaves ₱1,000 to collect. Treat the figures shown in Reservation as booking information. Use the POS bill and its recorded credit when collecting the remaining balance.

If a venue manager verifies a deposit that was paid outside POS, use the agreed staff receipt workflow when it is enabled. The manager records the original receipt in Reservation and checks that the credit reaches POS. If delivery is pending, the manager uses **Retry POS delivery** on the same receipt. The cashier checks that the credit appears once before applying it. Demo deposits carry no payment credit.

## When the guest finishes the visit

1. **Open or find the visit bill.** Use the guest’s booking reference for a visit that is **Checked-In** or **Awaiting settlement**. Confirm the booking and bays, then keep every split bill under that same booking.
2. **Record departure.** When the guest has left all booked bays, Reservation staff select **End session**. In the agreed checkout workflow, the bays become available and the visit moves to **Awaiting settlement**. This can happen while payment is still open.
3. **Settle the entire bill.** Apply the available deposit credit, collect the remainder, and issue the POS receipt. For split bills, wait until all parts are paid before POS sends final confirmation. If the guest pays before leaving, POS can send confirmation then. Reservation staff still record departure when the bays are clear.
4. **Complete the visit.** Once Reservation has both departure and the POS confirmation, staff open or refresh the booking and select **Complete checkout**. The status becomes **Completed** and the original departure time is kept.

### If checkout is stuck

In Reservation, open **Review queue → Awaiting settlement**, find the booking, and select **Check POS**.

| What staff see | What to do |
| --- | --- |
| **Balance still open** | The cashier checks every linked bill, including split bills, and settles the outstanding amount. |
| **POS reports all bills paid** and confirmation is pending | The POS lead checks the original confirmation and has it resent if needed. Reservation staff refresh the booking after delivery. Keep the existing payment and receipt. |
| **Reservation missing in POS** | Check the booking reference on the bills. Ask the POS lead to correct any missing or mismatched booking link. |
| **POS check unavailable**, **POS settlement is disabled**, or **POS confirmation could not be verified** | Give the supervisor the booking reference, bill reference if available, approximate time, and exact message. Leave the visit in the review queue while the teams investigate. |

## Cancellations and refunds

If a cancelled booking has a verified deposit, Reservation shows **Refund pending**. Follow the venue’s agreed process to return the full deposit through the payment channel and record the completed refund against the original payment. A supervisor should check the original payment reference before anyone issues a refund, and the cashier should keep the credit from being applied to another sale. A paid no-show retains the deposit under the venue policy. Agree how POS staff will find out about cancellations before relying on automatic notices.

## Joint test before using the workflow with guests

| Run this test together | Check that both sides agree |
| --- | --- |
| Open a two-bay test booking using its `HIH-…` reference. | The cashier sees the right booking and bays. Split bills stay tied to the same booking. |
| Record departure with one part of a split bill still unpaid. | Both bays are released and checkout stays pending. **Check POS** shows an open balance. |
| Pay the remaining bill, complete checkout, and resend the original confirmation. | Reservation records one completed checkout and keeps the original departure time. POS records one payment per test transaction. |
| Pay a deposit for a test booking with an active hold. | POS records one payment and one credit. Reservation confirms the eligible booking. The final bill uses the credit once. |
| Simulate a verified payment reported after a hold expires. | The supervisor can trace the original payment and handle it without promising a confirmed booking. |
| Rehearse a cancelled paid booking and its refund. | The teams identify who issues and records the refund, and can trace it back to the original payment. |

Share the test contact, the proposed walkthrough time, and the results with the Reservation lead. For any failed step, include the booking reference, the exact status or message, and which team will follow up. Begin using the workflow with guests once both leads have reviewed the results and agreed on how to handle exceptions.
