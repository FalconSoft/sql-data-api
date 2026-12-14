using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Tests;

public class ConnectionStoreTests
{
    private static ConnectionInput Input(string? password = "s3cret-pass") => new()
    {
        Type = ConnectionType.PostgreSql, Server = "pg.internal:5432", Database = "sales", User = "app", Password = password,
    };

    private static ConnectionStore Writable(TempFile file, string? key = null, Action<SqlDataApiOptions>? more = null) =>
        TestSupport.Store(TestSupport.Options(o =>
        {
            o.ConnectionsFile = file.Path;
            o.EncryptionKey = key ?? TestSupport.EncryptionKey;
            more?.Invoke(o);
        }));

    [Fact]
    public void ConfiguredConnections_AreFoundByNameIgnoringCase()
    {
        var store = TestSupport.Store(TestSupport.Options(o => o.Connections["Sales"] = TestSupport.Unreachable()));

        var found = store.Find("sales");

        Assert.NotNull(found);
        Assert.Equal("Sales", found.Name);
        Assert.Equal(ConnectionSource.Configuration, found.Source);
        Assert.Null(store.Find("other"));
        Assert.Null(store.Find(null));
        Assert.False(store.IsWritable);
    }

    [Fact]
    public void WithoutAConnectionsFile_NothingCanBeSaved()
    {
        var store = TestSupport.Store(TestSupport.Options());
        Assert.Equal(409, Assert.Throws<SqlDataApiException>(() => store.Save("x", Input())).Status);
        Assert.Equal(409, Assert.Throws<SqlDataApiException>(() => store.Delete("x")).Status);
    }

    [Fact]
    public void Save_WritesSecretsEncrypted_AndASecondStoreReadsThem()
    {
        using var file = new TempFile();
        var input = Input();
        input.ConnectionString = null;
        Writable(file).Save("sales", input);

        var text = File.ReadAllText(file.Path);
        Assert.DoesNotContain("s3cret-pass", text);
        Assert.Contains(SecretProtector.Prefix, text);

        var reloaded = Writable(file).Find("SALES");
        Assert.NotNull(reloaded);
        Assert.Equal("s3cret-pass", reloaded.Password);
        Assert.Equal(ConnectionSource.Store, reloaded.Source);
    }

    [Fact]
    public void Save_EncryptsAWholeConnectionString()
    {
        using var file = new TempFile();
        Writable(file).Save("raw", new ConnectionInput { Type = ConnectionType.PostgreSql, ConnectionString = "Host=h;Password=in-the-string" });

        Assert.DoesNotContain("in-the-string", File.ReadAllText(file.Path));
        Assert.Equal("Host=h;Password=in-the-string", Writable(file).Find("raw")!.ConnectionString);
    }

    [Fact]
    public void Save_WithoutEncryptionKey_RefusesASecret_AndWritesNothing()
    {
        using var file = new TempFile();
        var store = TestSupport.Store(TestSupport.Options(o => o.ConnectionsFile = file.Path));

        Assert.Equal(409, Assert.Throws<SqlDataApiException>(() => store.Save("sales", Input())).Status);
        Assert.False(File.Exists(file.Path));
    }

    [Fact]
    public void Update_NullPasswordKeepsTheStoredOne_EmptyClearsIt()
    {
        using var file = new TempFile();
        var store = Writable(file);
        store.Save("sales", Input());

        var kept = Input(password: null);
        kept.Database = "sales2";
        store.Save("sales", kept);
        Assert.Equal("s3cret-pass", store.Find("sales")!.Password);
        Assert.Equal("sales2", store.Find("sales")!.Database);

        store.Save("sales", Input(password: ""));
        Assert.Null(store.Find("sales")!.Password);
    }

    [Fact]
    public void GetAll_NeverReturnsDecryptedSecretsOfSavedConnections()
    {
        using var file = new TempFile();
        var store = Writable(file);
        store.Save("sales", Input());

        var listed = Assert.Single(store.GetAll());
        Assert.NotEqual("s3cret-pass", listed.Password);
    }

    [Fact]
    public void AListing_SurvivesAChangedEncryptionKey_ButConnectingDoesNot()
    {
        using var file = new TempFile();
        Writable(file).Save("sales", Input());
        var other = Writable(file, SecretProtector.GenerateKey());

        Assert.Single(other.GetAll());
        Assert.Throws<SqlDataApiException>(() => other.Find("sales"));
    }

    [Fact]
    public void AConfiguredName_CannotBeSavedOrDeleted()
    {
        using var file = new TempFile();
        var store = Writable(file, more: o => o.Connections["fixed"] = TestSupport.Unreachable());

        Assert.Equal(409, Assert.Throws<SqlDataApiException>(() => store.Save("Fixed", Input())).Status);
        Assert.Equal(409, Assert.Throws<SqlDataApiException>(() => store.Delete("fixed")).Status);
    }

    [Fact]
    public void Delete_RemovesTheConnection()
    {
        using var file = new TempFile();
        var store = Writable(file);
        store.Save("sales", Input());

        Assert.True(store.Delete("Sales"));
        Assert.False(store.Delete("sales"));
        Assert.Null(Writable(file).Find("sales"));
    }

    [Fact]
    public void AnonymousAccess_IsCappedAtRead()
    {
        using var file = new TempFile();
        var input = Input();
        input.AnonymousAccess = AccessLevel.Admin;

        Assert.Equal(AccessLevel.Read, Writable(file).Save("open", input).AnonymousAccess);
    }

    [Fact]
    public void ADefinitionThatCannotConnect_IsRefusedBeforeItIsWritten()
    {
        using var file = new TempFile();
        var store = Writable(file);

        Assert.Throws<SqlDataApiException>(() => store.Save("broken", new ConnectionInput { Type = ConnectionType.PostgreSql, Server = "h" }));
        Assert.Empty(store.GetAll());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a/b")]
    [InlineData("../etc")]
    [InlineData("a b")]
    [InlineData("-leading")]
    [InlineData("name?x=1")]
    public void InvalidNames_AreRefused(string name)
    {
        using var file = new TempFile();
        Assert.Equal(400, Assert.Throws<SqlDataApiException>(() => Writable(file).Save(name, Input())).Status);
    }

    [Fact]
    public void AnInvalidConfiguredName_FailsTheStart()
    {
        Assert.Throws<SqlDataApiException>(() =>
            TestSupport.Store(TestSupport.Options(o => o.Connections["bad name"] = TestSupport.Unreachable())));
    }
}
