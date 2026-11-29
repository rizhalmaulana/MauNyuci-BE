FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY ["MauNyuci.Api/MauNyuci.Api.csproj", "MauNyuci.Api/"]
RUN dotnet restore "MauNyuci.Api/MauNyuci.Api.csproj"
COPY . .
WORKDIR "/src/MauNyuci.Api"
RUN dotnet build "MauNyuci.Api.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "MauNyuci.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .

# Siapkan folder logs & ASP.NET DataProtection keys yang dapat ditulis oleh non-root user ($APP_UID)
RUN mkdir -p /app/logs /home/app/.aspnet/DataProtection-Keys \
    && chown -R $APP_UID:$APP_UID /app/logs /home/app/.aspnet

# Environment vars untuk memastikan berjalan di Production dan listen di port 8080
ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_URLS=http://+:8080

# Jalankan sebagai non-root user bawaan image .NET 9 untuk keamanan container
USER $APP_UID

ENTRYPOINT ["dotnet", "MauNyuci.Api.dll"]
