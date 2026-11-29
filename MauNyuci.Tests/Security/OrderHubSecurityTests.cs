using MauNyuci.Api.Data;
using MauNyuci.Api.Hubs;
using MauNyuci.Api.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using System.Security.Claims;

namespace MauNyuci.Tests.Security;

public class OrderHubSecurityTests
{
    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"OrderHubTest_{Guid.NewGuid()}")
            .Options;
        return new AppDbContext(options);
    }

    private static OrderHub CreateHub(AppDbContext context, Guid? authenticatedUserId, bool requireAuth = true)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SignalR:RequireAuth"] = requireAuth.ToString()
            })
            .Build();

        var hub = new OrderHub(context, config);

        var hubContextMock = new Mock<HubCallerContext>();
        hubContextMock.Setup(c => c.ConnectionId).Returns("conn-123");

        if (authenticatedUserId.HasValue)
        {
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, authenticatedUserId.Value.ToString()) };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
            hubContextMock.Setup(c => c.User).Returns(principal);
        }
        else
        {
            hubContextMock.Setup(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity()));
        }

        var groupsMock = new Mock<IGroupManager>();
        hub.Context = hubContextMock.Object;
        hub.Groups = groupsMock.Object;

        return hub;
    }

    [Fact]
    public async Task JoinOrderGroup_WhenUnauthenticatedAndAuthRequired_ShouldThrowHubException()
    {
        using var context = CreateContext();
        var hub = CreateHub(context, authenticatedUserId: null, requireAuth: true);

        await Assert.ThrowsAsync<HubException>(() => hub.JoinOrderGroup(Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task JoinOrderGroup_WhenDifferentCustomerTriesToSpy_ShouldThrowHubException()
    {
        using var context = CreateContext();
        var owner = new User { FullName = "Owner", Role = "Owner" };
        var customerA = new User { FullName = "Customer A", Role = "Customer" };
        var intruder = new User { FullName = "Intruder", Role = "Customer" };
        var store = new Store { Name = "Laundry A", Address = "Jl A", OwnerId = owner.Id };
        var order = new Order { CustomerId = customerA.Id, StoreId = store.Id };

        context.User.AddRange(owner, customerA, intruder);
        context.Store.Add(store);
        context.Orders.Add(order);
        await context.SaveChangesAsync();

        var intruderHub = CreateHub(context, authenticatedUserId: intruder.Id, requireAuth: true);
        await Assert.ThrowsAsync<HubException>(() => intruderHub.JoinOrderGroup(order.Id.ToString()));

        // Customer pemilik pesanan sendiri harus berhasil join
        var ownerOrderHub = CreateHub(context, authenticatedUserId: customerA.Id, requireAuth: true);
        await ownerOrderHub.JoinOrderGroup(order.Id.ToString());
    }

    [Fact]
    public async Task JoinStoreGroup_WhenNonOwnerTriesToJoin_ShouldThrowHubException()
    {
        using var context = CreateContext();
        var owner = new User { FullName = "Owner", Role = "Owner" };
        var stranger = new User { FullName = "Stranger", Role = "Customer" };
        var store = new Store { Name = "Laundry B", Address = "Jl B", OwnerId = owner.Id };

        context.User.AddRange(owner, stranger);
        context.Store.Add(store);
        await context.SaveChangesAsync();

        var strangerHub = CreateHub(context, authenticatedUserId: stranger.Id, requireAuth: true);
        await Assert.ThrowsAsync<HubException>(() => strangerHub.JoinStoreGroup(store.Id.ToString()));

        var ownerHub = CreateHub(context, authenticatedUserId: owner.Id, requireAuth: true);
        await ownerHub.JoinStoreGroup(store.Id.ToString());
    }
}
