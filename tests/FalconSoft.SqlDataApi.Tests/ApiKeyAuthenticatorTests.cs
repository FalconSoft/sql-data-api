using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Tests;

public class ApiKeyAuthenticatorTests
{
    [Fact]
    public void GeneratedKeys_AreLongAndDifferent()
    {
        var a = ApiKeyAuthenticator.GenerateKey();
        var b = ApiKeyAuthenticator.GenerateKey();

        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 40);
        Assert.Matches("^[A-Za-z0-9_-]+$", a);
    }

    [Fact]
    public void PlainKey_Authenticates()
    {
        var key = ApiKeyAuthenticator.GenerateKey();
        var authenticator = new ApiKeyAuthenticator(TestSupport.Options(o =>
            o.ApiKeys.Add(new ApiKeyOptions { Name = "reader", Key = key, DefaultAccess = AccessLevel.Read })));

        var caller = authenticator.Authenticate(key);

        Assert.NotNull(caller);
        Assert.Equal("reader", caller.Name);
        Assert.False(caller.IsAnonymous);
    }

    [Fact]
    public void HashedKey_Authenticates_AndTheHashItselfDoesNot()
    {
        var key = ApiKeyAuthenticator.GenerateKey();
        var hash = ApiKeyAuthenticator.HashKey(key);
        var authenticator = new ApiKeyAuthenticator(TestSupport.Options(o =>
            o.ApiKeys.Add(new ApiKeyOptions { Name = "hashed", KeyHash = hash })));

        Assert.NotNull(authenticator.Authenticate(key));
        Assert.Null(authenticator.Authenticate(hash));
        Assert.Null(authenticator.Authenticate(hash[ApiKeyAuthenticator.HashPrefix.Length..]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-key-wrong-key-wrong-key")]
    public void UnknownKey_IsNobody(string? presented)
    {
        var authenticator = new ApiKeyAuthenticator(TestSupport.Options(o =>
            o.ApiKeys.Add(new ApiKeyOptions { Name = "a", Key = ApiKeyAuthenticator.GenerateKey() })));

        Assert.Null(authenticator.Authenticate(presented));
    }

    [Fact]
    public void NoKeysConfigured_NobodyAuthenticates()
    {
        Assert.Null(new ApiKeyAuthenticator(TestSupport.Options()).Authenticate("anything-anything-anything"));
    }

    [Fact]
    public void ShortKey_IsRefusedAtStartup()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new ApiKeyAuthenticator(TestSupport.Options(o =>
            o.ApiKeys.Add(new ApiKeyOptions { Name = "weak", Key = "password" }))));

        Assert.Contains("weak", ex.Message);
        Assert.DoesNotContain("password", ex.Message);
    }

    [Fact]
    public void KeyAndHashTogether_OrNeither_IsRefused()
    {
        var key = ApiKeyAuthenticator.GenerateKey();
        Assert.Throws<InvalidOperationException>(() => new ApiKeyAuthenticator(TestSupport.Options(o =>
            o.ApiKeys.Add(new ApiKeyOptions { Key = key, KeyHash = ApiKeyAuthenticator.HashKey(key) }))));
        Assert.Throws<InvalidOperationException>(() => new ApiKeyAuthenticator(TestSupport.Options(o =>
            o.ApiKeys.Add(new ApiKeyOptions { Name = "empty" }))));
    }

    [Theory]
    [InlineData("md5:abc")]
    [InlineData("sha256:xyz")]
    [InlineData("sha256:abcd")]
    public void MalformedHash_IsRefused(string hash)
    {
        Assert.Throws<InvalidOperationException>(() => new ApiKeyAuthenticator(TestSupport.Options(o =>
            o.ApiKeys.Add(new ApiKeyOptions { KeyHash = hash }))));
    }
}
