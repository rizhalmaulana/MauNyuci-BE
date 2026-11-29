using Hangfire;
using Hangfire.Dashboard;
using MauNyuci.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using System.Net;
using System.Text;

namespace MauNyuci.Tests.Security;

public class HangfireAuthFilterTests
{
    private static DashboardContext CreateDashboardContext(DefaultHttpContext httpContext)
    {
        httpContext.RequestServices = new ServiceCollection().BuildServiceProvider();
        var storageMock = new Mock<JobStorage>();
        var options = new DashboardOptions { IgnoreAntiforgeryToken = true };
        return new AspNetCoreDashboardContext(storageMock.Object, options, httpContext);
    }

    private static IHostEnvironment CreateEnvironment(string envName)
    {
        var mock = new Mock<IHostEnvironment>();
        mock.Setup(e => e.EnvironmentName).Returns(envName);
        return mock.Object;
    }

    [Fact]
    public void Authorize_DevelopmentLoopback_ShouldAllow()
    {
        var config = new ConfigurationBuilder().Build();
        var filter = new HangfireAuthFilter(config, CreateEnvironment(Environments.Development));

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Loopback;

        var result = filter.Authorize(CreateDashboardContext(httpContext));
        Assert.True(result);
    }

    [Fact]
    public void Authorize_ProductionWithoutConfiguredCredentials_ShouldFailClosed()
    {
        var config = new ConfigurationBuilder().Build();
        var filter = new HangfireAuthFilter(config, CreateEnvironment(Environments.Production));

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");

        var result = filter.Authorize(CreateDashboardContext(httpContext));
        Assert.False(result);
    }

    [Fact]
    public void Authorize_ProductionWithWrongCredentials_ShouldRejectAndChallenge()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Hangfire:DashboardUsername"] = "opsadmin",
                ["Hangfire:DashboardPassword"] = "SuperStrongPass!"
            })
            .Build();

        var filter = new HangfireAuthFilter(config, CreateEnvironment(Environments.Production));

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        var wrongCreds = Convert.ToBase64String(Encoding.UTF8.GetBytes("opsadmin:WrongPass"));
        httpContext.Request.Headers.Authorization = $"Basic {wrongCreds}";

        var result = filter.Authorize(CreateDashboardContext(httpContext));
        Assert.False(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, httpContext.Response.StatusCode);
    }

    [Fact]
    public void Authorize_ProductionWithValidBasicAuth_ShouldAllow()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Hangfire:DashboardUsername"] = "opsadmin",
                ["Hangfire:DashboardPassword"] = "SuperStrongPass!"
            })
            .Build();

        var filter = new HangfireAuthFilter(config, CreateEnvironment(Environments.Production));

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        var validCreds = Convert.ToBase64String(Encoding.UTF8.GetBytes("opsadmin:SuperStrongPass!"));
        httpContext.Request.Headers.Authorization = $"Basic {validCreds}";

        var result = filter.Authorize(CreateDashboardContext(httpContext));
        Assert.True(result);
    }
}
