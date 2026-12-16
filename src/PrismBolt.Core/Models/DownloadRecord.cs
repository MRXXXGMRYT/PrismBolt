namespace PrismBolt.Core.Models;

public enum DownloadState
{
    InProgress = 0,
    Completed = 1,
    Cancelled = 2,
    Failed = 3,
}

public sealed class DownloadRecord
{
    public long Id { get; set; }
    public string Url { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public long ReceivedBytes { get; set; }
    public DownloadState State { get; set; } = DownloadState.InProgress;
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }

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
}
