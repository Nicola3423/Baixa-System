# syntax=docker/dockerfile:1.7
FROM mcr.microsoft.com/dotnet/sdk:8.0-jammy AS restore
WORKDIR /src

COPY ["src/Estoque.Api/Estoque.Api.csproj", "src/Estoque.Api/"]
COPY ["src/Estoque.Application/Estoque.Application.csproj", "src/Estoque.Application/"]
COPY ["src/Estoque.Domain/Estoque.Domain.csproj", "src/Estoque.Domain/"]
COPY ["src/Estoque.Infrastructure/Estoque.Infrastructure.csproj", "src/Estoque.Infrastructure/"]
COPY ["migrations/Estoque.Migrations.csproj", "migrations/"]
RUN dotnet restore src/Estoque.Api/Estoque.Api.csproj -r linux-x64 \
    && dotnet restore migrations/Estoque.Migrations.csproj -r linux-x64

FROM restore AS publish
COPY . .
RUN dotnet publish src/Estoque.Api/Estoque.Api.csproj \
      -c Release -r linux-x64 --self-contained false --no-restore \
      -o /out/api -p:PublishSingleFile=true \
      -p:DebugType=None -p:DebugSymbols=false -p:InvariantGlobalization=true \
    && dotnet publish migrations/Estoque.Migrations.csproj \
      -c Release -r linux-x64 --self-contained false --no-restore \
      -o /out/migrations -p:PublishSingleFile=true \
      -p:DebugType=None -p:DebugSymbols=false -p:InvariantGlobalization=true

# Atualiza pacotes de segurança da base Ubuntu 24.04 (ex.: libc6) mantendo usuário não-root.
FROM mcr.microsoft.com/dotnet/aspnet:8.0-noble AS runtime
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get dist-upgrade -y --no-install-recommends \
    && rm -rf /var/lib/apt/lists/*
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
