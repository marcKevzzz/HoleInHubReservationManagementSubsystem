# Database schema and data dictionary

The current registry includes migrations 001–034 and the account history indexes in 035. Use a MongoDB replica set for transactions. Check the target environment’s readiness and applied migration records to confirm deployment.

[View the current data model diagram](diagrams/current-data-model.md) for collection relationships, embedded booking records and internal support collections.

## Start here: business records and internal records

| Physical collection | Plain-language name | What it stores |
| --- | --- | --- |
| `accounts` | Customer login accounts | Identity, contact defaults, roles and security state |
| `resources` | Reservable bays | Bay names, Regular/VIP category and active flag |
| `reservations` | Bookings | Owner scope, contact snapshot, interval, bays, saved deadline, history, deposit and settlement state |
| `schedule_blocks` | Unavailable periods | Closures/maintenance for selected bays; an empty resource list blocks all active bays |
| `guest_verifications` | Email verification challenges | Both guest and account email verification; historical name retained for compatibility |
| `guest_recovery_quotas` | Recovery email delivery limits (007) | Per-email issuance timestamps and expiry for the separate recovery feature |
| `outbox` | Notification delivery queue | Messages, worker claims, retry counts and delivery outcome |
| `allocation_guards` | Booking concurrency controls | Counters competing transactions update to prevent incompatible allocations |
| `staff_role_guards` | Role administration concurrency control (017) | The singleton `staff-role-administration` serializes role edits before checking the acting Admin |
| `staff_role_audit` | Staff access history (017) | Append-only role change events with UTC time, actor and target account IDs, actor role, previous and new workspace roles, reason, and request correlation ID |
| `service_catalog`, `service_types`, `service_images` | Service catalog | Offering copy, rates, booking configuration, types and uploaded images |
| `customer_profiles`, `customer_profile_bookings`, `customer_profile_operations`, `customer_profile_guards` | Staff customer directory | Profiles, booking memberships, audited merge operations and concurrency guards |
| `staff_pin_credentials`, `staff_pin_attempts` | Staff PIN access | Optional staff credentials and TTL-managed attempt records |
| `system_settings` | Venue policy | Approved booking and operational settings |
| `class_sessions`, `class_packages` | Group lessons | Session schedules, packages, enrollment capacity and published registration dates |
| `coaches` | Coach directory | Coach details, weekly hours and date exceptions |
| `website_content`, `website_content_images` | Public website content | Published settings and uploaded images |
| `integration_keys`, `integration_requests` | Integration access | Managed API keys and integration request records |
| `ordering_code_redemptions` | Ordering identity | Redeemed ordering codes and expiry |
| `__migrations` | Database upgrade history | Applied migration IDs, checksums and execution metadata |
| `__migration_leases` | Database upgrade ownership | Temporary exclusive claim preventing concurrent migration runners |
| `system_heartbeats` | Foundation diagnostic record | Baseline heartbeat written by migration 001; not live user activity |

Internal records support correctness and recovery; they are not additional customer features. Do not delete guard/lease/upgrade records as routine cleanup. Bookings embed contact snapshots and allocated resource IDs. Staff customer profiles and memberships are maintained separately from booking ownership.

The staff role write commits the account role array, version, security stamp, and audit event in one transaction. A replay with an outdated version creates no second event. Audit events use account IDs and omit credentials and session data.

## Naming and compatibility

Stored names are case-sensitive. Most application fields use PascalCase; `Id` maps to MongoDB `_id`. Migration metadata has explicit camelCase mappings; guard `version` is lower-case. Case differences alone do not make a schema invalid. Existing BSON names are preserved so applied migrations and existing data retain their meaning.

