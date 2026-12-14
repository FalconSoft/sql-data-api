using FalconSoft.SqlData.Models;
using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Tests;

/// <summary>
/// The rules every transport relies on. The connection used here cannot be reached, so a test that expects a
/// refusal also proves the refusal comes before the database is touched.
/// </summary>
public class ServiceAuthorizationTests
{
    private const string Db = "sales";
    private static readonly CancellationToken None = CancellationToken.None;

    private static SqlDataApiService Service(AccessLevel anonymous = AccessLevel.None) =>
        TestSupport.Service(TestSupport.Options(o => o.Connections[Db] = TestSupport.Unreachable(anonymous)));

    private static async Task<SqlDataApiException> Refused(Func<Task> action) =>
        await Assert.ThrowsAsync<SqlDataApiException>(action);

    private static FilterRequestObject Filter => new() { FilterString = "id = 1" };

    [Fact]
    public async Task Anonymous_IsAskedForAKey()
    {
        var ex = await Refused(() => Service().Query(Caller.Anonymous, Db, "t", new(), QueryResult.ResultTypes.Table, None));
        Assert.Equal(401, ex.Status);
    }

    [Fact]
    public async Task AKeyWithoutAccess_CannotTellTheConnectionExists()
    {
        var caller = TestSupport.Key();
        var existing = await Refused(() => Service().Query(caller, Db, "t", new(), QueryResult.ResultTypes.Table, None));
        var missing = await Refused(() => Service().Query(caller, "no-such", "t", new(), QueryResult.ResultTypes.Table, None));

        Assert.Equal(404, existing.Status);
        Assert.Equal(404, missing.Status);
        Assert.Equal(existing.Code, missing.Code);
    }

    [Fact]
    public async Task ReadKey_CannotWrite()
    {
        var service = Service();
        var reader = TestSupport.Key(AccessLevel.Read);

        Assert.Equal(403, (await Refused(() => service.Save(reader, Db, "t", new SaveDataDto(), None))).Status);
        Assert.Equal(403, (await Refused(() => service.Append(reader, Db, "t", new AppendDataDto(), None))).Status);
        Assert.Equal(403, (await Refused(() => service.BulkInsert(reader, Db, "t", new AppendDataDto(), None))).Status);
        Assert.Equal(403, (await Refused(() => service.SaveItem(reader, Db, "t", new Dictionary<string, object>(), None))).Status);
        Assert.Equal(403, (await Refused(() => service.Delete(reader, Db, "t", Filter, None))).Status);
        Assert.Equal(403, (await Refused(() => service.Update(reader, Db, "t",
            new UpdateTableRequestDto { Filter = Filter, UpdateProperties = new() { ["a"] = 1 } }, None))).Status);
    }

    [Fact]
    public async Task ReadKey_CannotCallAProcedure_AndWriteKey_CannotRunSql()
    {
        var service = Service();

        var procedure = await Refused(() => service.Execute(TestSupport.Key(AccessLevel.Read), Db,
            new ExecuteDto { Sql = "dbo.DoSomething" }, QueryResult.ResultTypes.Table, None));
        var sql = await Refused(() => service.Execute(TestSupport.Key(AccessLevel.Write), Db,
            new ExecuteDto { Sql = "select 1" }, QueryResult.ResultTypes.Table, None));
        var script = await Refused(() => service.ExecuteScript(TestSupport.Key(AccessLevel.Write), Db,
            new ExecuteScriptDto { Sql = "select 1" }, QueryResult.ResultTypes.Table, None));

        Assert.Equal(403, procedure.Status);
        Assert.Equal(403, sql.Status);
        Assert.Equal(403, script.Status);
    }

    [Fact]
    public async Task OnlyAdmin_ChangesTheSchema()
    {
        var service = Service();
        var writer = TestSupport.Key(AccessLevel.Write);
        var view = new DbObjectInfo { ObjectType = DataObjectTypes.View, SchemaName = "dbo", ObjectName = "v", SqlText = "select 1 a" };

        Assert.Equal(403, (await Refused(() => service.SaveDbObject(writer, Db, "dbo.v", view))).Status);
        Assert.Equal(403, (await Refused(() => service.DeleteDbObject(writer, Db, "dbo.v"))).Status);
        Assert.Equal(403, (await Refused(() => service.SaveTableIndexes(writer, Db, "dbo.t", new TableIndexesChanges()))).Status);
        Assert.Equal(403, (await Refused(() => service.SaveTableRelationships(writer, Db, "dbo.t", new TableRelationshipsChanges()))).Status);
    }

    [Fact]
    public async Task AnonymousRead_StaysRead()
    {
        var service = Service(AccessLevel.Read);

        var write = await Refused(() => service.Delete(Caller.Anonymous, Db, "t", Filter, None));
        var sql = await Refused(() => service.Execute(Caller.Anonymous, Db, new ExecuteDto { Sql = "select 1" }, QueryResult.ResultTypes.Table, None));

        Assert.Equal(403, write.Status);
        Assert.Equal(403, sql.Status);
    }

