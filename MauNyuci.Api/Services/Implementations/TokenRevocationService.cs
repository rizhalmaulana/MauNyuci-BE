using MauNyuci.Api.Data;
using MauNyuci.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace MauNyuci.Api.Services.Implementations
{
    public class TokenRevocationService : ITokenRevocationService
    {
        private sealed record UserSessionState(bool IsActive, int TokenVersion, bool IsInactiveStaff);

        private readonly AppDbContext _context;
        private readonly IMemoryCache _cache;
        private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

        public TokenRevocationService(AppDbContext context, IMemoryCache cache)
        {
            _context = context;
            _cache = cache;
        }

        private static string GetCacheKey(Guid userId) => $"auth:session-state:{userId:N}";

        public async Task<bool> IsTokenVersionValidAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken = default)
        {
            var cacheKey = GetCacheKey(userId);

            if (!_cache.TryGetValue(cacheKey, out UserSessionState? state))
            {
                var user = await _context.User
                    .AsNoTracking()
                    .Where(u => u.Id == userId)
                    .Select(u => new { u.IsActive, u.TokenVersion, u.Role })
                    .FirstOrDefaultAsync(cancellationToken);

                if (user == null)
                {
                    return false;
                }

                var isInactiveStaff = false;
                if (user.Role == "StoreStaff")
                {
                    var staff = await _context.StoreStaffs
                        .AsNoTracking()
                        .Where(s => s.UserId == userId)
                        .Select(s => new { s.IsActive })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (staff != null && !staff.IsActive)
                    {
                        isInactiveStaff = true;
                    }
                }

                state = new UserSessionState(user.IsActive, user.TokenVersion, isInactiveStaff);
                _cache.Set(cacheKey, state, CacheDuration);
            }

            return state != null
                && state.IsActive
                && !state.IsInactiveStaff
                && state.TokenVersion == tokenVersion;
        }

        public void InvalidateUserCache(Guid userId)
        {
            _cache.Remove(GetCacheKey(userId));
        }
    }
}