| Code name / stored name | Meaning |
| --- | --- |
| `AccountId` / `AccountId` | Legacy booking ownership and duplicate-submission scope. Contains an account ID OR `guest:` plus a session hash; it is not always a login-account reference |
| `CustomerAccountId` / `CustomerAccountId` | Actual account ID for account-owned bookings; omitted for guest bookings |
| `EmailVerificationId` / `GuestSessionHash` | Hashed identifier of the email proof consumed by a guest submission |
| `SubmissionHash` / `PayloadHash` | Fingerprint of booking details; detects reuse of a submission key with different details |
| `AccessTokenHash` / `AccessTokenHash` | Hash used to check a guest's secret status link, not the secret itself |
| `ProtectedContext` / `ProtectedDraft` | Data-Protection-encrypted booking draft or account confirmation context |
| `ConsumedBySubmissionKey` / `ConsumedKey` | Submission key that already used a guest verification proof |
| `EmailVerificationPersistence` | Shared persistence service for account and guest challenges; historical record class remains GuestVerificationRecord because migration 004 references it |

No collection is renamed in this release. `Purpose` explicitly identifies new verification challenges as `GuestBooking` or `AccountEmail` in 006; 007 additionally permits `GuestRecovery`. Purpose is absent on legacy challenges because their hashed scope cannot safely be reverse-inferred. Existing scope hashes and authorization checks remain unchanged.

## Named business identifiers (migrations 021 and 022)

In MongoDB Compass, use these fields to identify business records. Each field is required and has a unique index within its collection. MongoDB retains its original `_id` and existing relationships.

| Collection | Named ID | Source of the value |
| --- | --- | --- |
| `reservations` | `reservation_id` | Existing `Reference`, for example `HIH-123456789A` |
| `customer_profiles` | `customer_id` | `CUS-` code |
| `accounts` | `account_id` | `ACC-` code, including staff accounts |
| `resources` | `resource_id` | Bay `_id` |
| `service_catalog` | `service_id` | `SVC-` code |
| `schedule_blocks` | `block_id` | `BLK-` code |
| `service_images` | `service_image_id` | `IMG-` code |
| `system_settings` | `settings_id` | `SET-` code |

Migration 022 derives six permanent codes from the existing document keys using the first 16 uppercase hexadecimal digits of SHA-256. Unique indexes prevent ambiguous lookups. MongoDB still uses `_id` as the primary key.

Staff can search for the public `reservation_id` in Schedule. Customer access still requires an authorized account or a valid guest access link. Existing booking relationships, including customer profile memberships, use the reservation document’s internal `_id`. A guest customer can have a `customer_id` without a login account.

Back up the selected database and stop all older Web instances and background writers before running `dotnet run --project HoleInHub.Migrator -- migrate` with the intended migration credentials. Migration 021 checks source IDs before backfilling and enforcing equality. If preflight fails, review the reported collection and resolve the conflicting data before retrying. Start the new Web build and verify `/health/ready` after migration. Restore a compatible backup before rolling back to writers that omit named IDs.

## Booking document: reservations

