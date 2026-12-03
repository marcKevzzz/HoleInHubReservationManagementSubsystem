# Current implementation

This inventory describes the current source. Venue deployment and rollout depend on the target environment. See [business requirements](PROJECT.md), [database schema](DATABASE.md), and [deployment prerequisites](ONBOARDING.md#configuration-scope-and-secrets). The migration registry includes the schema through 034 and the account history indexes in 035.

## Feature status

| Area | Present in source | Remaining boundary |
| --- | --- | --- |
| Public pages | Home, about, gallery, contacts, services and availability inside the booking wizard | Venue staff control published services and prices |
| Accounts | Email/password registration, six-digit verification, sign-in/out, password reset, lockout and optional Google authentication | Google requires credentials; matching email never silently links identities |
| Customer account | My Reservations shows owner-scoped pages of 20 summaries with Upcoming, Past and status filters. Details loads the full audit history. Profile and contact editing are available. | Transactions display whole-shop deposit activity |
| Guest booking | Protected draft, email code, availability recheck, atomic Pending submission and secure status link | Drafts hold no capacity; references alone grant no access |
| Account booking | Verified accounts submit directly; profile contact defaults with legacy reservation fallback | Booking contact edits do not update the saved profile |
| Allocation | Multi-bay and whole-shop booking, schedule blocks, persisted guards and idempotency | Allocations are stored with the booking |
| Coach scheduling | Staff manage named coaches, individual weekly hours and date exceptions in Manila time. When scheduling is enabled, Philippine Coach and KPGA Pro bookings require an eligible coach and a bay for the full session. | Verified locally with different shifts and a day off. Venue activation awaits the actual roster, availability, future booking assignments and confirmation of the scheduling setting. |
| Staff review | Queue decisions, attendance, manual and automatic no-show, attendance corrections and guarded Regular/VIP extensions | Extensions exclude coaching/whole-shop and do not process additional payments |
| Notifications | Durable SMTP outbox, verification, booking events, Pending alerts and expiry, 15-minute reminders for eligible confirmed bookings, admin delivery tracking and retry | Delivery status records SMTP acceptance. Retrying after an interrupted send can duplicate email. |
| Whole-shop checkout | Explicitly enabled Development/Demo simulation and 50% demonstration deposit for rentals | Live deposits and refunds await the POS contract |
| POS settlement | Gated departure, bay release and final settlement workflow | Venue approval and sandbox acceptance are pending |
| Group classes | Published fixed-date packages, per-learner seat holds, attendance, absence requests and lesson reminders | Enrollment depends on the shared classes flag and published dates |
| Customer language | English and Korean labels, availability, validation and booking status copy | Venue-authored content and outbound email retain their source text |
| Reports/inquiries | Staff operational dashboard at `/staff/dashboard`, management reports with CSV and Excel exports at `/manager/reports`, and public contact information | Public inquiries use the published contact channels. |

## Booking rules currently enforced

- Five regular bays and two VIP bays. Migration 004 retires `bay-1`; stored `bay-2`–`bay-6` display as Bay 1–5 and `vip-7`/`vip-8` as VIP 1/2. Preserve IDs/history.
- Asia/Manila venue time: Monday 11:00–midnight, other days 10:00–midnight. Store UTC instants; conflicts use half-open `[start, end)` intervals.
- Ordinary sessions use 30-minute increments within opening hours, with a 30-minute minimum and a 14-hour maximum. Seasonal whole-shop, Regular-bay and two-VIP-bay rentals use eight-hour windows. The legacy Whole Shop entry is inactive after migration 028.
- Regular review/lead time: 30 minutes; other services: 60. Submission must fit opening hours, configured approved review coverage and booking start. No maximum advance-booking horizon is enforced.
- Verified submission creates Pending and holds capacity until the saved review deadline. Regular alerts occur at 15/25 minutes and longer windows use 30/50. A missed review deadline releases ordinary online capacity and flags the request as overdue. Staff can approve it before the session starts if the bays are available, or send a link to choose another time if the slot conflicts. The request expires at session start if undecided.
- Total capacity: eight per regular bay, ten per VIP bay; group coaching capped at eight. The current form records total guests including non-players. Legacy participant splits remain readable; staff must check the six-player limit when splits are absent.
- The catalog uses `Regular`, `VIP`, `PhilippineCoach`, `KpgaPro`, `KpgaGroup`, and `WholeShop` booking rules. Service availability can be configured by offering. Group enrollment uses published lesson packages and their registration cutoff.
- Staff approve Regular/VIP; coaching also requires the coach-confirmed flag. Whole-shop demonstration deposit success confirms through the demo flow.
- Customers may cancel ordinary Pending or Confirmed bookings at least one hour before start. The update releases any remaining bay hold immediately. Staff review Whole-shop and previously queued cancellation requests.
- Capacity queries honor saved deadlines during read-only availability and protect `Confirmed` and `Checked-In` reservations. The worker records expiry, overdue reviews, review alerts and reminders in batches of up to 50 reservations per category. Lifecycle states also include `Rejected`, `Cancelled`, `Expired`, `Completed`, `No-show` and gated `Awaiting settlement`.

## Public availability and rollout

Customers browse times without signing in at `/appointment` or `/Reservations/Create`. The wizard calls `/Reservations/BayDay`, `/Reservations/CheckAvailability`, `/Reservations/WholeShopCalendar`, and `/Reservations/ReviewWindows`; the server recalculates availability and eligibility at submission. `/availability` and `/Reservations/Availability` intentionally return 404 because the standalone page and navigation were retired when browsing moved into the wizard.

The base configuration disables `ReservationPolicy__SharedClassesEnabled`, `ReservationPolicy__RequirePosSettlement`, and `Authentication__Google__Enabled`. Development enables shared classes and demo deposits. `ReservationPolicy__PhilippineCoachSchedulesEnabled`, `OrderingIdentity__Enabled`, and `StaffPin__Enabled` require explicit configuration. Venue settings control whether online booking is approved and which hours count toward staff review. See [environment setup](ONBOARDING.md#configuration-scope-and-secrets) and [operational settings](OPERATIONAL-SETTINGS.md).

## Current booking flow

```mermaid
flowchart TD
    A[Browse availability] --> B[Enter details and review]
    B --> C{Verified account?}
    C -->|Yes| F[Revalidate rules and availability]
    C -->|Guest| D[Protected draft and email code]
    D --> E[Verify code]
    E --> F
    F --> G[Transaction: guards, idempotency, reservation and outbox]
    G --> H[Pending receipt and capacity hold]
    H --> I[Staff review or whole-shop demo deposit]
    I --> J[Confirmed or rejected/payment outcome]
    H --> K[Ordinary review deadline: Overdue and hold released]
    K --> I
    K --> L[Undecided at session start: Expired]
```

## Document boundaries

[ONBOARDING.md](ONBOARDING.md) covers configuration, [TESTING.md](TESTING.md) verification, and [MIGRATIONS.md](MIGRATIONS.md) explicit database deployment. October specifications, foundation plans, Chapter I and exported diagrams retain historical/target-design context. They are not a current feature checklist. This inventory describes implementation without approving new venue policy.


## Existing-feature schema hardening

Migration 006 added typed validators, interval-order checks, optional `CustomerAccountId` links and the owner/creation-time index. Migration 035 adds the account list indexes. `/health/ready` checks every migration in the deployed build regardless of feature flags. The [Migrator CLI](MIGRATIONS.md) applies pending migrations before the matching Web build takes traffic.

## Operating-hours review clock — 7 November 2026

New ordinary online requests may be submitted at any hour. Their capacity hold starts immediately, while the 30/60-minute review clock counts only approved staff coverage within Manila operating hours. Unused time carries across closing. The full review window must finish by the session start. Whole-shop retains its elapsed-time deposit deadline.

Migration 014 adds optional saved review start and two alert timestamps. Existing bookings retain their saved deadlines and legacy alerts. Apply migrations explicitly through the Migrator. Manual no-show and attendance corrections were added in the 15 November slice below.

## Schedule changes — 7 November 2026

The owner approved customer proposals for Confirmed Regular/VIP reservations with at least one hour of notice before the current start. Proposed starts must allow the full 30/60-minute staff review window under the operating-hours clock. One open proposal per reservation is retained. Submitting holds no new capacity.

Customers use the existing account ownership, secure link or verified guest session. Staff open **Review queue → Schedule changes**, compare schedules and choose the same number of active bays for approval. Approval is available before both sessions begin and requires the proposal's base revision to remain current. A conflict, closure, stale revision or rejected decision preserves the original allocation. Declines require a reason. Approved and declined decisions enqueue customer email when an email is recorded.

Migration 015 adds optional proposal and audit snapshots. The guarded transaction takes the catalog guard and sorted old/new resource-date guards, rechecks allocations, and commits the schedule, resource names, history and outbox together. Current/proposed resource IDs and intervals remain in history. Existing records remain readable. Apply the migration explicitly.

Staff can also move eligible upcoming bookings on the timeline. A confirmed single-bay Regular booking can move to VIP after staff enter the agreed price and acknowledge customer consent. The change history records the VIP amount, and the customer can still see the original Regular quote.

## Attendance and extensions — 15 November 2026

Staff may mark an unattended Confirmed booking No-show after follow-up at the earlier of one hour after start or scheduled end. Manual decisions require a reason and follow-up confirmation. During the hour after scheduled end, Staff Notifications links to each eligible booking and displays its Manila deadline. After that hour the background worker also marks eligible unattended bookings No-show, with System as the actor. It catches up on earlier ended bookings, skips pending changes and cancellations, and excludes shared classes. Attendance corrections preserve before/after actual times and status, rechecking capacity atomically when restoring an active booking. Regular/VIP sessions can be extended in 30-minute increments while ongoing, within operating hours and subject to all booked bays remaining available. Extra charges remain venue/POS-managed; the customer page identifies the original quote.

Migration 020 adds optional audit snapshots and event types. It must run explicitly before these actions become available. Existing check-in/checkout command hashes remain replayable. See the [implementation plan and verification record](plans/2026-11-15-attendance-and-extensions.md).

## Staff Customers — 7 November 2026

The Staff/Admin workspace now links to a reservation-derived customer directory at `/staff/customers`. Search by name, email, full phone or exact booking reference. Contact profiles show saved contact details, upcoming reservations, completed visits, cancellations and paginated reservation history with links to protected booking review.

Account ownership, legacy account scopes and verified guest email scopes define linked histories. Account customers and guests with the same email remain separate. Staff-assisted and unverified legacy contacts remain individual booking contacts. Profile contacts use the newest linked reservation; historical contact spellings remain preserved.

Migration 018 adds stable staff-facing profiles, booking memberships, audited merge and undo. Staff profile consolidation preserves account ownership and guest access. Name search and directory grouping use a bounded query budget.
