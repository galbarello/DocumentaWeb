namespace Documenta.Domain.GatePass;

public enum RuleSubjectScope
{
    ContractorOrg = 0,
    Worker = 1,
    Equipment = 2
}

public enum SubjectStatus
{
    Active = 0,
    Suspended = 1,
    Revoked = 2
}

public enum EquipmentStatus
{
    Operational = 0,
    MaintenanceHold = 1,
    Revoked = 2
}

public enum CredentialStatus
{
    Submitted = 0,
    Approved = 1,
    Rejected = 2,
    Revoked = 3
}

public enum ClearanceStatus
{
    Cleared = 0,
    ExpiringSoon = 1,
    Denied = 2
}

public enum GateDirection
{
    Entry = 0,
    Exit = 1
}

public enum RulePeriodicity
{
    FixedOrAnnual = 0,
    OneTime = 1,
    MonthlyRolling = 2
}