| Stored field | Type | Purpose |
| --- | --- | --- |
| `_id` | string | Internal immutable booking ID |
| `Reference` | string | Customer-facing booking reference; never authorizes access |
| `AccountId` | string | Legacy ownership/idempotency scope described above |
| `CustomerAccountId` | optional string | Actual login-account relationship; no guest account is fabricated |
| `Email` | string | Booking contact email captured at submission |
| `FirstName`, `LastName`, `Phone` | strings | Booking contact snapshot; subsequent profile edits do not rewrite it |
| `Service` | string | Regular, VIP, PhilippineCoach, KpgaPro, KpgaGroup or WholeShop |
| `Status` | string | Reservation lifecycle; see accepted values below |
| `StartUtc`, `EndUtc` | BSON dates | Protected half-open interval `[start, end)`; start must precede end |
| `CreatedUtc` | BSON date | Creation time |
| `ReviewDeadlineUtc` | BSON date | Saved expiry deadline; not recalculated from current policy |
| `PolicyVersion` | non-negative int | Legacy 0, per-bay participant flow 1, total-guest flow 2 |
| `ResourceIds` | nonempty unique string array | Selected bay IDs; all succeed together |
| `ResourceNames` | object | Bay-name snapshot keyed by resource ID |
| `Attendees` | positive int | Total guests including non-players |
| `Participants` | array | Legacy per-bay ResourceId, Players and NonPlayers; empty for current total-count flow |
| `Notes` | string, maximum 1000 characters | Customer notes |
| `PrivacyAccepted` | bool | Consent flag captured at submission |
| `GuestSessionHash` | string or null | Guest proof identifier; code name EmailVerificationId |
| `AccessTokenHash` | string or null | Guest status-access token hash |
| `IdempotencyKey` | nonempty string | Caller submission identifier, unique together with AccountId |
| `PayloadHash` | nonempty string | Submission content fingerprint; code name SubmissionHash |
| `CoachConfirmed` | bool | Existing staff-recorded coaching prerequisite; not a coach availability calendar |
| `CancellationRequested` | bool | Customer request awaiting staff decision; alone does not release capacity |
| `PaymentStatus` | string | Separate demo deposit state |
| `PaymentReference` | string or null | Demonstration payment reference |
| `RentalTotal`, `DepositAmount` | nullable numbers | Demo amounts; current C# models use decimal. No live financial ledger is claimed |
| `History` | embedded array | Recorded actions and resulting states |

Core required fields and exact optional/type rules are defined by [reservation.schema.json](schemas/reservation.schema.json). The complete database rule, including start-before-end, is [reservation.validator.json](schemas/reservation.validator.json). Compatibility means some newer fields remain optional for old documents; application validation still requires complete current submissions.

Accepted stored reservation states are Pending, Confirmed, Checked-In, Completed, Cancelled, Rejected, Expired and No-show. Checked-In, Completed and No-show are retained legacy/target-compatible values, not newly implemented attendance actions. Do not substitute CheckedIn or NoShow without a deliberate migration.

Payment states are NotRequired, AwaitingDeposit, DepositReceived, LatePayment, Failed and CheckoutCancelled. Payment status does not imply arrival, completion or an actual POS transaction.

### History entries

| Field | Meaning |
| --- | --- |
| `Status` | Legacy display description such as Pending, Cancellation requested or Demo payment: DepositReceived; it is not reliably a lifecycle enum |
| `EventType` | New machine-readable action: SubmissionCreated, ReservationConfirmed, ReservationRejected, CoachConfirmed, CancellationRequested, ReservationCancelled, CancellationDeclined, ReservationExpired or DemoPaymentRecorded |
| `ReservationStatus` | Reservation lifecycle immediately after that action |
| `AtUtc` | Action time |
| `Actor` | Existing actor identifier/label |
| `Reason` | Applicable explanation |

For example, a cancellation request has EventType CancellationRequested and ReservationStatus Pending while its old Status text remains Cancellation requested. Demo payment history records the final state after confirmation/expiry is decided. Existing history entries are preserved; missing structured fields are not guessed or overwritten. Histories are expected to remain small per booking; monitor growth before introducing repeated/high-volume events. Never silently truncate audit history.

## Account document: accounts

Fields: `_id`, Email, NormalizedEmail, PasswordHash, SecurityStamp, Version, EmailConfirmed, AccessFailedCount, LockoutEndUtc, Roles, FirstName, LastName, Phone and optional GoogleSubject, Age and Address. See [account.schema.json](schemas/account.schema.json).

Customer profiles may store an optional whole-number Age (1-120) and an optional single-line Address (3-300 characters, without control characters). Missing legacy values remain unset; contact edits do not change reservation snapshots. These additive fields use the existing account update and version check. The installed account validator permits additional properties, so this expansion does not modify an applied migration or require a schema rollout.

- NormalizedEmail is the normalized lookup value, uniquely indexed.
- PasswordHash stores password verification data, not plaintext; Google-only accounts can have an empty password hash.
- SecurityStamp is the authentication security-change marker; Version is the concurrency token preventing stale account replacement.
- GoogleSubject is Google's stable user identifier, not their display name/email. A partial unique index covers present string subjects.
- AccessFailedCount and LockoutEndUtc support account lockout. Roles are server-controlled; public registration creates Customer only.

