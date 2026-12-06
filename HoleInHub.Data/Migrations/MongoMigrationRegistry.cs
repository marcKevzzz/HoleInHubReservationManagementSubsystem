using HoleInHub.Data.Migrations.Definitions;

namespace HoleInHub.Data.Migrations;

public static class MongoMigrationRegistry
{
    internal static IReadOnlyList<IMongoMigration> Definitions { get; } =
    [
        new Migration_001_InitialFoundation(),
        new Migration_002_Reservations(),
        new AccountsMigration(),
        new Migration_004_BookingProcess(),
        new Migration_005_GoogleAccounts(),
        new Migration_006_SchemaHardening(),
        new Migration_007_GuestReservationAccess(),
        new Migration_008_ServiceCatalog(),
        new Migration_009_RecoveryQuotaValidation(),
        new Migration_010_StaffAssistedReservations(),
        new Migration_011_AdminScheduleBlocks(),
        new Migration_012_ReleaseScheduleBlocks(),
        new Migration_013_ReservationAttendance(),
        new Migration_014_OperatingReviewClock(),
        new Migration_015_ScheduleChanges(),
        new Migration_016_StaffPinAttempts(),
        new Migration_017_StaffRoleAdministration(),
        new Migration_018_CustomerProfiles(),
        new Migration_019_SystemSettings(),
        new Migration_020_AttendanceOperations(),
        new Migration_021_BusinessIdentifiers(),
        new Migration_022_PrefixedBusinessIdentifiers(),
        new Migration_023_SettlementCheckout(),
        new Migration_024_OutboxIdentifier(),
        new Migration_025_SharedGroupClasses(),
        new Migration_026_ClassPackages(),
        new Migration_028_SeasonalRentals(),
        new Migration_027_CoachDirectory(),
        new Migration_029_ClassCapacity(),
        new Migration_030_JuniorGolfProgram(),
        new Migration_031_CoachServiceAssignments(),
        new Migration_032_WebsiteContent(),
        new Migration_033_OrderingCodeRedemptions(),
        new Migration_034_BookingMedia(),
        new Migration_035_AccountReservationHistory(),
        new Migration_035_PosDeposits(),
        new Migration_036_ReservationDeposits(),
        new Migration_037_StaffDepositReceipts(),
        new Migration_038_CancellationRefunds(),
        new Migration_039_CustomerBookingLimits(),
        new Migration_040_DemoDepositCheckout(),
    ];

    public static IReadOnlyList<string> RequiredIds { get; } =
        Array.AsReadOnly(Definitions.Select(migration => migration.MigrationId).ToArray());
}
