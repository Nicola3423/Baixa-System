FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY migrations/Estoque.Migrations.csproj migrations/
COPY src/Estoque.Infrastructure/Estoque.Infrastructure.csproj src/Estoque.Infrastructure/
COPY src/Estoque.Application/Estoque.Application.csproj src/Estoque.Application/
COPY src/Estoque.Domain/Estoque.Domain.csproj src/Estoque.Domain/
RUN dotnet restore migrations/Estoque.Migrations.csproj
COPY migrations/ migrations/
COPY src/ src/
RUN dotnet publish migrations/Estoque.Migrations.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime
WORKDIR /app
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "Estoque.Migrations.dll", "up"]
