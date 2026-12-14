using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Security;

namespace FalconSoft.SqlDataApi.Tests;

public class ErrorMapperTests
{
    [Fact]
    public void ServiceRefusals_KeepTheirStatusAndCode()
    {
        var error = ErrorMapper.Describe(SqlDataApiException.Forbidden("no"));
        Assert.Equal((403, ErrorCodes.AccessDenied, "no", false), (error.Status, error.Code, error.Message, error.IsUnexpected));
    }

    [Fact]
    public void EngineRefusals_Are403_AndUserErrorsAre400()
    {
        Assert.Equal(403, ErrorMapper.Describe(new SqlAccessDeniedException("free SQL")).Status);
        Assert.Equal(400, ErrorMapper.Describe(new UiFriendlyException("bad table")).Status);
        Assert.Equal(400, ErrorMapper.Describe(new FormatException("bad filter")).Status);
        Assert.Equal(400, ErrorMapper.Describe(new NotSupportedException("not on Sybase")).Status);
    }

    [Fact]
    public void AnUnexpectedException_SaysNothingAboutItself()
    {
        var error = ErrorMapper.Describe(new InvalidOperationException("Object reference at C:\\src\\Secret.cs line 42, server db01.internal"));

        Assert.Equal(500, error.Status);
        Assert.True(error.IsUnexpected);
        Assert.DoesNotContain("db01", error.Message);
        Assert.DoesNotContain("Secret.cs", error.Message);
    }

    [Fact]
    public void AFailureToReachTheDatabase_DoesNotNameIt()
    {
        var error = ErrorMapper.Describe(new Npgsql.NpgsqlException("Failed to connect to 10.1.2.3:5432"));

        Assert.Equal(502, error.Status);
        Assert.Equal(ErrorCodes.DatabaseUnavailable, error.Code);
        Assert.DoesNotContain("10.1.2.3", error.Message);
    }

    [Fact]
    public void Cancellation_IsNotAnError()
    {
        var error = ErrorMapper.Describe(new OperationCanceledException());
        Assert.Equal(499, error.Status);
        Assert.False(error.IsUnexpected);
    }
}
