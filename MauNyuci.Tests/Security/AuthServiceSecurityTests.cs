using MauNyuci.Api.Constants;
using MauNyuci.Api.Data;
using MauNyuci.Api.DTOs.Auth;
using MauNyuci.Api.DTOs.StoreStaff;
using MauNyuci.Api.Models;
using MauNyuci.Api.Services.Implementations;
using MauNyuci.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Moq;

namespace MauNyuci.Tests.Security;

public class AuthServiceSecurityTests
{
    private static AppDbContext CreateInMemoryContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"MauNyuciTest_{Guid.NewGuid()}")
            .Options;

        var context = new AppDbContext(options);
        context.MembershipTiers.AddRange(
            new MembershipTier { Id = MembershipTierConstants.RegularId, Name = MembershipTierConstants.Regular, MonthlyPrice = 0 },
            new MembershipTier { Id = MembershipTierConstants.PremiumId, Name = MembershipTierConstants.Premium, MonthlyPrice = 49000 }
        );
        context.SaveChanges();
        return context;
    }

    private static IConfiguration CreateConfiguration()
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = "SuperSecretTestKeyForMauNyuciUnitTesting2026!",
                ["Jwt:Issuer"] = "MauNyuciApi",
                ["Jwt:Audience"] = "MauNyuciApp",
                ["Jwt:AccessTokenExpirationMinutes"] = "60",
                ["Jwt:RefreshTokenExpirationDays"] = "30"
            })
            .Build();
    }

    [Fact]
    public async Task RegisterAndLogin_ShouldIssueAccessAndRefreshTokens()
    {
        using var context = CreateInMemoryContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var revocation = new TokenRevocationService(context, cache);
        var mediaMock = new Mock<IMediaService>();
        var authService = new AuthService(context, CreateConfiguration(), mediaMock.Object, revocation);

        var reg = await authService.RegisterLocalAsync(new RegisterRequestDto
        {
            FullName = "Budi Santoso",
            PhoneNumber = "081234567890",
            Password = "PasswordKuat123!"
        });

        Assert.NotNull(reg);
        Assert.False(string.IsNullOrWhiteSpace(reg.Token));
        Assert.False(string.IsNullOrWhiteSpace(reg.RefreshToken));
        Assert.NotNull(reg.ExpiresAtUtc);

        var login = await authService.LoginLocalAsync(new LoginRequestDto
        {
            PhoneNumber = "081234567890",
            Password = "PasswordKuat123!",
            AppType = "Customer"
        });

        Assert.NotNull(login);
        Assert.False(string.IsNullOrWhiteSpace(login.RefreshToken));
        Assert.Equal(2, await context.RefreshTokens.CountAsync());
    }

    [Fact]
    public async Task RefreshToken_ShouldRotate_AndDetectReuseByRevokingAllSessions()
    {
        using var context = CreateInMemoryContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var revocation = new TokenRevocationService(context, cache);
        var mediaMock = new Mock<IMediaService>();
        var authService = new AuthService(context, CreateConfiguration(), mediaMock.Object, revocation);

        var reg = await authService.RegisterLocalAsync(new RegisterRequestDto
        {
            FullName = "Siti Rahma",
            PhoneNumber = "081298765432",
            Password = "PasswordKuat123!"
        });

        var oldRefreshToken = reg!.RefreshToken!;
        var refreshed = await authService.RefreshTokenAsync(new RefreshTokenRequestDto { RefreshToken = oldRefreshToken });

        Assert.NotNull(refreshed);
        Assert.NotEqual(oldRefreshToken, refreshed.RefreshToken);

        // Reuse Detection: Memakai ulang token lama yang sudah di-rotate harus memicu pencabutan semua sesi
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            authService.RefreshTokenAsync(new RefreshTokenRequestDto { RefreshToken = oldRefreshToken }));

        var user = await context.User.FirstAsync();
        Assert.Equal(2, user.TokenVersion);
        Assert.False(await revocation.IsTokenVersionValidAsync(user.Id, 1));
        Assert.True(await revocation.IsTokenVersionValidAsync(user.Id, 2));
        Assert.All(await context.RefreshTokens.ToListAsync(), rt => Assert.True(rt.IsRevoked));
    }

    [Fact]
    public async Task LogoutAndChangePassword_ShouldInvalidateOldTokenVersionImmediately()
    {
        using var context = CreateInMemoryContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var revocation = new TokenRevocationService(context, cache);
        var mediaMock = new Mock<IMediaService>();
        var authService = new AuthService(context, CreateConfiguration(), mediaMock.Object, revocation);

        var reg = await authService.RegisterLocalAsync(new RegisterRequestDto
        {
            FullName = "Andi Wijaya",
            PhoneNumber = "081300001111",
            Password = "OldPassword123!"
        });

        var user = await context.User.FirstAsync();
        Assert.True(await revocation.IsTokenVersionValidAsync(user.Id, 1));

        // Logout langsung mencabut versi token 1
        await authService.LogoutAsync(user.Id, reg!.RefreshToken);
        Assert.False(await revocation.IsTokenVersionValidAsync(user.Id, 1));
        Assert.True(await revocation.IsTokenVersionValidAsync(user.Id, 2));

        // ChangePassword menaikkan TokenVersion lagi ke 3 dan mencabut semua refresh token
        await authService.ChangePasswordAsync(user.Id, new ChangePasswordRequestDto
        {
            OldPassword = "OldPassword123!",
            NewPassword = "NewPassword456!"
        });

        Assert.False(await revocation.IsTokenVersionValidAsync(user.Id, 2));
        Assert.True(await revocation.IsTokenVersionValidAsync(user.Id, 3));
    }

    [Fact]
    public async Task DeactivatingStoreStaff_ShouldImmediatelyRevokeSession()
    {
        using var context = CreateInMemoryContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var revocation = new TokenRevocationService(context, cache);
        var staffService = new StoreStaffService(context, revocation);

        var owner = new User
        {
            FullName = "Owner Laundry",
            PhoneNumber = "081111111111",
            Role = "Owner",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("OwnerPass123!")
        };
        var store = new Store
        {
            Name = "MauNyuci Express",
            Address = "Jakarta",
            OwnerId = owner.Id
        };
        context.User.Add(owner);
        context.Store.Add(store);
        await context.SaveChangesAsync();

        var staffDto = await staffService.AddStaffAsync(store.Id, owner.Id, new StoreStaffCreateDto
        {
            FullName = "Kasir Satu",
            PhoneNumber = "082222222222",
            Password = "StaffPassword123!",
            Role = "Cashier"
        });

        // Sebelum dinonaktifkan, sesi staff valid
        Assert.True(await revocation.IsTokenVersionValidAsync(staffDto.UserId, 1));

        // Owner menonaktifkan staff
        await staffService.UpdateStaffRoleAsync(store.Id, owner.Id, staffDto.Id, new StoreStaffUpdateDto
        {
            Role = "Cashier",
            IsActive = false
        });

        // Sesi staff langsung ditolak seketika
        Assert.False(await revocation.IsTokenVersionValidAsync(staffDto.UserId, 1));
        var staffUser = await context.User.FirstAsync(u => u.Id == staffDto.UserId);
        Assert.Equal(2, staffUser.TokenVersion);
    }
}
