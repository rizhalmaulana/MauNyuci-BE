using Hangfire.Dashboard;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MauNyuci.Api.Middleware
{
    public class HangfireAuthFilter : IDashboardAuthorizationFilter
    {
        private readonly IConfiguration _configuration;
        private readonly IHostEnvironment _environment;

        public HangfireAuthFilter(IConfiguration configuration, IHostEnvironment environment)
        {
            _configuration = configuration;
            _environment = environment;
        }

        public bool Authorize(DashboardContext context)
        {
            var httpContext = context.GetHttpContext();

            // Hanya izinkan akses langsung dari localhost saat Development
            if (_environment.IsDevelopment() &&
                httpContext.Connection.RemoteIpAddress != null &&
                IPAddress.IsLoopback(httpContext.Connection.RemoteIpAddress))
            {
                return true;
            }

            // Di Production: wajib menggunakan HTTP Basic Auth yang dikonfigurasi di appsettings/env.
            // Jika kredensial tidak diset, tolak semua akses (fail-closed) agar dashboard tidak terbuka ke publik.
            var expectedUser = _configuration["Hangfire:DashboardUsername"];
            var expectedPass = _configuration["Hangfire:DashboardPassword"];

            if (string.IsNullOrWhiteSpace(expectedUser) || string.IsNullOrWhiteSpace(expectedPass))
            {
                return false;
            }

            var authHeader = httpContext.Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                SetChallengeResponse(httpContext);
                return false;
            }

            try
            {
                var encodedCredentials = authHeader["Basic ".Length..].Trim();
                var decodedBytes = Convert.FromBase64String(encodedCredentials);
                var decodedCredentials = Encoding.UTF8.GetString(decodedBytes);
                var separatorIndex = decodedCredentials.IndexOf(':');

                if (separatorIndex <= 0)
                {
                    SetChallengeResponse(httpContext);
                    return false;
                }

                var username = decodedCredentials[..separatorIndex];
                var password = decodedCredentials[(separatorIndex + 1)..];

                if (FixedTimeEquals(username, expectedUser) && FixedTimeEquals(password, expectedPass))
                {
                    return true;
                }
            }
            catch (FormatException)
            {
                // Base64 tidak valid
            }

            SetChallengeResponse(httpContext);
            return false;
        }

        private static void SetChallengeResponse(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
            httpContext.Response.Headers.WWWAuthenticate = "Basic realm=\"MauNyuci Hangfire Dashboard\"";
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            var aBytes = SHA256.HashData(Encoding.UTF8.GetBytes(a));
            var bBytes = SHA256.HashData(Encoding.UTF8.GetBytes(b));
            return CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
        }
    }
}
