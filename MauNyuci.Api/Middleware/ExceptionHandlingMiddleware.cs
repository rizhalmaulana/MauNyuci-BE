using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;

namespace MauNyuci.Api.Middleware
{
    public class ExceptionHandlingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionHandlingMiddleware> _logger;
        private readonly IHostEnvironment _environment;

        public ExceptionHandlingMiddleware(
            RequestDelegate next,
            ILogger<ExceptionHandlingMiddleware> logger,
            IHostEnvironment environment)
        {
            _next = next;
            _logger = logger;
            _environment = environment;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception on {Method} {Path}", context.Request.Method, context.Request.Path);
                await HandleExceptionAsync(context, ex, _environment.IsDevelopment());
            }
        }

        private static async Task HandleExceptionAsync(HttpContext context, Exception exception, bool isDevelopment)
        {
            if (context.Response.HasStarted)
            {
                return;
            }

            context.Response.ContentType = "application/json";

            var response = new
            {
                success = false,
                message = GetErrorMessage(exception),
                errors = GetErrors(exception, isDevelopment)
            };

            context.Response.StatusCode = GetStatusCode(exception);

            var json = JsonSerializer.Serialize(response, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            });

            await context.Response.WriteAsync(json);
        }

        private static int GetStatusCode(Exception exception)
        {
            return exception switch
            {
                UnauthorizedAccessException => (int)HttpStatusCode.Forbidden,
                DbUpdateException => (int)HttpStatusCode.BadRequest,
                ArgumentException => (int)HttpStatusCode.BadRequest,
                KeyNotFoundException => (int)HttpStatusCode.NotFound,
                InvalidOperationException => (int)HttpStatusCode.BadRequest,
                TimeoutException => (int)HttpStatusCode.RequestTimeout,
                OperationCanceledException => (int)HttpStatusCode.ServiceUnavailable,
                _ => (int)HttpStatusCode.InternalServerError
            };
        }

        private static string GetErrorMessage(Exception exception)
        {
            return exception switch
            {
                UnauthorizedAccessException _ =>
                    "Anda tidak memiliki akses untuk operasi ini",
                DbUpdateException dbEx when dbEx.InnerException?.Message.Contains("duplicate key") == true =>
                    "Data sudah ada",
                DbUpdateException dbEx when dbEx.InnerException?.Message.Contains("foreign key") == true =>
                    "Data tidak valid",
                DbUpdateException _ =>
                    "Gagal menyimpan data",
                ArgumentException _ =>
                    "Data tidak valid",
                KeyNotFoundException _ =>
                    "Data tidak ditemukan",
                InvalidOperationException _ =>
                    "Operasi tidak valid",
                TimeoutException _ =>
                    "Koneksi timeout, coba lagi",
                OperationCanceledException _ =>
                    "Layanan sedang tidak tersedia",
                _ => "Terjadi kesalahan, coba lagi nanti"
            };
        }

        private static object? GetErrors(Exception exception, bool isDevelopment)
        {
            // Hanya tampilkan detail internal database saat Development agar skema DB tidak bocor di Production
            if (isDevelopment && exception is DbUpdateException dbEx && dbEx.InnerException != null)
            {
                return new { detail = dbEx.InnerException.Message };
            }
            return null;
        }
    }
}