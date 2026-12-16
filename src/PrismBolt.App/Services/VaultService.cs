using System.IO;
using System.Security.Cryptography;
using System.Windows.Threading;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;
using PrismBolt.Data;
using Windows.Security.Credentials.UI;

namespace PrismBolt.App.Services;

public enum HelloAvailability
{
    Available,
    DeviceNotPresent,
    NotConfiguredForUser,
    DisabledByPolicy,
    DeviceBusy,
    Unknown,
}

public sealed record VaultUnlockResult(bool Success, string Message);

/// <summary>
/// Owns the SQLCipher password vault for the active profile. The random database key is
/// wrapped with DPAPI (CurrentUser); Windows Hello is used as a session gate when it is
/// configured. Keys never leave this class and are never logged. The vault auto-locks
/// after the configured idle period.
/// </summary>
public sealed class VaultService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly ProfileService _profiles;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;
    private readonly DispatcherTimer _autoLockTimer;

    private VaultDatabase? _database;
    private PasswordRepository? _passwords;
    private DateTimeOffset _lastActivity = DateTimeOffset.UtcNow;
    private bool _disposed;

    public event EventHandler? LockStateChanged;

    public VaultService(
        AppPaths paths,
        ProfileService profiles,
        ProfileDataService data,
        SettingsService settings,
        FileLogger log)
    {
        _paths = paths;
        _profiles = profiles;
        _settings = settings;
        _log = log;

        // The vault is per-profile; switching profiles must never leave the previous
        // profile's repository reachable.
        data.ProfileSwitched += (_, _) => Lock();

        _autoLockTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(30),
        };
        _autoLockTimer.Tick += (_, _) => CheckAutoLock();
        _autoLockTimer.Start();
    }

    public bool IsUnlocked => _passwords is not null;

    public PasswordRepository? Passwords => _passwords;

    public string DatabasePath => _paths.VaultDatabaseFile(_profiles.ActiveProfileId);

    private string KeyPath => Path.Combine(_paths.ProfileDirectory(_profiles.ActiveProfileId), "vault.key");

    public async Task<HelloAvailability> CheckHelloAsync()
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            return availability switch
            {
                UserConsentVerifierAvailability.Available => HelloAvailability.Available,
                UserConsentVerifierAvailability.DeviceNotPresent => HelloAvailability.DeviceNotPresent,
                UserConsentVerifierAvailability.NotConfiguredForUser => HelloAvailability.NotConfiguredForUser,
                UserConsentVerifierAvailability.DisabledByPolicy => HelloAvailability.DisabledByPolicy,
                UserConsentVerifierAvailability.DeviceBusy => HelloAvailability.DeviceBusy,
                _ => HelloAvailability.Unknown,
            };
        }
        catch (Exception ex)
        {
            _log.Warn($"Windows Hello availability check failed: {ex.Message}");
            return HelloAvailability.Unknown;
        }
    }

    public async Task<bool> VerifyWithHelloAsync(string message)
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            if (availability != UserConsentVerifierAvailability.Available)
            {
                return false;
            }

            var result = await UserConsentVerifier.RequestVerificationAsync(message);
            return result == UserConsentVerificationResult.Verified;
        }
        catch (Exception ex)
        {
            _log.Warn($"Windows Hello verification failed: {ex.Message}");
            return false;
        }
    }

    public async Task<VaultUnlockResult> UnlockAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed)
        {
            return new VaultUnlockResult(false, "The application is closing.");
        }

        if (IsUnlocked)
        {
            Touch();
            return new VaultUnlockResult(true, string.Empty);
        }

        var settings = _settings.Current.Vault;
        var hello = await CheckHelloAsync().ConfigureAwait(true);
        var usedHello = false;

        if (settings.RequireHelloOnUnlock && hello == HelloAvailability.Available)
        {
            var verified = await VerifyWithHelloAsync("Unlock PrismBolt passwords").ConfigureAwait(true);
            if (!verified)
            {
                return new VaultUnlockResult(false, "Windows Hello verification was not completed.");
            }

            usedHello = true;
        }

        try
        {
            var key = LoadOrCreateKey(createWhenMissing: !File.Exists(DatabasePath));
            var database = new VaultDatabase(DatabasePath, key);
            _database = database;
            _passwords = new PasswordRepository(database);
            _lastActivity = DateTimeOffset.UtcNow;
            LockStateChanged?.Invoke(this, EventArgs.Empty);
            _log.Info("Password vault unlocked");

            return new VaultUnlockResult(
                true,
                usedHello
                    ? string.Empty
                    : hello == HelloAvailability.Available
                        ? string.Empty
                        : "Windows Hello isn't available on this device; the vault was unlocked with your Windows account.");
        }
        catch (Exception ex)
        {
            _log.Warn($"Vault unlock failed: {ex.Message}");
            return new VaultUnlockResult(false, "The password vault could not be unlocked. If the key file was lost, stored passwords cannot be recovered.");
        }
    }

    private byte[] LoadOrCreateKey(bool createWhenMissing)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);

        if (File.Exists(KeyPath))
        {
            var protectedBytes = File.ReadAllBytes(KeyPath);
            if (protectedBytes.Length > 0)
            {
                var key = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
                if (key.Length is not (16 or 24 or 32))
                {
                    throw new InvalidOperationException("The stored vault key has an invalid length.");
                }

                return key;
            }
        }

        if (!createWhenMissing)
        {
            // An existing vault without a readable key cannot be opened; creating a new key
            // would silently orphan the existing passwords.
            throw new InvalidOperationException("The vault key file is missing.");
        }

        var fresh = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(KeyPath, ProtectedData.Protect(fresh, null, DataProtectionScope.CurrentUser));
        return fresh;
    }

    public void Lock()
    {
        if (_passwords is null && _database is null)
        {
            return;
        }

        var database = _database;
        _passwords = null;
        _database = null;
        try
        {
            database?.Dispose();
        }
        catch (Exception ex)
        {
            _log.Warn($"Vault lock cleanup failed: {ex.Message}");
        }

        LockStateChanged?.Invoke(this, EventArgs.Empty);
        _log.Info("Password vault locked");
    }

    public void Touch() => _lastActivity = DateTimeOffset.UtcNow;

    private void CheckAutoLock()
    {
        if (_disposed || !IsUnlocked)
        {
            return;
        }

        var minutes = Math.Clamp(_settings.Current.Vault.AutoLockMinutes, 0, 24 * 60);
        if (minutes <= 0)
        {
            return;
        }

        if (DateTimeOffset.UtcNow - _lastActivity >= TimeSpan.FromMinutes(minutes))
        {
            Lock();
        }
    }

    public async Task<VaultUnlockResult> SaveLoginAsync(PasswordEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!IsUnlocked)
        {
            var unlock = await UnlockAsync().ConfigureAwait(true);
            if (!unlock.Success)
            {
                return unlock;
            }
        }

        try
        {
            await Passwords!.UpsertAsync(entry).ConfigureAwait(true);
            Touch();
            _log.Info($"Saved login for {entry.Origin}");
            return new VaultUnlockResult(true, "Password saved.");
        }
        catch (Exception ex)
        {
            _log.Warn($"Saving a login failed: {ex.Message}");
            return new VaultUnlockResult(false, "The password could not be saved.");
        }
    }

    public async Task<bool> VerifyBeforeFillAsync()
    {
        if (!_settings.Current.Vault.RequireHelloBeforeFill)
        {
            return true;
        }

        var hello = await CheckHelloAsync().ConfigureAwait(true);
        if (hello != HelloAvailability.Available)
        {
            // There is nothing to verify with. Filling still requires the user gesture
            // that triggered this call, so proceed and let the UI note the limitation.
            return true;
        }

        var verified = await VerifyWithHelloAsync("Confirm filling this password").ConfigureAwait(true);
        if (verified)
        {
            Touch();
        }

        return verified;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _autoLockTimer.Stop();
        Lock();
    }
}
