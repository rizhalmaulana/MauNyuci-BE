using Amazon.S3;
using Amazon.S3.Transfer;
using MauNyuci.Api.Services.Interfaces;

namespace MauNyuci.Api.Services.Implementations
{
    public class MediaService : IMediaService, IDisposable
    {
        private const long MaxFileSizeBytes = 5 * 1024 * 1024; // Maksimal 5 MB per gambar
        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png"
        };

        private readonly IConfiguration _config;
        private readonly AmazonS3Client _s3Client;

        public MediaService(IConfiguration config)
        {
            _config = config;

            var accessKey = _config["CloudflareR2:AccessKey"];
            var secretKey = _config["CloudflareR2:SecretKey"];
            var serviceUrl = _config["CloudflareR2:ServiceUrl"];

            var s3Config = new AmazonS3Config
            {
                ServiceURL = serviceUrl,
            };

            _s3Client = new AmazonS3Client(accessKey, secretKey, s3Config);
        }

        public async Task<string> UploadImageAsync(IFormFile file, string folderName)
        {
            if (file == null || file.Length == 0)
                throw new Exception("File gambar tidak ditemukan atau kosong.");

            if (file.Length > MaxFileSizeBytes)
                throw new Exception("Ukuran file terlalu besar. Maksimal 5 MB.");

            // Validasi ekstensi
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!AllowedExtensions.Contains(ext))
                throw new Exception("Hanya file JPG, JPEG, dan PNG yang diperbolehkan.");

            // Validasi folderName agar aman dari path traversal
            var safeFolder = folderName.Trim('/').Replace("..", string.Empty);
            var bucketName = _config["CloudflareR2:BucketName"];
            var publicUrl = _config["CloudflareR2:PublicUrl"]?.TrimEnd('/');

            // Buat nama file unik (contoh: profiles/123e4567-e89b....jpg)
            var uniqueFileName = $"{safeFolder}/{Guid.NewGuid()}{ext}";

            using (var newMemoryStream = new MemoryStream())
            {
                await file.CopyToAsync(newMemoryStream);
                newMemoryStream.Position = 0;

                // Validasi magic bytes (signature file asli) untuk mencegah file berbahaya yang di-rename
                if (!HasValidImageSignature(newMemoryStream, ext))
                    throw new Exception("Format file tidak valid. Pastikan file adalah gambar JPG atau PNG asli.");

                newMemoryStream.Position = 0;

                var contentType = ext == ".png" ? "image/png" : "image/jpeg";
                var uploadRequest = new TransferUtilityUploadRequest
                {
                    InputStream = newMemoryStream,
                    Key = uniqueFileName,
                    BucketName = bucketName,
                    ContentType = contentType,
                    DisablePayloadSigning = true // Rekomendasi untuk kompatibilitas R2
                };

                var fileTransferUtility = new TransferUtility(_s3Client);
                await fileTransferUtility.UploadAsync(uploadRequest);
            }

            // Kembalikan URL publik agar bisa langsung diakses dari Flutter
            return $"{publicUrl}/{uniqueFileName}";
        }

        private static bool HasValidImageSignature(Stream stream, string ext)
        {
            if (stream.Length < 8) return false;

            Span<byte> header = stackalloc byte[8];
            var bytesRead = stream.Read(header);
            if (bytesRead < 8) return false;

            if (ext == ".jpg" || ext == ".jpeg")
            {
                // JPEG magic bytes: FF D8 FF
                return header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
            }

            if (ext == ".png")
            {
                // PNG magic bytes: 89 50 4E 47 0D 0A 1A 0A
                return header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                       header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A;
            }

            return false;
        }

        public void Dispose()
        {
            _s3Client.Dispose();
        }
    }
}