using System.ComponentModel;
using PawPar.Services;

namespace PawPar.Models;

public enum QueueTaskKind
{
    Create,
    Verify,
    Repair
}

public enum QueueTaskState
{
    Pending,
    Running,
    Success,
    Warning,
    Error,
    Canceled
}

/// <summary>
/// One item in the task queue (create / verify / repair).
/// </summary>
public sealed class QueueTask : INotifyPropertyChanged
{
    private QueueTaskState _state = QueueTaskState.Pending;
    private string _statusKey = "L.QStatusPending";
    private object?[] _statusArgs = Array.Empty<object?>();
    private string _detailText = "";
    private string _detailKey = "";
    private object?[] _detailArgs = Array.Empty<object?>();

    public QueueTaskKind Kind { get; init; }
    public Par2RunRequest Request { get; init; } = null!;

    /// <summary>Output .par2 for Create; target .par2 for Verify / Repair.</summary>
    public string Par2Path { get; init; } = "";

    public string Title { get; init; } = "";
    public long SourceBytes { get; init; }

    /// <summary>For Verify tasks: append a repair task automatically when repairable damage is found.</summary>
    public bool AutoRepair { get; init; }

    public VerifyReport? Report { get; set; }
    public int? ExitCode { get; set; }

    /// <summary>
    /// For a follow-up verify task created after a repair with recovery-volume cleanup enabled:
    /// the .par2 set to delete once this verify finishes (deleting it earlier would break verification).
    /// </summary>
    public string PendingVolumeCleanupPar2Path { get; set; } = "";
    public bool PendingVolumeCleanupUseRecycleBin { get; set; }

    public QueueTaskState State => _state;

    public string StateKind => _state.ToString();

    public string StatusText => Format(_statusKey, _statusArgs);

    public string StatusIcon => _state switch
    {
        QueueTaskState.Pending => "\uE823",
        QueueTaskState.Running => "\uE895",
        QueueTaskState.Success => "\uE73E",
        QueueTaskState.Warning => "\uE7BA",
        QueueTaskState.Error => "\uE783",
        _ => "\uE711"
    };

    public string KindText => Loc.T(Kind switch
    {
        QueueTaskKind.Create => "L.QKindCreate",
        QueueTaskKind.Verify => "L.QKindVerify",
        _ => "L.QKindRepair"
    });

    public string Detail => _detailKey.Length > 0 ? Format(_detailKey, _detailArgs) : _detailText;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetState(QueueTaskState state, string statusKey, params object?[]? statusArgs)
    {
        _state = state;
        _statusKey = statusKey;
        _statusArgs = statusArgs ?? Array.Empty<object?>();
        Notify(nameof(State));
        Notify(nameof(StateKind));
        Notify(nameof(StatusText));
        Notify(nameof(StatusIcon));
    }

    public void SetDetailText(string text)
    {
        var value = text ?? "";
        if (_detailKey.Length == 0 && _detailText == value)
        {
            return;
        }

        _detailText = value;
        _detailKey = "";
        _detailArgs = Array.Empty<object?>();
        Notify(nameof(Detail));
    }

    public void SetDetailKey(string key, params object?[]? args)
    {
        _detailKey = key;
        _detailArgs = args ?? Array.Empty<object?>();
        Notify(nameof(Detail));
    }

    /// <summary>Re-evaluate localized text after the UI language changes.</summary>
    public void RefreshText()
    {
        Notify(nameof(StatusText));
        Notify(nameof(KindText));
        Notify(nameof(Detail));
    }

    private static string Format(string key, object?[] args) =>
        args.Length == 0 ? Loc.T(key) : Loc.T(key, args);

    private void Notify(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}