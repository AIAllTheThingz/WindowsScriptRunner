namespace WindowsScriptRunner.Domain;

public enum JobStatus
{
    Draft,
    Submitted,
    Validated,
    DryRunQueued,
    DryRunRunning,
    DryRunCompleted,
    AwaitingApproval,
    Approved,
    ExecutionQueued,
    Claimed,
    Executing,
    PostValidation,
    Completed,
    CompletedWithWarnings,
    Failed,
    Rejected,
    Cancelled,
    TimedOut,
    Blocked,
    NotRun,
}

public enum JobWorkKind
{
    DryRun,
    Execute,
}

public enum RiskLevel
{
    ReadOnly,
    Low,
    Medium,
    High,
    Critical,
}

public enum ExecutionPhase
{
    Discovery,
    Validation,
    DryRun,
    Report,
    Execute,
    PostValidation,
}

public enum LogStream
{
    Output,
    Error,
    Warning,
    Verbose,
    Debug,
    Information,
    Progress,
    System,
}

public enum ScriptParameterType
{
    String,
    StringArray,
    Integer,
    Boolean,
    DateTime,
    Enum,
    SecureReference,
}

public enum ReportFormat
{
    Text,
    Csv,
    Json,
    Html,
}

public enum JobReportType
{
    LocalHostInventory,
}

/// <summary>Why one server gave no inventory. Any other cause is shown by the job status alone.</summary>
public enum ServerCollectionFailure
{
    Unreachable,
    AccessDenied,
    InvalidAnswer,
    EndpointMissing,
}

/// <summary>How the last successful answer of one server compares with the patch baseline of its build.</summary>
public enum PatchResult
{
    Current,
    Behind,
    UnknownBuild,
    NoRecentData,
}

public enum InventoryOsArchitecture
{
    X86,
    X64,
    Arm,
    Arm64,
}

public enum ApprovalDecision
{
    Pending,
    Approved,
    Rejected,
}

public enum ExecutionOutcome
{
    Succeeded,
    SucceededWithWarnings,
    Failed,
    Cancelled,
    TimedOut,
    Blocked,
    NotRun,
}
