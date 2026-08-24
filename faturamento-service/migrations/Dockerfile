FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY migrations/Faturamento.Migrations.csproj migrations/
COPY src/Faturamento.Infrastructure/Faturamento.Infrastructure.csproj src/Faturamento.Infrastructure/
COPY src/Faturamento.Application/Faturamento.Application.csproj src/Faturamento.Application/
COPY src/Faturamento.Domain/Faturamento.Domain.csproj src/Faturamento.Domain/
RUN dotnet restore migrations/Faturamento.Migrations.csproj
COPY migrations/ migrations/
COPY src/ src/
RUN dotnet publish migrations/Faturamento.Migrations.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime
WORKDIR /app
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "Faturamento.Migrations.dll", "up"]