## Resource and unavailability documents

`resources`: `_id`, Name, Service (Regular/VIP), Active. See [resource.schema.json](schemas/resource.schema.json). Five active regular bays and two VIP bays follow migration 004. Stored bay IDs remain unchanged even where display names were revised.

`schedule_blocks`: `_id`, ResourceIds, StartUtc, EndUtc. The list has unique resource IDs and can be empty to mean all active bays. The interval must have start before end. See [schedule-block.schema.json](schemas/schedule-block.schema.json) and [schedule-block.validator.json](schemas/schedule-block.validator.json). Admins can create single-bay blocks from Staff → Reservations → Block time. Creation requires a reason, uses the reservation allocation guards, and rejects overlaps with active reservations or existing blocks. Optional fields `Reason` (1–500 characters), `CreatedBy`, `CreatedUtc` (UTC), and `SubmissionHash` record audit and retry information. Legacy closures remain valid without these fields. New block IDs derive from the authenticated actor and submission key; retries return the original block, while changed payloads are rejected. Apply migration `011_AdminScheduleBlocks` explicitly through Migrator before rollout. Editing, recurring blocks, and venue-wide creation remain outside this release.

## Email verification challenges

Stored fields: `_id` (hashed scope), Email, CodeHash, SentUtc, ExpiresUtc, Attempts, VerifiedUtc, ProtectedDraft, ConsumedKey and optional Purpose. See [email-verification.schema.json](schemas/email-verification.schema.json).

Codes expire after ten minutes, permit five attempts and have a one-minute resend cooldown. These application rules are separate from TTL cleanup. ProtectedDraft contains encrypted context; CodeHash contains a verification fingerprint. Never display or log codes, encrypted payloads or bearer links. The ExpiresUtc TTL removes expired challenges asynchronously. Account challenges never allocate a bay; guest proof consumption occurs in the same transaction as reservation creation.

## Notification delivery queue

`outbox` fields: `_id`, `outbox_id` (migration 024, unique `OUT-` plus 16 uppercase hexadecimal characters), Recipient, Subject, Body, ReservationId, RequiredStatus, DueUtc, LeaseUntilUtc, LeaseToken, SentUtc, Attempts and Failed. See [notification.schema.json](schemas/notification.schema.json).

DueUtc is when a message becomes eligible. LeaseUntilUtc is the expiry of one worker's temporary claim; LeaseToken identifies that claim so a stale worker cannot complete a newer claim. Attempts counts deliveries and Failed marks exhausted attempts. Sensitive verification/status email bodies use Data Protection. Delivery is at least once; a crash after sending can result in a duplicate. See [OPERATIONS.md](OPERATIONS.md) for individual failed-message replay.

## Validation, indexes and concurrency

Migration 006 installs strict/error validators for the six application collections. It first checks all existing documents and refuses incompatible data before changing validators or backfilling fields. It never deletes malformed bookings, invents contacts or converts ambiguous history. Repair requires an explicit decision against a backup of the intended database. Unknown additional fields remain allowed for forward expansion.

Validators check BSON types, allowed state/service values, non-negative amounts/attempts, positive present guest counts, unique resource arrays, string limits and reservation/block interval ordering. They do not establish resource existence, account existence, contact deliverability, cross-document availability, current policy, coach availability, or real payment verification. Those require controlled application operations. Not every legacy-optional field becomes required.

