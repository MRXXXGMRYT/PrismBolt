using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Web.WebView2.Core;
using PrismBolt.Core.Models;

namespace PrismBolt.App.ViewModels;

public sealed partial class DownloadItemViewModel : ObservableObject
{
    private readonly CoreWebView2DownloadOperation? _operation;
    private readonly object _persistSync = new();
    private Task _persistChain = Task.CompletedTask;
    private DateTime _lastProgressPersist = DateTime.MinValue;
    private bool _terminalHandled;
    private bool _cancelRequested;

    public MainViewModel Owner { get; }
    public bool IsPrivate { get; }
    public long DatabaseId { get; set; }
    public Guid LocalId { get; } = Guid.NewGuid();

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private string _targetPath = string.Empty;

    [ObservableProperty]
    private long _totalBytes;

    [ObservableProperty]
    private long _receivedBytes;

    [ObservableProperty]
    private DownloadState _state = DownloadState.InProgress;

    public bool IsActive => State == DownloadState.InProgress;
    public bool IsFinished => State != DownloadState.InProgress;
    public bool CanCancel => IsActive && _operation is not null;
    public bool CanOpen => State == DownloadState.Completed && !string.IsNullOrWhiteSpace(TargetPath) && File.Exists(TargetPath);

    public int ProgressPercent
    {
        get
        {
            if (State == DownloadState.Completed)
            {
                return 100;
            }

            if (TotalBytes <= 0)
            {
                return 0;
            }

            return (int)Math.Clamp((ReceivedBytes * 100) / TotalBytes, 0, 100);
        }
    }

    public string StateLabel => State switch
    {
        DownloadState.InProgress => TotalBytes > 0 ? $"{ProgressPercent}%" : "Downloading",
        DownloadState.Completed => "Completed",
        DownloadState.Cancelled => "Cancelled",
        _ => "Failed",
    };

    public string SizeLabel
    {
        get
        {
            if (State == DownloadState.InProgress && TotalBytes > 0)
            {
                return $"{FormatBytes(ReceivedBytes)} / {FormatBytes(TotalBytes)}";
            }

            var bytes = ReceivedBytes > 0 ? ReceivedBytes : TotalBytes;
            return bytes > 0 ? FormatBytes(bytes) : string.Empty;
        }
    }

    public DownloadItemViewModel(MainViewModel owner, CoreWebView2DownloadOperation operation, bool isPrivate)
    {
        Owner = owner;
        IsPrivate = isPrivate;
        _operation = operation;
        _url = operation.Uri ?? string.Empty;
        _targetPath = operation.ResultFilePath ?? string.Empty;
        _fileName = string.IsNullOrWhiteSpace(_targetPath) ? "Download" : Path.GetFileName(_targetPath);
        _totalBytes = ToLong(operation.TotalBytesToReceive);
        _receivedBytes = operation.BytesReceived;

        operation.BytesReceivedChanged += OnBytesReceivedChanged;
        operation.StateChanged += OnStateChanged;

        if (!isPrivate)
        {
            var initial = ToRecord();
            EnqueuePersist(() => Owner.PersistNewDownloadAsync(this, initial));
        }
    }

    public DownloadItemViewModel(MainViewModel owner, DownloadRecord record)
    {
        Owner = owner;
        IsPrivate = false;
        DatabaseId = record.Id;
        _url = record.Url;
        _fileName = string.IsNullOrWhiteSpace(record.FileName)
            ? Path.GetFileName(record.TargetPath)
            : record.FileName;
        _targetPath = record.TargetPath;
        _totalBytes = record.TotalBytes;
        _receivedBytes = record.ReceivedBytes;
        _state = record.State;
    }

    private void EnqueuePersist(Func<Task> action)
    {
        lock (_persistSync)
        {
            var previous = _persistChain;
            _persistChain = RunSequentialAsync(previous, action);
        }
    }

    private static async Task RunSequentialAsync(Task previous, Func<Task> action)
    {
        try
        {
            await previous.ConfigureAwait(true);
        }
        catch
        {
        }

        try
        {
            await action().ConfigureAwait(true);
        }
        catch
        {
        }
    }

    private void OnBytesReceivedChanged(object? sender, object e)
    {
        if (_operation is null || _terminalHandled)
        {
            return;
        }

        TotalBytes = ToLong(_operation.TotalBytesToReceive);
        ReceivedBytes = _operation.BytesReceived;
        RaiseDerived();
        if (!IsPrivate && (DateTime.UtcNow - _lastProgressPersist).TotalMilliseconds >= 350)
        {
            _lastProgressPersist = DateTime.UtcNow;
            EnqueuePersist(() => Owner.PersistDownloadProgressAsync(this));
        }
    }

    private void OnStateChanged(object? sender, object e)
    {
        if (_operation is null || _terminalHandled)
        {
            return;
        }

        TotalBytes = ToLong(_operation.TotalBytesToReceive);
        ReceivedBytes = _operation.BytesReceived;

        if (_operation.State == CoreWebView2DownloadState.Completed)
        {
            _terminalHandled = true;
            State = DownloadState.Completed;
            if (ReceivedBytes <= 0)
            {
                ReceivedBytes = TotalBytes;
            }

            RaiseDerived();
            if (!IsPrivate)
            {
                EnqueuePersist(() => Owner.PersistDownloadCompletedAsync(this, success: true));
            }
        }
        else if (_operation.State == CoreWebView2DownloadState.Interrupted)
        {
            _terminalHandled = true;
            var canceled = _cancelRequested
                || _operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled;
            State = canceled ? DownloadState.Cancelled : DownloadState.Failed;
            RaiseDerived();
            if (!IsPrivate)
            {
                EnqueuePersist(() => Owner.PersistDownloadCompletedAsync(this, success: false));
            }
        }
    }

    public void Cancel()
    {
        if (!IsActive || _operation is null)
        {
            return;
        }

        _cancelRequested = true;
        try
        {
            _operation.Cancel();
        }
        catch
        {
        }
    }

    public void Open()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(TargetPath) && File.Exists(TargetPath))
            {
                Process.Start(new ProcessStartInfo(TargetPath) { UseShellExecute = true });
            }
            else if (!string.IsNullOrWhiteSpace(TargetPath) && Directory.Exists(Path.GetDirectoryName(TargetPath)))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{TargetPath}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Owner.LogDownloadOpenFailure(ex);
        }
    }

    public DownloadRecord ToRecord() => new()
    {
        Id = DatabaseId,
        Url = Url,
        FileName = FileName,
        TargetPath = TargetPath,
        TotalBytes = TotalBytes,
        ReceivedBytes = ReceivedBytes,
        State = State,
        CompletedAt = IsFinished ? DateTimeOffset.UtcNow : null,
    };

    public void RaiseDerived()
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanOpen));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(SizeLabel));
    }

    private static long ToLong(ulong? value) =>
        value.HasValue ? (long)Math.Min(value.Value, (ulong)long.MaxValue) : 0;

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double value = bytes;
        string[] units = ["KB", "MB", "GB", "TB"];
        var index = -1;
        do
        {
            value /= 1024;
            index++;
        }
        while (value >= 1024 && index < units.Length - 1);

        return $"{value:0.#} {units[index]}";
    }
}
