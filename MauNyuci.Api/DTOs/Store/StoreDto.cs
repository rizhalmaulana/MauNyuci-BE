using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace MauNyuci.Api.DTOs.Store
{
    public class StoreCreateRequestDto
    {
        [Required(ErrorMessage = "Nama toko wajib diisi")]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Alamat toko wajib diisi")]
        public string Address { get; set; } = string.Empty;

        public double? Latitude { get; set; }
        public double? Longitude { get; set; }

        // Field nomor WhatsApp/kontak toko dari mobile (PhoneNumber) & StorePhoneNumber
        public string? PhoneNumber { get; set; }
        public string? StorePhoneNumber { get; set; }

        // Format jam operasional fleksibel dari mobile ("08:00 - 20:00" atau "08:00")
        public string? OperatingHours { get; set; }
        public string? OpenTime { get; set; }
        public string? CloseTime { get; set; }

        public bool HasPickupDeliveryService { get; set; }
        public decimal PickupDeliveryFee { get; set; }
        public decimal MinOrderForPickup { get; set; }

        public IFormFile? ImageFile { get; set; }
    }

    public class StoreUpdateRequestDto
    {
        public string? Name { get; set; }
        public string? Address { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public string? PhoneNumber { get; set; }
        public string? StorePhoneNumber { get; set; }
        public string? OperatingHours { get; set; }
        public string? OpenTime { get; set; }
        public string? CloseTime { get; set; }
        public bool? IsOpen { get; set; }
        public bool? HasPickupDeliveryService { get; set; }
        public decimal? PickupDeliveryFee { get; set; }
        public decimal? MinOrderForPickup { get; set; }
        public IFormFile? ImageFile { get; set; }
    }

    public class StoreResponseDto
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;

        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public double? DistanceInKm { get; set; }

        public string OperatingHoursFormatted { get; set; } = string.Empty;
        public bool IsCurrentlyOpen { get; set; }
        public double AverageRating { get; set; }
        public int TotalReviews { get; set; }
        public string? StoreImageUrl { get; set; }

        public string? StorePhoneNumber { get; set; }
        public bool HasPickupDeliveryService { get; set; }
        public decimal PickupDeliveryFee { get; set; }
        public decimal MinOrderForPickup { get; set; }

        public bool IsStoreRegistered { get; set; } = true;
    }
}