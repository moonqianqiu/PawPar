using System.Collections.Generic;
using PawPar.Services;

namespace PawPar.Models;

public enum VerifyFileStatus
{
    Unknown,
    Ok,
    Damaged,
    Missing,
    Renamed
}

public sealed class VerifyFileEntry
{
    public string Name { get; set; } = "";
    public VerifyFileStatus Status { get; set; } = VerifyFileStatus.Unknown;
    public long BlocksFound { get; set; }
    public long BlocksTotal { get; set; }
    public string DetailKey { get; set; } = "";
    public object?[] DetailArgs { get; set; } = [];

    public string Detail => DetailKey.Length == 0
        ? ""
        : DetailArgs.Length == 0 ? Loc.T(DetailKey) : Loc.T(DetailKey, DetailArgs);

    public string StatusKind => Status.ToString();

    public string StatusText => Status switch
    {
        VerifyFileStatus.Ok => Loc.T("L.StatusOk"),
        VerifyFileStatus.Damaged => Loc.T("L.StatusDamaged"),
        VerifyFileStatus.Missing => Loc.T("L.StatusMissing"),
        VerifyFileStatus.Renamed => Loc.T("L.StatusRenamed"),
        _ => Loc.T("L.StatusUnknown")
    };

    public string Icon => Status switch
    {
        VerifyFileStatus.Ok => "\uE73E",
        VerifyFileStatus.Damaged => "\uE7BA",
        VerifyFileStatus.Missing => "\uE711",
        VerifyFileStatus.Renamed => "\uE8AB",
        _ => "\uE946"
    };
}

public sealed class VerifyReport
{
    public List<VerifyFileEntry> Files { get; } = new();
    public int TotalFiles { get; set; }
    public int OkCount { get; set; }
    public int DamagedCount { get; set; }
    public int MissingCount { get; set; }
    public long BlockSize { get; set; }
    public long TotalDataBlocks { get; set; }
    public long AvailableDataBlocks { get; set; }
    public long RecoveryBlocksAvailable { get; set; }
    public long RecoveryBlocksUsed { get; set; }
    public bool? RepairPossible { get; set; }
    public bool RepairCompleted { get; set; }

    public double AvailableRatio => TotalDataBlocks <= 0
        ? 0
        : (double)AvailableDataBlocks / TotalDataBlocks;
}