| Index | Purpose |
| --- | --- |
| Unique reservations `(AccountId, IdempotencyKey)` | One result per owner/submission key |
| Reservations `(Status, StartUtc, EndUtc)` | Active interval queries |
| Reservations `(Status, ReviewDeadlineUtc)` | Pending expiry |
| Reservations `(AccountId, CreatedUtc descending)` | Latest-contact and transaction ordering |
| `ix_reservations_owner_start_id` on `(AccountId, StartUtc, _id)` | Owner-scoped summary listing and stable ordering across equal starts |
| `ix_reservations_owner_status_start_id` on `(AccountId, Status, StartUtc, _id)` | Owner and status filters with stable ordering |
| `ix_reservations_owner_status_end` on `(AccountId, Status, EndUtc)` | Owner, status and end-time eligibility and counts |
| Sparse reservations `AccessTokenHash` | Guest access lookup |
| Unique accounts `NormalizedEmail` | Prevent duplicate account email |
| Partial unique accounts `GoogleSubject` | Prevent duplicate Google identities |
| TTL verification `ExpiresUtc` | Asynchronous challenge cleanup |
| Outbox `(SentUtc, DueUtc, LeaseUntilUtc)` | Existing delivery lookup |
| `ix_named_coach_commitments`, `ix_class_coach_commitments` | Named coach assignment lookups by booking state and interval |
| TTL ordering redemption `ExpiresUtc` | Expiry cleanup for redeemed authorization codes |

Migration 035 installs the three account history indexes. The list groups filter counts in MongoDB and projects one page of up to 20 summary rows. Upcoming means Pending, Confirmed or Checked-In with `EndUtc` after the request time. Past is the complement. Details loads the complete owner-scoped reservation and audit history.

The catalog guard and resource/Manila-date guards are incremented within transactions before conflicting booking mutations. AccountId remains the authoritative ownership/idempotency scope during this compatibility release; CustomerAccountId is an explicit relationship, not an alternative guest authorization mechanism.

## Migration and rollout

`/health/ready` requires MongoDB connectivity and an applied marker for every migration registered in the deployed build, currently 001–035. Disabled features still require their migrations. Apply pending migrations through the explicit Migrator CLI before routing traffic to the matching Web build.

Use a coordinated maintenance deployment: stop the old Web instance and its worker, back up the intended database, run the new explicit Migrator, then start the matching new Web build. Old binaries are not guaranteed to understand additive fields; do not mix old writers with new ones. Do not roll back to an old binary after new fields are written without a reviewed compatibility procedure. An interrupted migration can leave some additive changes installed; rerun the same migration after resolving the cause rather than altering migrations or deleting data. See [MIGRATIONS.md](MIGRATIONS.md).

## Retention and production limits

Schema hardening adds no destructive retention job. Email challenges retain their existing TTL; the separate 007 recovery quota also has expiry cleanup. Keep bookings/history and unresolved/failed notification records until an approved retention policy exists. Define sent-email retention separately; sensitive message bodies must not be copied into analytics or public logs. Preserve Data Protection keys for encrypted queued payloads and backup restoration. Guard cleanup needs an explicit correctness review before implementation.

This is stronger existing-feature storage, not a production certification. Live POS, full admin workflows, retention approval, backup/restore rehearsal, load/query-plan testing and deployment security remain outside this change. [reservation.proposed.schema.json](schemas/reservation.proposed.schema.json) is the retained historical design and must not be applied as the current schema.


## Separate guest-recovery extension in the shared checkout (007)

Migration 007 extends only the email-challenge Purpose enum with GuestRecovery, adds an email/start/ID reservation history index with case-insensitive collation, and creates guest_recovery_quotas with expiry cleanup. This is separate existing work, not an admin feature or a change to migration 006.

The current [email-verification.schema.json](schemas/email-verification.schema.json) includes the 007 purpose. The exact 006 baseline is preserved as [email-verification.006.schema.json](schemas/email-verification.006.schema.json). [guest-recovery-quota.schema.json](schemas/guest-recovery-quota.schema.json) describes the additional internal collection: hashed `_id`, IssuedUtc delivery timestamps, ExpiresUtc cleanup time and Version concurrency counter. It limits repeated recovery-message issuance. Its TTL is separate from booking/history retention.

