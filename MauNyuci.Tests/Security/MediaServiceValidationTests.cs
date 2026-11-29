using MauNyuci.Api.Services.Implementations;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using System.Text;

namespace MauNyuci.Tests.Security;

public class MediaServiceValidationTests
{
    private static MediaService CreateService()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CloudflareR2:AccessKey"] = "test-access-key",
                ["CloudflareR2:SecretKey"] = "test-secret-key",
                ["CloudflareR2:ServiceUrl"] = "https://example.r2.cloudflarestorage.com",
                ["CloudflareR2:BucketName"] = "test-bucket",
                ["CloudflareR2:PublicUrl"] = "https://cdn.example.com"
            })
            .Build();

        return new MediaService(config);
    }

    private static IFormFile CreateFormFile(string fileName, byte[] content, string contentType = "image/png")
    {
        var stream = new MemoryStream(content);
        return new FormFile(stream, 0, content.Length, "file", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    [Fact]
    public async Task UploadImage_Exceeding5MB_ShouldThrow()
    {
        using var service = CreateService();
        var oversizedBytes = new byte[(5 * 1024 * 1024) + 1];
        var file = CreateFormFile("huge.png", oversizedBytes);

        var ex = await Assert.ThrowsAsync<Exception>(() => service.UploadImageAsync(file, "profiles"));
        Assert.Contains("5 MB", ex.Message);
    }

    [Fact]
    public async Task UploadImage_DisallowedExtension_ShouldThrow()
    {
        using var service = CreateService();
        var file = CreateFormFile("malicious.svg", Encoding.UTF8.GetBytes("<svg onload=alert(1)></svg>"), "image/svg+xml");

        var ex = await Assert.ThrowsAsync<Exception>(() => service.UploadImageAsync(file, "profiles"));
        Assert.Contains("JPG, JPEG, dan PNG", ex.Message);
    }

    [Fact]
    public async Task UploadImage_FakePngExtensionWithTextPayload_ShouldThrow()
    {
        using var service = CreateService();
        var fakeBytes = Encoding.UTF8.GetBytes("<html><script>alert('xss')</script></html>");
        var file = CreateFormFile("avatar.png", fakeBytes, "image/png");

        var ex = await Assert.ThrowsAsync<Exception>(() => service.UploadImageAsync(file, "profiles"));
        Assert.Contains("Format file tidak valid", ex.Message);
    }
}
