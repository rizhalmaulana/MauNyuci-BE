using MauNyuci.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace MauNyuci.Tests.Security;

public class ExceptionHandlingMiddlewareTests
{
    private static IHostEnvironment CreateEnvironment(string envName)
    {
        var mock = new Mock<IHostEnvironment>();
        mock.Setup(e => e.EnvironmentName).Returns(envName);
        return mock.Object;
    }

    [Fact]
    public async Task Production_ShouldNotLeakSqlInnerExceptionDetails()
    {
        var logger = new Mock<ILogger<ExceptionHandlingMiddleware>>();
        var middleware = new ExceptionHandlingMiddleware(
            next: _ => throw new DbUpdateException("Save failed", new Exception("duplicate key value violates unique constraint \"IX_User_Email\"")),
            logger: logger.Object,
            environment: CreateEnvironment(Environments.Production));

        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(httpContext);

        httpContext.Response.Body.Position = 0;
        var body = await new StreamReader(httpContext.Response.Body).ReadToEndAsync();

        Assert.Equal(StatusCodes.Status400BadRequest, httpContext.Response.StatusCode);
        Assert.Contains("Data sudah ada", body);
        Assert.DoesNotContain("IX_User_Email", body);
    }

    [Fact]
    public async Task Development_ShouldIncludeDatabaseInnerExceptionDetail()
    {
        var logger = new Mock<ILogger<ExceptionHandlingMiddleware>>();
        var middleware = new ExceptionHandlingMiddleware(
            next: _ => throw new DbUpdateException("Save failed", new Exception("duplicate key value violates unique constraint \"IX_User_Email\"")),
            logger: logger.Object,
            environment: CreateEnvironment(Environments.Development));

        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(httpContext);

        httpContext.Response.Body.Position = 0;
        var body = await new StreamReader(httpContext.Response.Body).ReadToEndAsync();

        Assert.Equal(StatusCodes.Status400BadRequest, httpContext.Response.StatusCode);
        Assert.Contains("IX_User_Email", body);
    }

    [Fact]
    public async Task UnauthorizedAccessException_ShouldReturn403Forbidden()
    {
        var logger = new Mock<ILogger<ExceptionHandlingMiddleware>>();
        var middleware = new ExceptionHandlingMiddleware(
            next: _ => throw new UnauthorizedAccessException("Forbidden"),
            logger: logger.Object,
            environment: CreateEnvironment(Environments.Production));

        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(httpContext);

        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
    }
}
