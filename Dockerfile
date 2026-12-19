# Build
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Directory.Build.props .editorconfig ./
COPY src/PulseHub.Core/PulseHub.Core.csproj src/PulseHub.Core/
COPY src/PulseHub.Infrastructure/PulseHub.Infrastructure.csproj src/PulseHub.Infrastructure/
COPY src/PulseHub.Api/PulseHub.Api.csproj src/PulseHub.Api/
RUN dotnet restore src/PulseHub.Api/PulseHub.Api.csproj
COPY src/ src/
RUN dotnet publish src/PulseHub.Api/PulseHub.Api.csproj -c Release -o /app --no-restore

# Run
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app .
USER app
ENTRYPOINT ["dotnet", "PulseHub.Api.dll"]