The schema-reference integration test checks the 006 baseline before 007, then the current references after 007. Deploy the matching code/migration sequence; do not manually broaden 006 or run its UpAsync directly after later migrations. The normal runner skips already-applied migrations.

## Public service catalog (008)

`service_catalog` stores `_id`, `Title`, `ImagePath`, `Summary`, `RateText`, `Details`, `BookingService`, `Action`, `ActionLabel`, `Order` and `Active`. The index `ix_service_catalog_active_order_id` supports current visible offerings in stable display order. All fields are typed and required by the new collection validator; BookingService uses the existing six identifiers and Action is Book or Contact. Images are restricted to local media at the Business boundary and actions are constructed as local application links.

RateText is indicative presentation copy, not a payment price source. Editing catalog content does not alter booking durations, coach eligibility, operating hours, allocations, deposit calculations or resource IDs. Active controls the public catalog display; it is not a service scheduling switch. Migration 008 seeds missing rows only and leaves all previous validators/migrations unchanged.


### Releasing schedule blocks

Admins open an active block from the reservation timeline or list, enter a release reason (1–500 characters), and explicitly confirm unblocking. The guarded transition preserves the original block and writes `ReleasedUtc` (UTC), `ReleasedBy`, and `ReleaseReason` together. Repeated or concurrent submissions preserve the first release audit. Released blocks no longer hold capacity in availability, transactional allocation checks, or the active schedule; existing reservations and other blocks remain unaffected. The detail URL continues to show creation and release history. Original creation-form retries cannot reactivate a released block. Legacy closures, including all-bay closures, can be released without inventing missing creation audit.

Apply `012_ReleaseScheduleBlocks` explicitly through Migrator before using this workflow. Its validator permits legacy documents without release fields and requires all three release fields together when present. No block documents are deleted. Partial-interval release, editing and recurring blocks are outside this change.


### Staff attendance and reservation revisions

Migration `013_ReservationAttendance` adds revision 0 to legacy reservations and optional UTC `CheckedInUtc`/`CheckedOutUtc` fields. Existing scheduled `StartUtc`/`EndUtc` remain unchanged. Staff/Admin can check Confirmed bookings in during `[StartUtc, EndUtc)` and check Checked-In bookings out. Early check-out requires a reason and releases remaining capacity by changing status to Completed. Legacy arrivals without a timestamp remain unrecorded; no attendance times are invented.

Attendance events carry command ID/hash and previous/current reservation status. A guarded transaction checks replay before revision, then validates current eligibility and writes status, actual time, revision and one history event atomically. Original-command retries never reopen Completed bookings. All existing reservation writers increment revision for committed changes; staff review forms also require the loaded revision. Confirmed arrivals require resolved cancellation, coaching/deposit prerequisites and a free active allocation excluding their own hold. Follow-up at the earlier of start plus one hour and scheduled end never changes state automatically.

Completed sessions remain visible in the staff day view but do not count as held capacity, block drag ranges or shade whole-shop coverage. Apply migration 013 explicitly through Migrator and restart updated writers together; do not mix old writers that do not maintain revisions. No attendance emails, automatic no-show/checkout, schedule extensions or partial-bay departures are introduced.

### Operating-hours review timestamps

Migration 014 adds optional `ReviewStartsUtc` (UTC date) and `ReviewAlertsUtc` (two UTC dates) to new ordinary online reservations. They freeze the approved review schedule at submission. `ReviewDeadlineUtc` remains the expiry authority. Legacy records and whole-shop deposit timing retain their saved deadlines and legacy alert rules.

### Schedule change proposals

Migration 015 adds an optional `ScheduleChange` object to a reservation and its relevant history events. It stores one current proposal, base revision, command identity/hash, original and proposed intervals/resources, reason and decision state. Completed proposals remain in append-only history when a new proposal replaces the current object. Proposal submission allocates nothing. Schedule approval commits updated allocation, revision, history and notification together.


### Staff customer profiles (migration 018)

