using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace MauNyuci.Api.Models
{
    [Index(nameof(TokenHash), IsUnique = true)]
    [Index(nameof(UserId))]
    public class RefreshToken
    {
        [Key]
        public Guid Id { get; set; } = Guid.NewGuid();

        [Required]
        public Guid UserId { get; set; }
        public User User { get; set; } = null!;

        /// <summary>
        /// Hash SHA-256 (hex) dari raw refresh token. Token mentah tidak pernah disimpan di DB.
        /// </summary>
        [Required]
        [MaxLength(128)]
        public string TokenHash { get; set; } = string.Empty;

        public DateTime ExpiresAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? RevokedAt { get; set; }

        [MaxLength(128)]
        public string? ReplacedByTokenHash { get; set; }

        [MaxLength(100)]
        public string? RevokedReason { get; set; }

        [MaxLength(255)]
        public string? DeviceInfo { get; set; }

        public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
        public bool IsRevoked => RevokedAt != null;
        public bool IsActive => !IsRevoked && !IsExpired;
    }
}
