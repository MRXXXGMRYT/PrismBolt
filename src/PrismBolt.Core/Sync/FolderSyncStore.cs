using System.IO;
using System.Text;

namespace PrismBolt.Core.Sync;

/// <summary>Reads and writes the encrypted bundle inside a user-chosen folder.</summary>
public static class FolderSyncStore
{
    public const string BundleFileName = "prismbolt-sync.bundle";
    public const string BackupSuffix = ".bak";

    public static string BundlePath(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        return Path.Combine(Path.GetFullPath(folderPath), BundleFileName);
    }

    public static bool Exists(string folderPath) => File.Exists(BundlePath(folderPath));

    public static string? TryRead(string folderPath)
    {
        try
        {
            var path = BundlePath(folderPath);
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SyncCryptoException("The sync bundle could not be read: " + ex.Message, ex);
        }
    }

    public static void Write(string folderPath, string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        try
        {
            Directory.CreateDirectory(folderPath);
            var path = BundlePath(folderPath);
            if (File.Exists(path))
            {
                try
                {
                    File.Copy(path, path + BackupSuffix, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A backup is best effort; the atomic replace below is the real write.
                }
            }

            var temp = path + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SyncCryptoException("The sync bundle could not be written: " + ex.Message, ex);
        }
    }

    public static string GetFolderStatus(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return "Choose a folder shared by your devices (for example your Google Drive or Dropbox folder).";
        }

        try
        {
            if (!Directory.Exists(folderPath))
            {
                return "The sync folder does not exist yet. It will be created on the first sync.";
            }

            var path = BundlePath(folderPath);
            if (!File.Exists(path))
            {
                return "The folder is ready. The first sync creates an encrypted bundle here.";
            }

            var info = new FileInfo(path);
            return $"Encrypted bundle found ({info.Length:N0} bytes, updated {info.LastWriteTimeUtc:yyyy-MM-dd HH:mm} UTC).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The sync folder cannot be read: " + ex.Message;
        }
    }
}

/// <summary>
/// Placeholder for the deferred Google Drive API provider. Folder sync pointed at the
/// Google Drive desktop folder is the supported v1.0.0 path; this type keeps the provider
/// boundary explicit so the API can be added later without reshaping the sync engine.
/// </summary>
public sealed class GoogleDriveSyncProvider
{
    public string Id => "google-drive-api";

    public string DisplayName => "Google Drive API";

    public bool IsWired => false;

    public string StatusMessage =>
        "Google Drive API sync is not wired in v1.0.0. Point Folder sync at your Google Drive desktop folder instead.";
}
