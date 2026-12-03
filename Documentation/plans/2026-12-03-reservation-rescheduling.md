# Reservation rescheduling implementation plan

Open the [design preview](../previews/reservation-rescheduling.html) to review the timeline, the staff drawer, and the customer’s schedule-change statuses. The screenshots in the request guide the existing placement and the appearance of the bay tiles.

## 1. Open the existing booking wizard in reschedule mode

- [x] In `ReservationsController.cs`, redirect the existing GET `Change` link to `/Reservations/Create?rescheduleId=…` and preserve the authorized guest or status-link context. Resolve access again on Create, availability, and submit through `AccessibleAsync`. Use the existing no-store and no-referrer behavior. Load date, time, duration, bays, service, attendee breakdown and saved contact details from the authorized reservation. Keep customer details out of the URL.
- [x] In `Create.cshtml`, `_BookingContactFields.cshtml` and `reservation.js`, start on **Date & time**, with an obvious **Back to reservation** link. Use **Select bays → Contact details → Review**. Keep the saved service, party and contact details visible as booking context. Replace Notes with an empty **Reason for rescheduling (optional)**, limited to 500 characters. The review step shows original and proposed date, time and bays and submits **Request schedule change**. Keep new-booking draft, quote, checkout and account verification logic out of this mode.
- [x] Bind the reschedule form to `ScheduleChangeForm` and post to the existing antiforgery-protected `Change` action. Reload the shared Create view with the submitted values and correct step after validation errors. Preserve native input and submit support. The same mode may display legacy eligible class requests, using their existing date/time proposal and staff handling with the bay step omitted. Leave Junior Golf and whole-shop eligibility under their existing rules.

## 2. Carry the requested bays through staff approval

- [x] In Business `ScheduleChanges.cs`, load availability using the reservation’s saved service and service entry. For rescheduling, exclude only the authorized reservation from the interval query in `ReservationPersistence.cs` and from coach conflict checks. Keep all other bookings, class allocations and blocks in the check. Preselect eligible existing bays and surface unavailable selections for correction when date or time changes.
- [x] Validate the exact existing bay count, distinct IDs and active service-eligible bays. A changed bay at the same time counts as a reschedule. Reject an identical interval and bay set. Show availability as provisional and keep the original allocation until approval. Keep the selected bay order deterministic for saved participant assignments. Preserve the mapping for retained bays and validate any replacements against party capacity.
- [x] Add selected bay IDs to `RequestScheduleChange` and include them in the idempotent command payload. Preserve compatibility with retries of previously submitted commands. Store the requested IDs and names in the existing `ScheduleChangeRecord.ResourceIds` and `ResourceNames` fields while Pending. Keep `OriginalResourceIds` as the source allocation. Update Data `ScheduleChanges.cs` so it preserves requested bays when supplied and uses the existing bay values for legacy requests. Review the existing MongoDB validator before reusing these fields.
- [x] Staff can accept the requested bays or pick eligible replacements. Continue using the existing revision checks and guarded atomic approval for the resource/date sets, capacity and coach conflicts. Decline, validation failure and abandoned requests preserve the original booking.

## 3. Improve customer details and the staff drawer

- [x] Give Schedule change a dedicated heading and prominent, text-labeled status in `Views/Reservations/Details.cshtml`. Use amber for Pending, green for Approved and red for Declined. Show proposed date, time and bays with the reason and pending hold message. Keep the reservation’s own status visible independently.
- [x] Bring the existing Coaching section into the customer’s booking facts so the coaching service, assigned name and confirmation state are easy to find together. Use the existing `CoachName` and `CoachConfirmed` properties in customer details, reschedule review and the staff drawer. Show **Coach to be assigned** when the saved assignment is empty and **Awaiting confirmation** when the assignment is awaiting confirmation. Show the coach as the current assignment until staff approves and the saved assignment is refreshed.
- [x] In `_ReviewScheduleChange.cshtml` and `staff-tiles.css`, remove the divider above the drawer section and the fact-row rules within it. Put current and requested details above the bay selector. Reuse the labeled, keyboard-focusable `staff-create-bays` tiles from `Views/ServiceManagement/Edit.cshtml`. Use the requested bays as the initial selection. Group **Approve change** and **Decline change** with an 8 px gap and retain the existing approval confirmation and required decline reason.

## 4. Mark pending reschedules on the staff timeline

- [x] Map a pending schedule-change flag in Business `StaffSchedule.cs` and render it through `_StaffBookingLink.cshtml` as a separate attribute from `data-status`. Add a green confirmed bar with a narrow amber edge and a **Change requested** label. Keep the existing swap-arrows icon and accessible name on narrow bars. Clicking opens the existing review drawer.
- [x] Keep the marker on the original bay and time until the request is decided. Render the approved booking on its committed schedule and clear the marker when declined. Preserve the same reservation ID on each bay of a multi-bay booking and retain the existing group, search, drawer and drag behavior. Leave whole-shop coverage on its separate layer.

## Focused verification

| Check | Evidence to capture |
| --- | --- |
| Customer flow and access | Extend `ScheduleChangeAccessTests.cs` to cover the Create redirect and prefill, allowed and denied access, and posting selected bays and reason through the schedule-change action. Check that regular Create still opens on Experience. |
| Capacity and concurrent approval | Extend `ScheduleChangeTests.cs` for a same-time bay change and a competing booking. Verify that a pending or failed proposal leaves the original allocation in place, that a valid approval changes it atomically, and that the request retry remains idempotent. Reuse the existing decline and simultaneous approval coverage. |
| Browser behavior | One round trip on the wizard and staff drawer. Check availability prefill, a bay switch, coach text, compact timeline marker, Enter/Space interaction and visible focus on bay tiles. Inspect desktop and narrow layouts. Existing JS coverage in `tests/staff-schedule.test.cjs` and `tests/HoleInHub.Tests.Web/Smoke/reservation.test.cjs` can cover any changed interaction code. |

Run the repository build, unit/smoke suite, local replica-set integration suite and Tailwind build before closing implementation. Add regression tests for the new access and allocation paths. Use the browser check for the visual changes.

## Implementation notes

- Create renders a reschedule partial using the shared calendar and tab styles. The reschedule mode checks availability for the selected interval. The new-booking day overview remains on its existing path.
- The staff drawer opens with the requested bays selected. A one-bay booking uses radio tiles. When approval replaces several bays, retained bays keep their guest breakdown and replacements are applied in a stable order.
- Coach details for group reservations use the class assignment. Individual coaching reservations use the reservation's saved coach and confirmation status.
