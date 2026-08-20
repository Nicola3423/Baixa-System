FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY migrations/Estoque.Migrations.csproj migrations/
COPY internal/Estoque.Infrastructure/Estoque.Infrastructure.csproj internal/Estoque.Infrastructure/
COPY internal/Estoque.Application/Estoque.Application.csproj internal/Estoque.Application/
COPY internal/Estoque.Domain/Estoque.Domain.csproj internal/Estoque.Domain/
RUN dotnet restore migrations/Estoque.Migrations.csproj
COPY migrations/ migrations/
COPY internal/ internal/
RUN dotnet publish migrations/Estoque.Migrations.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime
WORKDIR /app
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "Estoque.Migrations.dll", "up"]
