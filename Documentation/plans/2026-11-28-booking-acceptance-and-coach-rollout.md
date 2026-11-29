# Booking contention acceptance and Philippine coach rollout

1. Extend the MongoDB booking-process tests to drive the expiry worker at the saved deadline, book a released bay, attempt late approval, and reconcile customer ownership, the overdue queue, occupied resources and notification recipients. Exercise a partially overlapping multi-bay claim. Run existing whole-shop exclusion and concurrency cases alongside it.
2. Run the browser guest/staff workflow and the concurrent report benchmark against the isolated fixture. Record the workload, timings and any point where the journey stops.
3. Rehearse coaching with the existing staff/customer browser scenario for a working day, a day off and reassignment. For venue activation, reconcile future Pending/Confirmed Philippine Coaching reservations with the approved roster, resolve unassigned commitments through staff assignment and verify both calendar slots before enabling scheduling.
4. Build the solution and CSS and run the smoke/unit and local replica-set integration suites. Record actual results. Venue roster, hours, time off and deployment target must come from the operator.

## Local acceptance evidence, 28 November 2026

The multi-bay regression passed on the local MongoDB replica set. At the deadline the worker released both bays. A replacement took one bay, late approval failed, the second bay stayed available, the original remained in the overdue queue, and exactly one overdue notice per recipient was queued across two worker passes. A separate HTTP regression verified the customer receipt explains the released hold.

With the documented 363-reservation local workload, five warm requests per endpoint yielded median solo/concurrent durations of 159/148 ms for the report, 152/142 ms for the workbook and 29/33 ms for the status list. One guest confirmation took 693 ms while the three request streams ran. Other verification was running on the same workstation.

The operator confirmed there is no current approved roster. Keep live activation pending. In Staff → Coaches, enter each coach's own weekly shifts and date exceptions as they become known. In service management, confirm eligibility. Review each future Pending or Confirmed Philippine Coaching booking, assign the available eligible coach in booking details, then compare the customer calendar with a known working slot and a known day off. Record the target environment, Manila dates, outstanding bookings and operator sign-off before switching on scheduling.

Release build and Tailwind passed with zero build warnings or errors. Unit and smoke suites passed 438 tests. Replica-set integration suites passed 284 with one existing restored-booking report test skipped. Desktop and mobile browser checks passed for booking approval, staggered coach hours, date exceptions, reassignment and coach navigation. Docker Desktop was offline, so integration used the running localhost replica set and isolated fixture databases.
