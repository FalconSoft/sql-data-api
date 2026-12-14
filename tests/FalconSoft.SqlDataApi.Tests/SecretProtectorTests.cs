using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Tests;

public class SecretProtectorTests
{
    private static SecretProtector Create() => new(SecretProtector.GenerateKey());

    [Fact]
    public void RoundTrip_ReturnsThePlainSecret()
    {
        var protector = Create();
        var stored = protector.Protect("p@ss word ü");

        Assert.StartsWith(SecretProtector.Prefix, stored);
        Assert.DoesNotContain("p@ss", stored);
        Assert.Equal("p@ss word ü", protector.Unprotect(stored));
    }

    [Fact]
    public void Protect_UsesAFreshNonceEveryTime()
    {
        var protector = Create();
        Assert.NotEqual(protector.Protect("same"), protector.Protect("same"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Protect_EmptySecret_StoresNothing(string? secret)
    {
        Assert.Null(Create().Protect(secret));
    }

    [Fact]
    public void Protect_AlreadyProtectedValue_IsLeftAlone()
    {
        var protector = Create();
        var stored = protector.Protect("secret");
        Assert.Equal(stored, protector.Protect(stored));
    }

    [Fact]
    public void Unprotect_PlainText_PassesThrough()
    {
        Assert.Equal("typed by hand", Create().Unprotect("typed by hand"));
    }

    [Fact]
    public void Unprotect_WithAnotherKey_IsRefused()
    {
        var stored = Create().Protect("secret");
        var ex = Assert.Throws<SqlDataApiException>(() => Create().Unprotect(stored));
        Assert.Equal(409, ex.Status);
        Assert.DoesNotContain("secret", ex.Message.Replace("connection secret", ""));
    }

    [Fact]
    public void Unprotect_TamperedValue_IsRefused()
    {
        var protector = Create();
        var stored = protector.Protect("secret")!;
        var bytes = Convert.FromBase64String(stored[SecretProtector.Prefix.Length..]);
        bytes[^1] ^= 0x01;
        var tampered = SecretProtector.Prefix + Convert.ToBase64String(bytes);

        Assert.Throws<SqlDataApiException>(() => protector.Unprotect(tampered));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void WithoutKey_NeverStoresPlainText(string? key)
    {
        var protector = new SecretProtector(key);

        Assert.False(protector.Enabled);
        Assert.Throws<SqlDataApiException>(() => protector.Protect("secret"));
        Assert.Throws<SqlDataApiException>(() => protector.Unprotect(Create().Protect("secret")));
    }

    [Theory]
    [InlineData("not base64 !!")]
    [InlineData("c2hvcnQ=")]
    public void Constructor_RejectsAKeyOfTheWrongShape(string key)
    {
        Assert.Throws<ArgumentException>(() => new SecretProtector(key));
    }
}