`customer_profiles` holds stable staff-facing contact records and retained booking-contact variants. `customer_profile_bookings` has one membership per reservation (`_id` is the internal booking document ID). `customer_profile_operations` stores merge/undo receipts, actor, reason, original profile snapshots, membership provenance and resulting semantic-state hashes. `customer_profile_guards` serializes these metadata writes in MongoDB transactions; this does not replace reservation capacity guards.

A manual merge changes staff profile membership and preferred contact fields only. Reservation contact snapshots, account IDs, guest verification/access, allocations, payments, status and customer-owned history are untouched. Matching contact values never authorize ownership or an automatic merge. Backfill preserves existing account/verified-guest groupings; new guests and walk-ins stay separate unless staff explicitly select a profile. Account bookings use immutable account identity.

Full merges redirect staff aliases to the main profile; selected-booking merges leave the source active. Search includes retained variants. Undo requires the same semantic profile/membership result and operation lineage, while revision counters remain monotonic. A later booking or unreversed merge blocks undo; reversing a dependent merge can make its predecessor eligible again. Each command is idempotent and audited. A merge moves at most 1,000 reservations; larger groups require reviewed subsets.

### POS settlement checkout (migration 023)

Awaiting settlement releases the bays while preserving the scheduled interval and actual departure (CheckedOutUtc). FinalSettlement contains ReservationId, BillReference and VerifiedUtc and is reserved for verified, full-reservation POS settlement. CheckoutCompletedUtc records the later staff completion. Existing reservations can omit both fields. See the [checkout specification](specs/pos-settlement-checkout.md) and [implementation plan](plans/pos-settlement-checkout.md).


### Customer inbox preferences

Reservations may carry optional `CustomerReadHistory` and `CustomerDismissedHistory` arrays of history indices. These preferences apply only to the owning account. Inbox deletion adds a dismissal marker; it does not delete the reservation or audit history. Both inbox queries and unread badges omit dismissed entries. Mark all as read includes eligible entries through the action timestamp across all pages. These additive preferences are allowed by the installed validator and require no changes to applied migrations.
### Shared KPGA Group classes (migration 025)

A class_sessions record holds the class_session_id, schedule, assigned bays, capacity, claimed seats, enrollment state and single-class price per learner. Related reservations carry class_session_id and their own learner and guardian entries. Legacy participant counts describe allocation by bay and cannot identify a learner.

Run the existing Migrator CLI before enabling ReservationPolicy__SharedClassesEnabled. Managers publish only venue-approved future Tuesday classes, with capacity bounded by the offering, eight learners and the selected bays’ player limits. The single-class price is entered explicitly in pesos. The system does not derive it from the four-class promotional price. Confirm spectator occupancy and mixed-age eligibility before publication. Disabling the setting stops new enrollment. Existing class holds, rosters and cancellations remain available to authorized staff and booking holders.

### Fixed-date lesson packages (migration 026)

The class_packages collection stores a unique package_id, service offering, ordered published class IDs, full price per learner, enrollment state and revision. Closing enrollment preserves existing bookings. Package reservations snapshot the lesson dates and keep one seat entry per learner per date. Submitting claims every required seat in one transaction. Approving an absence releases only the associated seat.

Program registration closes at the exclusive UTC instant RegistrationEndsUtc, midnight in Manila after the manager-selected deadline. Older packages use midnight at the start of the first lesson date. A pending program registration holds seats for one hour. Approval queues the full schedule and one outbox message per reservation and class, due 24 hours before that lesson and expiring at its start. Delivery rechecks booking status, recipient and learner enrollment.


### Coach scheduling, website content and booking media (027–034)

- 027 creates the coach directory and indexes active coach ordering and reservation coach assignment by time. 031 adds reservation and class-session indexes for coach assignments across offerings.
- 028 seeds seasonal rental offerings in the service catalog. 029 extends class capacity validation and 030 adds the junior golf catalog offering.
- 032 creates the public website content and image collections. 033 adds expiry cleanup for redeemed ordering codes. 034 backfills walkthrough media fields on resource records.
