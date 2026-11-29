namespace MauNyuci.Api.Services.Interfaces
{
    public interface ITokenRevocationService
    {
        /// <summary>
        /// Memvalidasi apakah user masih aktif dan tokenVersion pada JWT cocok dengan database.
        /// </summary>
        Task<bool> IsTokenVersionValidAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken = default);

        /// <summary>
        /// Menghapus cache status sesi user agar perubahan TokenVersion/IsActive berlaku seketika.
        /// </summary>
        void InvalidateUserCache(Guid userId);
    }
}
