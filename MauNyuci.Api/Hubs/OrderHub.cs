using MauNyuci.Api.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace MauNyuci.Api.Hubs
{
    // Hub ini adalah terminal komunikasi real-time.
    // Flutter akan melakukan koneksi (listen) ke kelas ini dengan ?access_token={jwt}.
    public class OrderHub : Hub
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;

        public OrderHub(AppDbContext context, IConfiguration configuration)
        {
            _context = context;
            _configuration = configuration;
        }

        private bool RequireAuth => _configuration.GetValue<bool>("SignalR:RequireAuth", true);

        private Guid? GetAuthenticatedUserId()
        {
            if (Context.User?.Identity?.IsAuthenticated != true)
                return null;

            var userIdClaim = Context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return Guid.TryParse(userIdClaim, out var userId) ? userId : null;
        }

        private async Task<bool> CanAccessOrderAsync(Guid orderId, Guid userId, bool driverOrStoreOnly = false)
        {
            var order = await _context.Orders
                .AsNoTracking()
                .Include(o => o.Store)
                .Include(o => o.PickupDriver)
                .Include(o => o.DeliveryDriver)
                .FirstOrDefaultAsync(o => o.Id == orderId);

            if (order == null) return false;

            if (!driverOrStoreOnly && order.CustomerId == userId)
                return true;

            if (order.Store?.OwnerId == userId)
                return true;

            if (order.PickupDriver?.UserId == userId || order.DeliveryDriver?.UserId == userId)
                return true;

            return await _context.StoreStaffs
                .AsNoTracking()
                .AnyAsync(s => s.StoreId == order.StoreId && s.UserId == userId && s.IsActive);
        }

        private async Task<bool> CanAccessStoreAsync(Guid storeId, Guid userId)
        {
            var isOwner = await _context.Store
                .AsNoTracking()
                .AnyAsync(s => s.Id == storeId && s.OwnerId == userId);

            if (isOwner) return true;

            return await _context.StoreStaffs
                .AsNoTracking()
                .AnyAsync(s => s.StoreId == storeId && s.UserId == userId && s.IsActive);
        }

        // Fungsi ini dipanggil oleh driver untuk memancarkan lokasi live ke customer tertentu
        public async Task SendLocationUpdate(string orderId, double lat, double lng)
        {
            if (!Guid.TryParse(orderId, out var parsedOrderId))
                throw new HubException("Order ID tidak valid.");

            var userId = GetAuthenticatedUserId();
            if (RequireAuth && userId == null)
                throw new HubException("Autentikasi diperlukan untuk mengirim lokasi.");

            if (userId != null && !await CanAccessOrderAsync(parsedOrderId, userId.Value, driverOrStoreOnly: true))
                throw new HubException("Anda tidak memiliki izin mengirim lokasi untuk pesanan ini.");

            await Clients.Group(orderId).SendAsync("ReceiveLocationUpdate", lat, lng);
        }

        // Saat aplikasi membuka halaman "Tracking Order", join ke grup Order ID tersebut
        public async Task JoinOrderGroup(string orderId)
        {
            if (!Guid.TryParse(orderId, out var parsedOrderId))
                throw new HubException("Order ID tidak valid.");

            var userId = GetAuthenticatedUserId();
            if (RequireAuth && userId == null)
                throw new HubException("Autentikasi diperlukan untuk memantau pesanan.");

            if (userId != null && !await CanAccessOrderAsync(parsedOrderId, userId.Value))
                throw new HubException("Anda tidak memiliki akses ke pesanan ini.");

            await Groups.AddToGroupAsync(Context.ConnectionId, orderId);
        }

        // Saat keluar dari halaman, tinggalkan grup agar hemat memori
        public async Task LeaveOrderGroup(string orderId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, orderId);
        }

        // --- Fitur Dashboard Toko ---
        // Saat aplikasi Toko dibuka, bergabung ke grup toko miliknya sendiri
        public async Task JoinStoreGroup(string storeId)
        {
            if (!Guid.TryParse(storeId, out var parsedStoreId))
                throw new HubException("Store ID tidak valid.");

            var userId = GetAuthenticatedUserId();
            if (RequireAuth && userId == null)
                throw new HubException("Autentikasi diperlukan untuk bergabung ke grup toko.");

            if (userId != null && !await CanAccessStoreAsync(parsedStoreId, userId.Value))
                throw new HubException("Anda tidak memiliki akses ke toko ini.");

            await Groups.AddToGroupAsync(Context.ConnectionId, $"Store-{storeId}");
        }

        public async Task LeaveStoreGroup(string storeId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"Store-{storeId}");
        }
    }
}