# syntax=docker/dockerfile:1.7
FROM mcr.microsoft.com/dotnet/sdk:8.0-jammy AS restore
WORKDIR /src

COPY ["cmd/Estoque.Api/Estoque.Api.csproj", "cmd/Estoque.Api/"]
COPY ["internal/Estoque.Application/Estoque.Application.csproj", "internal/Estoque.Application/"]
COPY ["internal/Estoque.Domain/Estoque.Domain.csproj", "internal/Estoque.Domain/"]
COPY ["internal/Estoque.Infrastructure/Estoque.Infrastructure.csproj", "internal/Estoque.Infrastructure/"]
COPY ["migrations/Estoque.Migrations.csproj", "migrations/"]
RUN dotnet restore cmd/Estoque.Api/Estoque.Api.csproj -r linux-x64 \
    && dotnet restore migrations/Estoque.Migrations.csproj -r linux-x64

FROM restore AS publish
COPY . .
RUN dotnet publish cmd/Estoque.Api/Estoque.Api.csproj \
      -c Release -r linux-x64 --self-contained false --no-restore \
      -o /out/api -p:PublishSingleFile=true \
      -p:DebugType=None -p:DebugSymbols=false -p:InvariantGlobalization=true \
    && dotnet publish migrations/Estoque.Migrations.csproj \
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
  CMD ["/app/Estoque.Api", "--healthcheck"]
CMD ["/app/Estoque.Api"]
