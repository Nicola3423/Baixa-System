FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY migrations/Faturamento.Migrations.csproj migrations/
COPY internal/Faturamento.Infrastructure/Faturamento.Infrastructure.csproj internal/Faturamento.Infrastructure/
COPY internal/Faturamento.Application/Faturamento.Application.csproj internal/Faturamento.Application/
COPY internal/Faturamento.Domain/Faturamento.Domain.csproj internal/Faturamento.Domain/
RUN dotnet restore migrations/Faturamento.Migrations.csproj
COPY migrations/ migrations/
COPY internal/ internal/
RUN dotnet publish migrations/Faturamento.Migrations.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime
WORKDIR /app
COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "Faturamento.Migrations.dll", "up"]
