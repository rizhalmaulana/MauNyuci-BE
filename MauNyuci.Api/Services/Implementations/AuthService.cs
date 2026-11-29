using MauNyuci.Api.Data;
using MauNyuci.Api.DTOs.Auth;
using MauNyuci.Api.Models;
using MauNyuci.Api.Services.Interfaces;
using FirebaseAdmin.Auth;
using MauNyuci.Api.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace MauNyuci.Api.Services.Implementations
{
    public class AuthService : IAuthService
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _config;
        private readonly IMediaService _mediaService;
        private readonly ITokenRevocationService _tokenRevocationService;

        public AuthService(
            AppDbContext context,
            IConfiguration config,
            IMediaService mediaService,
            ITokenRevocationService tokenRevocationService)
        {
            _context = context;
            _config = config;
            _mediaService = mediaService;
            _tokenRevocationService = tokenRevocationService;
        }

        // Logika Register Manual
        public async Task<AuthResponseDto?> RegisterLocalAsync(RegisterRequestDto request)
        {
            // Cek apakah nomor HP sudah terdaftar
            var existingUser = await _context.User.FirstOrDefaultAsync(u => u.PhoneNumber == request.PhoneNumber);
            if (existingUser != null) return null; // Gagal, user sudah ada

            // Cek email uniqueness jika email diisi
            if (!string.IsNullOrEmpty(request.Email))
            {
                var existingEmail = await _context.User.FirstOrDefaultAsync(u => u.Email == request.Email);
                if (existingEmail != null) return null;
            }

            var user = new User
            {
                FullName = request.FullName,
                PhoneNumber = request.PhoneNumber,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
                Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email,
                AuthProvider = "Local",
                Role = "Customer",
                MembershipTierId = MembershipTierConstants.RegularId
            };

            _context.User.Add(user);
            await _context.SaveChangesAsync();
            
            // Reload user with TierInfo for response
            user = await _context.User.Include(u => u.TierInfo).FirstAsync(u => u.Id == user.Id);

            return await BuildAuthResponseAsync(user, staff: null, isProfileComplete: true);
        }

        // Logika Login Manual
        public async Task<AuthResponseDto?> LoginLocalAsync(LoginRequestDto request)
        {
            var user = await _context.User
                .Include(u => u.TierInfo)
                .FirstOrDefaultAsync(u => u.PhoneNumber == request.PhoneNumber);

            // Cek keberadaan user dan validitas password
            if (user == null || user.PasswordHash == null || !BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
            {
                return null; // Login gagal
            }

            if (!user.IsActive)
            {
                throw new Exception("Akun Anda telah dinonaktifkan. Silakan hubungi admin.");
            }

            // Validasi dan Sinkronisasi AppType
            // Jika login ke aplikasi Toko dan user sebenarnya sudah memiliki toko terdaftar, sinkronisasikan role ke "Owner"
            if (request.AppType == "Store" && user.Role != "Owner" && user.Role != "StoreStaff")
            {
                var hasStore = await _context.Store.AnyAsync(s => s.OwnerId == user.Id);
                if (hasStore)
                {
                    user.Role = "Owner";
                    user.UpdatedAt = DateTime.UtcNow;
                    await _context.SaveChangesAsync();
                }
            }

            if (request.AppType == "Customer" && user.Role != "Customer" && user.Role != "Owner")
            {
                throw new Exception("Akun ini terdaftar sebagai Karyawan Toko atau Driver. Tidak dapat digunakan pada aplikasi Customer.");
            }
            if (request.AppType == "Store" && user.Role != "Owner" && user.Role != "StoreStaff")
            {
                throw new Exception("Akun ini terdaftar sebagai Customer. Tidak dapat login di aplikasi Toko.");
            }
            StoreStaff? staff = null;
            if (user.Role == "StoreStaff")
            {
                staff = await _context.StoreStaffs.FirstOrDefaultAsync(s => s.UserId == user.Id);
                if (staff != null && !staff.IsActive)
                {
                    throw new Exception("Akun Staff Anda dinonaktifkan dari Toko.");
                }
            }

            if (request.AppType == "Driver")
            {
                bool isDriver = user.Role == "Driver" || (staff != null && staff.Role == "Driver");
                if (!isDriver)
                {
                    throw new Exception("Akun Anda bukan akun Driver.");
                }
            }

            return await BuildAuthResponseAsync(user, staff, !string.IsNullOrEmpty(user.PhoneNumber));
        }

        // Data Profil
        public async Task<UserProfileResponseDto?> GetUserProfileAsync(Guid userId)
        {
            var user = await _context.User
                .Include(u => u.TierInfo)
                .FirstOrDefaultAsync(u => u.Id == userId);

            if (user == null) return null;

            string? storeRole = null;
            if (user.Role == "Owner") storeRole = "Owner";
            else if (user.Role == "StoreStaff")
            {
                var staff = await _context.StoreStaffs.FirstOrDefaultAsync(s => s.UserId == user.Id);
                storeRole = staff?.Role;
            }

            return new UserProfileResponseDto
            {
                Id = user.Id,
                FullName = user.FullName,
                PhoneNumber = user.PhoneNumber ?? string.Empty,
                Email = user.Email,
                ProfilePictureUrl = user.ProfilePictureUrl,
                DefaultAddress = user.DefaultAddress,
                DefaultLatitude = user.DefaultLatitude,
                DefaultLongitude = user.DefaultLongitude,
                Role = user.Role,
                StoreRole = storeRole,
                AuthProvider = user.AuthProvider,
                MembershipTier = user.TierInfo?.Name ?? MembershipTierConstants.Regular
            };
        }

        public async Task<UserProfileResponseDto> UpdateProfileAsync(Guid userId, UpdateProfileRequestDto request)
        {
            var user = await _context.User.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) throw new Exception("Pengguna tidak ditemukan.");

            // Cek uniqueness phone number jika diisi
            if (!string.IsNullOrEmpty(request.PhoneNumber))
            {
                var existingPhone = await _context.User.FirstOrDefaultAsync(u => u.PhoneNumber == request.PhoneNumber && u.Id != userId);
                if (existingPhone != null) throw new Exception("Nomor telepon sudah digunakan oleh user lain.");
            }

            // Update field sesuai permintaan baru (Partial Update)
            user.FullName = request.FullName; // FullName wajib diisi
            
            if (request.PhoneNumber != null) user.PhoneNumber = request.PhoneNumber;
            
            if (request.Email != null) 
                user.Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email;
            
            // Handle foto profil dari URL
            if (request.ProfilePictureUrl != null)
            {
                user.ProfilePictureUrl = request.ProfilePictureUrl;
            }

            if (request.DefaultAddress != null) user.DefaultAddress = request.DefaultAddress;
            if (request.DefaultLatitude != null) user.DefaultLatitude = request.DefaultLatitude;
            if (request.DefaultLongitude != null) user.DefaultLongitude = request.DefaultLongitude;

            _context.User.Update(user);
            await _context.SaveChangesAsync();

            return (await GetUserProfileAsync(userId))!;
        }

        // Generator Tiket JWT + Refresh Token
        private async Task<AuthResponseDto> BuildAuthResponseAsync(User user, StoreStaff? staff, bool isProfileComplete)
        {
            var (accessToken, expiresAtUtc) = GenerateJwtToken(user, staff);
            var (rawRefreshToken, _) = await CreateRefreshTokenAsync(user.Id);

            return new AuthResponseDto
            {
                Token = accessToken,
                RefreshToken = rawRefreshToken,
                ExpiresAtUtc = expiresAtUtc,
                FullName = user.FullName,
                Role = user.Role,
                StoreRole = user.Role == "Owner" ? "Owner" : staff?.Role,
                MembershipTier = user.TierInfo?.Name ?? MembershipTierConstants.Regular,
                IsProfileComplete = isProfileComplete
            };
        }

        private (string Token, DateTime ExpiresAtUtc) GenerateJwtToken(User user, StoreStaff? staff = null)
        {
            var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config["Jwt:Key"]!));
            var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

            var expirationMinutes = _config.GetValue<int>("Jwt:AccessTokenExpirationMinutes", 10080); // Default 7 hari agar kompatibel dengan mobile app
            if (expirationMinutes <= 0) expirationMinutes = 10080;
            var expiresAtUtc = DateTime.UtcNow.AddMinutes(expirationMinutes);

            var claims = new List<Claim>
            {
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.FullName),
                new Claim(ClaimTypes.Role, user.Role),
                new Claim("MembershipTier", user.TierInfo?.Name ?? MembershipTierConstants.Regular),
                new Claim("token_version", user.TokenVersion.ToString())
            };

            if (staff != null)
            {
                claims.Add(new Claim("StoreId", staff.StoreId.ToString()));
                claims.Add(new Claim("StoreRole", staff.Role));
            }

            var token = new JwtSecurityToken(
                issuer: _config["Jwt:Issuer"],
                audience: _config["Jwt:Audience"],
                claims: claims,
                expires: expiresAtUtc,
                signingCredentials: credentials);

            return (new JwtSecurityTokenHandler().WriteToken(token), expiresAtUtc);
        }

        private async Task<(string RawToken, string TokenHash)> CreateRefreshTokenAsync(Guid userId)
        {
            var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
            var tokenHash = HashToken(rawToken);

            var refreshDays = _config.GetValue<int>("Jwt:RefreshTokenExpirationDays", 30);
            if (refreshDays <= 0) refreshDays = 30;

            var refreshToken = new RefreshToken
            {
                UserId = userId,
                TokenHash = tokenHash,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddDays(refreshDays)
            };

            _context.RefreshTokens.Add(refreshToken);
            await _context.SaveChangesAsync();

            return (rawToken, tokenHash);
        }

        private static string HashToken(string rawToken)
        {
            var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
            return Convert.ToHexString(hashBytes);
        }

        private async Task RevokeAllActiveRefreshTokensAsync(Guid userId, string reason)
        {
            var activeTokens = await _context.RefreshTokens
                .Where(rt => rt.UserId == userId && rt.RevokedAt == null)
                .ToListAsync();

            var now = DateTime.UtcNow;
            foreach (var token in activeTokens)
            {
                token.RevokedAt = now;
                token.RevokedReason = reason;
            }
        }

        public async Task<AuthResponseDto?> RefreshTokenAsync(RefreshTokenRequestDto request)
        {
            if (string.IsNullOrWhiteSpace(request.RefreshToken))
                return null;

            var incomingHash = HashToken(request.RefreshToken.Trim());
            var storedToken = await _context.RefreshTokens
                .Include(rt => rt.User)
                    .ThenInclude(u => u.TierInfo)
                .FirstOrDefaultAsync(rt => rt.TokenHash == incomingHash);

            if (storedToken == null)
                return null;

            var user = storedToken.User;

            // Reuse Detection: Jika token yang sudah direvoke dipakai ulang, cabut semua sesi user demi keamanan
            if (storedToken.IsRevoked)
            {
                await RevokeAllActiveRefreshTokensAsync(user.Id, "ReuseDetected");
                user.TokenVersion += 1;
                user.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                _tokenRevocationService.InvalidateUserCache(user.Id);

                throw new UnauthorizedAccessException("Refresh token sudah tidak berlaku. Demi keamanan, semua sesi telah diakhiri.");
            }

            if (storedToken.IsExpired)
                return null;

            if (!user.IsActive)
                throw new UnauthorizedAccessException("Akun Anda telah dinonaktifkan. Silakan hubungi admin.");

            StoreStaff? staff = null;
            if (user.Role == "StoreStaff")
            {
                staff = await _context.StoreStaffs.FirstOrDefaultAsync(s => s.UserId == user.Id);
                if (staff != null && !staff.IsActive)
                {
                    throw new UnauthorizedAccessException("Akun Staff Anda dinonaktifkan dari Toko.");
                }
            }

            // Rotation: Revoke token lama dan terbitkan pasangan Access + Refresh Token baru
            var (newRawRefreshToken, newTokenHash) = await CreateRefreshTokenAsync(user.Id);
            storedToken.RevokedAt = DateTime.UtcNow;
            storedToken.ReplacedByTokenHash = newTokenHash;
            storedToken.RevokedReason = "Rotated";
            await _context.SaveChangesAsync();

            var (accessToken, expiresAtUtc) = GenerateJwtToken(user, staff);

            return new AuthResponseDto
            {
                Token = accessToken,
                RefreshToken = newRawRefreshToken,
                ExpiresAtUtc = expiresAtUtc,
                FullName = user.FullName,
                Role = user.Role,
                StoreRole = user.Role == "Owner" ? "Owner" : staff?.Role,
                MembershipTier = user.TierInfo?.Name ?? MembershipTierConstants.Regular,
                IsProfileComplete = !string.IsNullOrEmpty(user.PhoneNumber)
            };
        }

        public async Task LogoutAsync(Guid userId, string? refreshToken)
        {
            var user = await _context.User.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return;

            if (!string.IsNullOrWhiteSpace(refreshToken))
            {
                var tokenHash = HashToken(refreshToken.Trim());
                var storedToken = await _context.RefreshTokens
                    .FirstOrDefaultAsync(rt => rt.UserId == userId && rt.TokenHash == tokenHash && rt.RevokedAt == null);

                if (storedToken != null)
                {
                    storedToken.RevokedAt = DateTime.UtcNow;
                    storedToken.RevokedReason = "UserLogout";
                }
            }

            // Naikkan TokenVersion agar access token yang sedang dipakai langsung tercabut
            user.TokenVersion += 1;
            user.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            _tokenRevocationService.InvalidateUserCache(userId);
        }

        public async Task LogoutAllDevicesAsync(Guid userId)
        {
            var user = await _context.User.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return;

            await RevokeAllActiveRefreshTokensAsync(userId, "LogoutAllDevices");
            user.TokenVersion += 1;
            user.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            _tokenRevocationService.InvalidateUserCache(userId);
        }

        public async Task<CheckUserExistsResponseDto> CheckUserExistsAsync(CheckUserExistsRequestDto request)
        {
            var user = await _context.User.FirstOrDefaultAsync(u => 
                (request.PhoneNumber != null && u.PhoneNumber == request.PhoneNumber) ||
                (request.Email != null && u.Email == request.Email));

            if (user == null)
            {
                return new CheckUserExistsResponseDto
                {
                    Exists = false,
                    Message = "User tidak ditemukan"
                };
            }

            return new CheckUserExistsResponseDto
            {
                Exists = true,
                UserId = user.Id,
                FullName = user.FullName,
                Email = user.Email,
                PhoneNumber = user.PhoneNumber,
                Message = "User sudah terdaftar"
            };
        }

        public async Task<AuthResponseDto?> AuthenticateWithFirebaseAsync(FirebaseAuthRequestDto request)
        {
            try
            {
                var decodedToken = await FirebaseAuth.DefaultInstance.VerifyIdTokenAsync(request.IdToken);
                var email = decodedToken.Claims["email"]?.ToString();
                var name = decodedToken.Claims["name"]?.ToString();
                var picture = decodedToken.Claims["picture"]?.ToString();

                if (string.IsNullOrEmpty(email))
                    return null;

                var existingUser = await _context.User
                    .Include(u => u.TierInfo)
                    .FirstOrDefaultAsync(u => u.Email == email);

                if (existingUser != null)
                {
                    if (!existingUser.IsActive)
                        throw new Exception("Akun Anda telah dinonaktifkan. Silakan hubungi admin.");

                    // Validasi dan Sinkronisasi AppType
                    if (request.AppType == "Store" && existingUser.Role != "Owner" && existingUser.Role != "StoreStaff")
                    {
                        var hasStore = await _context.Store.AnyAsync(s => s.OwnerId == existingUser.Id);
                        if (hasStore)
                        {
                            existingUser.Role = "Owner";
                            existingUser.UpdatedAt = DateTime.UtcNow;
                            await _context.SaveChangesAsync();
                        }
                    }

                    if (request.AppType == "Customer" && existingUser.Role != "Customer" && existingUser.Role != "Owner")
                    {
                        throw new Exception("Akun ini terdaftar sebagai Karyawan Toko atau Driver. Tidak dapat digunakan pada aplikasi Customer.");
                    }
                    if (request.AppType == "Store" && existingUser.Role != "Owner" && existingUser.Role != "StoreStaff")
                    {
                        throw new Exception("Akun ini terdaftar sebagai Customer. Tidak dapat login di aplikasi Toko.");
                    }
                    StoreStaff? staff = null;
                    if (existingUser.Role == "StoreStaff")
                    {
                        staff = await _context.StoreStaffs.FirstOrDefaultAsync(s => s.UserId == existingUser.Id);
                        if (staff != null && !staff.IsActive)
                        {
                            throw new Exception("Akun Staff Anda dinonaktifkan dari Toko.");
                        }
                    }

                    if (request.AppType == "Driver")
                    {
                        bool isDriver = existingUser.Role == "Driver" || (staff != null && staff.Role == "Driver");
                        if (!isDriver)
                        {
                            throw new Exception("Akun Anda bukan akun Driver.");
                        }
                    }

                    return await BuildAuthResponseAsync(existingUser, staff, !string.IsNullOrEmpty(existingUser.PhoneNumber));
                }

                if (request.AppType != "Customer")
                {
                    throw new Exception("Akun tidak ditemukan. Pendaftaran otomatis (Register) hanya dapat dilakukan melalui aplikasi Customer.");
                }

                var newUser = new User
                {
                    FullName = string.IsNullOrEmpty(request.FullName) ? name ?? "User" : request.FullName,
                    Email = email,
                    PhoneNumber = request.PhoneNumber,
                    ProfilePictureUrl = picture,
                    AuthProvider = "Firebase",
                    Role = "Customer",
                    MembershipTierId = MembershipTierConstants.RegularId
                };

                _context.User.Add(newUser);
                await _context.SaveChangesAsync();
                
                // Reload user to get TierInfo
                newUser = await _context.User.Include(u => u.TierInfo).FirstAsync(u => u.Id == newUser.Id);

                return await BuildAuthResponseAsync(newUser, staff: null, !string.IsNullOrEmpty(newUser.PhoneNumber));
            }
            catch (Exception ex)
            {
                if (ex.Message == "Akun Anda telah dinonaktifkan. Silakan hubungi admin." ||
                    ex.Message.Contains("dinonaktifkan dari Toko") ||
                    ex.Message.Contains("Tidak dapat digunakan pada aplikasi") ||
                    ex.Message.Contains("Tidak dapat login di aplikasi") ||
                    ex.Message.Contains("bukan akun Driver") ||
                    ex.Message.Contains("Pendaftaran otomatis"))
                {
                    throw; // Teruskan exception agar Controller mengembalikan BadRequest dengan message ini
                }

                return null;
            }
        }

        public async Task<bool> ChangePasswordAsync(Guid userId, ChangePasswordRequestDto request)
        {
            var user = await _context.User.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) throw new Exception("Pengguna tidak ditemukan.");

            if (user.AuthProvider != "Local")
                throw new Exception("Pengguna dengan metode login pihak ketiga tidak memiliki password lokal.");

            if (user.PasswordHash == null || !BCrypt.Net.BCrypt.Verify(request.OldPassword, user.PasswordHash))
                throw new Exception("Password lama tidak sesuai.");

            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
            user.TokenVersion += 1;
            user.UpdatedAt = DateTime.UtcNow;

            await RevokeAllActiveRefreshTokensAsync(userId, "PasswordChanged");
            _context.User.Update(user);
            await _context.SaveChangesAsync();
            _tokenRevocationService.InvalidateUserCache(userId);

            return true;
        }
    }
}