    [Fact]
    public async Task DeleteAndUpdate_NeedAFilter()
    {
        var service = Service();
        var writer = TestSupport.Key(AccessLevel.Write);

        Assert.Equal(400, (await Refused(() => service.Delete(writer, Db, "t", new FilterRequestObject(), None))).Status);
        Assert.Equal(400, (await Refused(() => service.Update(writer, Db, "t",
            new UpdateTableRequestDto { UpdateProperties = new() { ["a"] = 1 } }, None))).Status);
        Assert.Equal(400, (await Refused(() => service.Update(writer, Db, "t", new UpdateTableRequestDto { Filter = Filter }, None))).Status);
    }

    [Fact]
    public async Task Execute_RefusesOtherCommandTypes_AndEmptySql()
    {
        var service = Service();
        var admin = TestSupport.Key(AccessLevel.Admin);

        Assert.Equal(400, (await Refused(() => service.Execute(admin, Db,
            new ExecuteDto { Sql = "t", CommandType = System.Data.CommandType.TableDirect }, QueryResult.ResultTypes.Table, None))).Status);
        Assert.Equal(400, (await Refused(() => service.Execute(admin, Db, new ExecuteDto { Sql = " " }, QueryResult.ResultTypes.Table, None))).Status);
    }

    [Fact]
    public void ListConnections_ShowsOnlyWhatTheCallerCanUse()
    {
        var service = TestSupport.Service(TestSupport.Options(o =>
        {
            o.Connections["private"] = TestSupport.Unreachable();
            o.Connections["public"] = TestSupport.Unreachable(AccessLevel.Read);
        }));

        Assert.Equal(["public"], service.ListConnections(Caller.Anonymous).Select(c => c.Name));
        Assert.Equal(["private", "public"], service.ListConnections(TestSupport.Key(AccessLevel.Write)).Select(c => c.Name));
        Assert.Equal(["private", "public"], service.ListConnections(TestSupport.Key(manage: true)).Select(c => c.Name));
        Assert.Equal(AccessLevel.None, service.ListConnections(TestSupport.Key(manage: true))[0].Access);
    }

    [Fact]
    public void ListConnections_AnonymousWithNothingPublic_IsAskedForAKey()
    {
        var ex = Assert.Throws<SqlDataApiException>(() => Service().ListConnections(Caller.Anonymous));
        Assert.Equal(401, ex.Status);
    }

    [Fact]
    public void ManagingConnections_NeedsTheFlag_WhateverTheDataAccess()
    {
        var service = Service();
        var admin = TestSupport.Key(AccessLevel.Admin);

        Assert.Equal(403, Assert.Throws<SqlDataApiException>(() => service.GetConnection(admin, Db)).Status);
        Assert.Equal(403, Assert.Throws<SqlDataApiException>(() => service.SaveConnection(admin, "new", new ConnectionInput())).Status);
        Assert.Equal(403, Assert.Throws<SqlDataApiException>(() => service.DeleteConnection(admin, Db)).Status);
        Assert.Equal(401, Assert.Throws<SqlDataApiException>(() => service.GetConnection(Caller.Anonymous, Db)).Status);
    }

    [Fact]
    public void ConnectionDetails_NeverCarrySecrets()
    {
        var service = TestSupport.Service(TestSupport.Options(o =>
        {
            var c = TestSupport.Unreachable();
            c.Password = "the-password";
            o.Connections[Db] = c;
        }));

        var details = service.GetConnection(TestSupport.Key(manage: true), Db);
        var json = System.Text.Json.JsonSerializer.Serialize(details);

        Assert.True(details.HasPassword);
        Assert.DoesNotContain("the-password", json);
    }

    [Fact]
    public async Task TestConnection_OfUnsavedSettings_NeedsAManager()
    {
        var ex = await Refused(() => Service().TestConnection(TestSupport.Key(AccessLevel.Admin), Db, new ConnectionInput(), None));
        Assert.Equal(403, ex.Status);
    }

    [Theory]
    [InlineData("fields,primaryKeys", new[] { TableLoadingOptions.Fields, TableLoadingOptions.PrimaryKeys })]
    [InlineData(" SqlText , parameters,params ", new[] { TableLoadingOptions.SqlText, TableLoadingOptions.Params })]
    [InlineData("", new TableLoadingOptions[0])]
    public void LoadingOptions_AreParsed(string text, TableLoadingOptions[] expected)
    {
        Assert.Equal(expected, SqlDataApiService.ParseLoadingOptions(text));
    }

    [Fact]
    public void UnknownLoadingOption_IsRefused()
    {
        Assert.Equal(400, Assert.Throws<SqlDataApiException>(() => SqlDataApiService.ParseLoadingOptions("fields,everything")).Status);
    }
}
