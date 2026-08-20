# syntax=docker/dockerfile:1.7
FROM mcr.microsoft.com/dotnet/sdk:8.0-jammy AS restore
WORKDIR /src

COPY ["cmd/Faturamento.Api/Faturamento.Api.csproj", "cmd/Faturamento.Api/"]
COPY ["internal/Faturamento.Application/Faturamento.Application.csproj", "internal/Faturamento.Application/"]
COPY ["internal/Faturamento.Domain/Faturamento.Domain.csproj", "internal/Faturamento.Domain/"]
COPY ["internal/Faturamento.Infrastructure/Faturamento.Infrastructure.csproj", "internal/Faturamento.Infrastructure/"]
COPY ["migrations/Faturamento.Migrations.csproj", "migrations/"]
RUN dotnet restore cmd/Faturamento.Api/Faturamento.Api.csproj -r linux-x64 \
    && dotnet restore migrations/Faturamento.Migrations.csproj -r linux-x64

FROM restore AS publish
COPY . .
RUN dotnet publish cmd/Faturamento.Api/Faturamento.Api.csproj \
      -c Release -r linux-x64 --self-contained false --no-restore \
      -o /out/api -p:PublishSingleFile=true \
      -p:DebugType=None -p:DebugSymbols=false -p:InvariantGlobalization=true \
    && dotnet publish migrations/Faturamento.Migrations.csproj \
      -c Release -r linux-x64 --self-contained false --no-restore \
      -o /out/migrations -p:PublishSingleFile=true \
      -p:DebugType=None -p:DebugSymbols=false -p:InvariantGlobalization=true

# A imagem chiseled não contém shell nem gerenciador de pacotes.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
    DOTNET_EnableDiagnostics=0 \
    HOME=/tmp \
    TMPDIR=/tmp
COPY --from=publish --chown=10001:10001 /out/api/ ./
COPY --from=publish --chown=10001:10001 /out/migrations/ ./migrations/
USER 10001:10001
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
  CMD ["/app/Faturamento.Api", "--healthcheck"]
CMD ["/app/Faturamento.Api"]
