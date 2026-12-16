using PrismBolt.Core.Sync;

namespace PrismBolt.Tests;

public sealed class SyncCryptoTests
{
    private const int Iterations = SyncCrypto.MinIterations;

    private static SyncBundle SampleBundle()
    {
        var bundle = new SyncBundle
        {
            DeviceId = "device-a",
            DeviceName = "Laptop",
            Revision = 7,
            CreatedAtUtc = new DateTimeOffset(2025, 4, 5, 6, 7, 8, TimeSpan.Zero),
            SettingsJson = """{"appearance":{"themeMode":"dark"}}""",
        };
        bundle.Spaces.Add(new SyncSpace
        {
            Id = "default",
            Name = "Default",
            Color = "#FFFFFFFF",
            Position = 0,
            CreatedAtUnixMs = 1_700_000_000_000,
        });
        bundle.Spaces.Add(new SyncSpace
        {
            Id = "work",
            Name = "Work",
            Color = "#FF3366FF",
            Position = 1,
            CreatedAtUnixMs = 1_700_000_000_100,
        });
        bundle.Pins.Add(new SyncPin
        {
            SyncId = "pin-1",
            SpaceId = "work",
            Kind = 0,
            Title = "Example",
            Url = "https://example.com/",
            Position = 2,
            CreatedAtUnixMs = 1_700_000_000_200,
        });
        bundle.Bookmarks.Add(new SyncBookmark
        {
            SyncId = "bm-1",
            ParentSyncId = "pin-1",
            Kind = 0,
            Title = "Bookmark",
            Url = "https://bookmark.test/",
            Position = 1,
            CreatedAtUnixMs = 1_700_000_000_300,
            UpdatedAtUnixMs = 1_700_000_000_400,
        });
        bundle.Tabs.Add(new SyncTab
        {
            SpaceId = "work",
            Url = "https://example.com/",
            Title = "Example",
            Position = 0,
        });
        bundle.Deleted.Pins.Add("pin-old");
        return bundle;
    }

    [Fact]
    public void EncryptDecrypt_RoundTripsFullBundle()
    {
        var bundle = SampleBundle();

        var envelope = SyncCrypto.Encrypt(bundle, "correct horse battery staple", "device-a", "Laptop", Iterations);
        var decrypted = SyncCrypto.Decrypt(envelope, "correct horse battery staple");

        Assert.Equal(SyncEnvelope.CurrentVersion, envelope.Version);
        Assert.Equal(SyncEnvelope.KdfName, envelope.Kdf);
        Assert.Equal(SyncEnvelope.CipherName, envelope.Cipher);
        Assert.Equal(Iterations, envelope.Iterations);
        Assert.Equal("device-a", envelope.DeviceId);
        Assert.Equal("Laptop", envelope.DeviceName);

        Assert.Equal(bundle.DeviceId, decrypted.DeviceId);
        Assert.Equal(bundle.DeviceName, decrypted.DeviceName);
        Assert.Equal(bundle.Revision, decrypted.Revision);
        Assert.Equal(bundle.CreatedAtUtc, decrypted.CreatedAtUtc);
        Assert.Equal(bundle.SettingsJson, decrypted.SettingsJson);

        Assert.Equal(2, decrypted.Spaces.Count);
        Assert.Equal("work", decrypted.Spaces[1].Id);
        Assert.Equal("Work", decrypted.Spaces[1].Name);
        Assert.Equal("#FF3366FF", decrypted.Spaces[1].Color);

        var pin = Assert.Single(decrypted.Pins);
        Assert.Equal("pin-1", pin.SyncId);
        Assert.Equal("https://example.com/", pin.Url);
        Assert.Equal(2, pin.Position);

        var bookmark = Assert.Single(decrypted.Bookmarks);
        Assert.Equal("pin-1", bookmark.ParentSyncId);
        Assert.Equal(1_700_000_000_400, bookmark.UpdatedAtUnixMs);

        var tab = Assert.Single(decrypted.Tabs);
        Assert.Equal("work", tab.SpaceId);
        Assert.Equal("https://example.com/", tab.Url);
        Assert.Equal(["pin-old"], decrypted.Deleted.Pins);
    }

    [Fact]
    public void Encrypt_UsesFreshSaltAndNonceEachTime()
    {
        var bundle = SampleBundle();

        var first = SyncCrypto.Encrypt(bundle, "passphrase", iterations: Iterations);
        var second = SyncCrypto.Encrypt(bundle, "passphrase", iterations: Iterations);

        Assert.NotEqual(first.Salt, second.Salt);
        Assert.NotEqual(first.Nonce, second.Nonce);
        Assert.NotEqual(first.Ciphertext, second.Ciphertext);
        Assert.NotEqual(first.Tag, second.Tag);
    }

