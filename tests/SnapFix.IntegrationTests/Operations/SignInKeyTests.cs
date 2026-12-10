using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Operations;

/// <summary>
/// Sign-in keys encrypted at rest with a certificate of their own (ADR 0023): no key stays in plain text, and a key that is not
/// encrypted to the current certificate (written before encryption, or under a replaced or lost certificate) is removed at
/// start, which ends its sign-ins.
/// </summary>
public sealed class SignInKeyTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewKeysPath() => Path.Combine(Path.GetTempPath(), $"snapfix-keys-{Guid.NewGuid():N}");

    private WebApplicationFactory<Program> Production(string keysPath, SignInKeyCertificate certificate)
    {
        var settings = IntegrationFixture.ProductionSettings(keysPath, certificate);
        settings["Counter:Enabled"] = "false";
        return new SnapFixApiFactory(fixture.AppConnectionString(), settings).WithWebHostBuilder(b => b.UseEnvironment("Production"));
    }

    /// <summary>As before ADR 0023: persisted keys, in plain text.</summary>
    private SnapFixApiFactory Unencrypted(string keysPath) =>
        new(fixture.AppConnectionString(), new Dictionary<string, string> { ["DataProtection:KeysPath"] = keysPath });

    [Fact]
    public async Task Keys_are_written_encrypted_to_the_certificate_and_sign_ins_survive_a_restart()
    {
        var (keys, certificate) = (NewKeysPath(), SignInKeyCertificate.Create());
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var cookie = await SignInAsync(Production(keys, certificate), shop);

        var files = Directory.GetFiles(keys, "key-*.xml");
        Assert.NotEmpty(files);
        using var loaded = X509CertificateLoader.LoadPkcs12FromFile(certificate.Path, certificate.Password);
        Assert.All(files, file => Assert.True(SignInKeys.IsProtectedBy(file, loaded)));
        Assert.All(files, file => Assert.DoesNotContain("masterKey", File.ReadAllText(file), StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, await ShopStatusAsync(Production(keys, certificate), cookie));
    }

    [Fact]
    public async Task A_key_from_before_encryption_is_removed_at_start_and_its_sign_ins_end()
    {
        var (keys, certificate) = (NewKeysPath(), SignInKeyCertificate.Create());
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var before = await SignInAsync(Unencrypted(keys), shop);
        var plain = Assert.Single(Directory.GetFiles(keys, "key-*.xml"));
        Assert.Contains("masterKey", await File.ReadAllTextAsync(plain, Ct), StringComparison.Ordinal);

        await using var api = Production(keys, certificate);
        var after = await SignInAsync(api, shop, dispose: false);

        Assert.False(File.Exists(plain));
        Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusAsync(api, before, dispose: false));
        Assert.Equal(HttpStatusCode.OK, await ShopStatusAsync(api, after, dispose: false));
        using var loaded = X509CertificateLoader.LoadPkcs12FromFile(certificate.Path, certificate.Password);
        Assert.All(Directory.GetFiles(keys, "key-*.xml"), file => Assert.True(SignInKeys.IsProtectedBy(file, loaded)));
    }

    /// <summary>Renewing the certificate, or replacing a lost one, ends the old keys' sign-ins; the new keys then last.</summary>
    [Fact]
    public async Task A_new_certificate_removes_the_old_certificate_s_keys_and_its_own_sign_ins_last()
    {
        var (keys, old, renewed) = (NewKeysPath(), SignInKeyCertificate.Create(), SignInKeyCertificate.Create());
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var before = await SignInAsync(Production(keys, old), shop);
        var oldFiles = Directory.GetFiles(keys, "key-*.xml");

        await using (var api = Production(keys, renewed))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusAsync(api, before, dispose: false));
        }

        Assert.All(oldFiles, file => Assert.False(File.Exists(file)));
        var after = await SignInAsync(Production(keys, renewed), shop);
        Assert.Equal(HttpStatusCode.OK, await ShopStatusAsync(Production(keys, renewed), after));
    }

    /// <summary>
    /// A rollback to a release from before encryption: it cannot read the encrypted keys, so it signs everyone out and writes a
    /// key in plain text. Upgrading again removes that key, and the encrypted keys from before the rollback serve again.
    /// </summary>
    [Fact]
    public async Task After_a_rollback_to_unencrypted_keys_the_next_start_removes_the_plain_key_again()
    {
        var (keys, certificate) = (NewKeysPath(), SignInKeyCertificate.Create());
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var encrypted = await SignInAsync(Production(keys, certificate), shop);
        var encryptedFiles = Directory.GetFiles(keys, "key-*.xml");

        await using (var rolledBack = Unencrypted(keys))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusAsync(rolledBack, encrypted, dispose: false));
            await SignInAsync(rolledBack, shop, dispose: false);
        }

        var plain = Directory.GetFiles(keys, "key-*.xml").Except(encryptedFiles).ToList();
        Assert.Contains(plain, file => File.ReadAllText(file).Contains("masterKey", StringComparison.Ordinal));
        await using var upgraded = Production(keys, certificate);
        Assert.Equal(HttpStatusCode.OK, await ShopStatusAsync(upgraded, encrypted, dispose: false));
        Assert.All(plain, file => Assert.False(File.Exists(file)));
        Assert.All(encryptedFiles, file => Assert.True(File.Exists(file)));
    }

    [Fact]
    public async Task The_API_does_not_start_with_a_wrong_certificate_password_and_never_shows_it()
    {
        var certificate = SignInKeyCertificate.Create();
        var wrong = certificate with { Password = $"Wrong-{Guid.NewGuid():N}" };
        await using var api = Production(NewKeysPath(), wrong);

        var error = Assert.ThrowsAny<Exception>(() => api.Services).ToString();

        Assert.Contains(SignInKeys.CertificatePasswordKey, error, StringComparison.Ordinal);
        Assert.DoesNotContain(wrong.Password, error, StringComparison.Ordinal);
        Assert.DoesNotContain(certificate.Password, error, StringComparison.Ordinal);
    }

    /// <summary>
    /// A start that fails on the certificate (a wrong password, or the certificate lost) removes nothing: the keys stay as they
    /// were, and once the right certificate is back the sign-ins from before still work.
    /// </summary>
    [Fact]
    public async Task A_start_refused_for_the_certificate_leaves_every_key_as_it_was()
    {
        var (keys, certificate) = (NewKeysPath(), SignInKeyCertificate.Create());
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var cookie = await SignInAsync(Production(keys, certificate), shop);
        var before = Snapshot(keys);

        SignInKeyCertificate[] refused =
        [
            certificate with { Password = $"Wrong-{Guid.NewGuid():N}" },
            certificate with { Path = Path.Combine(Path.GetTempPath(), $"lost-{Guid.NewGuid():N}.pfx") },
        ];
        foreach (var wrong in refused)
        {
            await using var api = Production(keys, wrong);
            Assert.ThrowsAny<Exception>(() => api.Services);
            Assert.Equal(before, Snapshot(keys));
        }

        Assert.Equal(HttpStatusCode.OK, await ShopStatusAsync(Production(keys, certificate), cookie));
    }

    private static Dictionary<string, string> Snapshot(string keys) => Directory.GetFiles(keys)
        .ToDictionary(file => Path.GetFileName(file), file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))));

    [Fact]
    public void A_file_that_is_not_an_encrypted_key_is_not_protected()
    {
        var certificate = SignInKeyCertificate.Create();
        using var loaded = X509CertificateLoader.LoadPkcs12FromFile(certificate.Path, certificate.Password);
        var file = Path.Combine(Path.GetTempPath(), $"key-{Guid.NewGuid():N}.xml");
        var raw = Convert.ToBase64String(loaded.RawData);

        File.WriteAllText(file, "not xml");
        Assert.False(SignInKeys.IsProtectedBy(file, loaded));
        // The certificate named, but a key in plain text beside it.
        File.WriteAllText(file, $"""
            <key><descriptor><encryptedSecret><X509Certificate xmlns="http://www.w3.org/2000/09/xmldsig#">{raw}</X509Certificate></encryptedSecret>
            <masterKey><value>AAAA</value></masterKey></descriptor></key>
            """);
        Assert.False(SignInKeys.IsProtectedBy(file, loaded));
        File.Delete(file);
    }

    private static async Task<string> SignInAsync(WebApplicationFactory<Program> api, TestShop shop, bool dispose = true)
    {
        try
        {
            using var client = new ApiClient(api.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = true,
            }));
            using var login = await client.LoginAsync(shop.OwnerEmail, shop.OwnerPassword, Ct);
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            return login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("snapfix.auth=", StringComparison.Ordinal)).Split(';')[0];
        }
        finally
        {
            if (dispose)
            {
                await api.DisposeAsync();
            }
        }
    }

    private static async Task<HttpStatusCode> ShopStatusAsync(WebApplicationFactory<Program> api, string cookie, bool dispose = true)
    {
        try
        {
            using var client = api.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = false,
            });
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/shop");
            request.Headers.Add("Cookie", cookie);
            using var response = await client.SendAsync(request, Ct);
            return response.StatusCode;
        }
        finally
        {
            if (dispose)
            {
                await api.DisposeAsync();
            }
        }
    }
}
