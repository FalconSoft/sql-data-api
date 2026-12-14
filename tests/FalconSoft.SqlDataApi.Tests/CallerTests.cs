using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Tests;

public class CallerTests
{
    private static ConnectionDefinition Connection(string name, AccessLevel anonymous = AccessLevel.None) =>
        new() { Name = name, AnonymousAccess = anonymous };

    [Fact]
    public void Anonymous_ReachesOnlyConnectionsThatAllowIt_AndOnlyToRead()
    {
        Assert.Equal(AccessLevel.None, Caller.Anonymous.GetAccess(Connection("private")));
        Assert.Equal(AccessLevel.Read, Caller.Anonymous.GetAccess(Connection("public", AccessLevel.Read)));
        // A configuration that asks for more is capped: nobody writes without a key.
        Assert.Equal(AccessLevel.Read, Caller.Anonymous.GetAccess(Connection("mistake", AccessLevel.Admin)));
        Assert.False(Caller.Anonymous.CanManageConnections);
    }

    [Fact]
    public void Key_UsesItsEntryForTheConnection_ElseItsDefault()
    {
        var caller = TestSupport.Key(AccessLevel.Read, false, ("sales", AccessLevel.Write), ("hr", AccessLevel.None));

        Assert.Equal(AccessLevel.Write, caller.GetAccess(Connection("SALES")));
        Assert.Equal(AccessLevel.Read, caller.GetAccess(Connection("other")));
        // An entry wins over the default also when it is lower.
        Assert.Equal(AccessLevel.None, caller.GetAccess(Connection("hr")));
    }

    [Fact]
    public void Key_NeverGetsLessThanAnAnonymousCaller()
    {
        var caller = TestSupport.Key(AccessLevel.None);
        Assert.Equal(AccessLevel.Read, caller.GetAccess(Connection("public", AccessLevel.Read)));
    }

    [Fact]
    public void KeyWithoutGrants_ReachesNothing()
    {
        Assert.Equal(AccessLevel.None, TestSupport.Key().GetAccess(Connection("any")));
    }
}