    [Fact]
    public void Envelope_DoesNotContainPlaintext()
    {
        var bundle = SampleBundle();
        var json = SyncCrypto.EncryptToJson(bundle, "passphrase", iterations: Iterations);

        Assert.DoesNotContain("https://example.com/", json);
        Assert.DoesNotContain("Work", json);
        Assert.DoesNotContain("Bookmark", json);
        Assert.DoesNotContain("passphrase", json);
    }

    [Fact]
    public void Decrypt_WrongPassphrase_Throws()
    {
        var envelope = SyncCrypto.Encrypt(SampleBundle(), "right", iterations: Iterations);

        var ex = Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(envelope, "wrong"));
        Assert.Contains("incorrect", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decrypt_TamperedCiphertextOrTag_Throws()
    {
        var envelope = SyncCrypto.Encrypt(SampleBundle(), "passphrase", iterations: Iterations);

        var tamperedCiphertext = SyncCrypto.Encrypt(SampleBundle(), "passphrase", iterations: Iterations);
        var bytes = Convert.FromBase64String(tamperedCiphertext.Ciphertext);
        bytes[0] ^= 0x01;
        tamperedCiphertext.Ciphertext = Convert.ToBase64String(bytes);
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(tamperedCiphertext, "passphrase"));

        var tamperedTag = SyncCrypto.Encrypt(SampleBundle(), "passphrase", iterations: Iterations);
        var tagBytes = Convert.FromBase64String(tamperedTag.Tag);
        tagBytes[^1] ^= 0xFF;
        tamperedTag.Tag = Convert.ToBase64String(tagBytes);
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(tamperedTag, "passphrase"));

        var tamperedNonce = SyncCrypto.Encrypt(SampleBundle(), "passphrase", iterations: Iterations);
        var nonceBytes = Convert.FromBase64String(tamperedNonce.Nonce);
        nonceBytes[0] ^= 0x40;
        tamperedNonce.Nonce = Convert.ToBase64String(nonceBytes);
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(tamperedNonce, "passphrase"));

        Assert.NotNull(SyncCrypto.Decrypt(envelope, "passphrase"));
    }

    [Fact]
    public void Decrypt_RejectsUnsupportedEnvelopeSettings()
    {
        var original = SyncCrypto.Encrypt(SampleBundle(), "passphrase", iterations: Iterations);

        SyncEnvelope Mutate(Action<SyncEnvelope> change)
        {
            var copy = SyncJson.Deserialize<SyncEnvelope>(SyncJson.Serialize(original))!;
            change(copy);
            return copy;
        }

        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Version = 2), "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Kdf = "scrypt"), "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Cipher = "AES-128-CBC"), "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Iterations = 10_000), "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Iterations = 3_000_000), "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Salt = "not base64!"), "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Salt = Convert.ToBase64String(new byte[4])), "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Nonce = Convert.ToBase64String(new byte[4])), "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.Decrypt(Mutate(e => e.Tag = Convert.ToBase64String(new byte[4])), "passphrase"));
    }

    [Fact]
    public void Encrypt_ClampsIterationsToAllowedRange()
    {
        var low = SyncCrypto.Encrypt(SampleBundle(), "passphrase", iterations: 1);
        Assert.Equal(SyncCrypto.MinIterations, low.Iterations);

        var high = SyncCrypto.Encrypt(SampleBundle(), "passphrase", iterations: int.MaxValue);
        Assert.Equal(SyncCrypto.MaxIterations, high.Iterations);
    }

    [Fact]
    public void DecryptFromJson_RoundTrips_AndRejectsMalformedJson()
    {
        var bundle = SampleBundle();
        var json = SyncCrypto.EncryptToJson(bundle, "passphrase", iterations: Iterations);

        var decrypted = SyncCrypto.DecryptFromJson(json, "passphrase");
        Assert.Equal(bundle.Revision, decrypted.Revision);

        Assert.Throws<SyncCryptoException>(() => SyncCrypto.DecryptFromJson("{not json", "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.DecryptFromJson("null", "passphrase"));
        Assert.Throws<SyncCryptoException>(() => SyncCrypto.DecryptFromJson(string.Empty, "passphrase"));
    }

    [Fact]
    public void Encrypt_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(() => SyncCrypto.Encrypt(null!, "passphrase"));
        Assert.Throws<ArgumentException>(() => SyncCrypto.Encrypt(SampleBundle(), "   "));
        Assert.Throws<ArgumentNullException>(() => SyncCrypto.Decrypt(null!, "passphrase"));
    }
}
