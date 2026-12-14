using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;
using Microsoft.Extensions.DependencyInjection;

namespace FalconSoft.SqlDataApi;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the service layer. The host binds <see cref="SqlDataApiOptions"/> itself
    /// (<c>services.Configure&lt;SqlDataApiOptions&gt;(configuration.GetSection(SqlDataApiOptions.SectionName))</c>).
    /// </summary>
    public static IServiceCollection AddSqlDataApi(this IServiceCollection services)
    {
        services.AddOptions<SqlDataApiOptions>();
        services.AddSingleton<SecretProtector>();
        services.AddSingleton<ConnectionStore>();
        services.AddSingleton<ApiKeyAuthenticator>();
        services.AddSingleton<SqlDataApiService>();
        return services;
    }
}
