# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

COPY ["src/CSM.Api/CSM.Api.csproj", "src/CSM.Api/"]
COPY ["src/CSM.Application/CSM.Application.csproj", "src/CSM.Application/"]
COPY ["src/CSM.Domain/CSM.Domain.csproj", "src/CSM.Domain/"]
COPY ["src/CSM.Infrastructure/CSM.Infrastructure.csproj", "src/CSM.Infrastructure/"]
COPY ["src/CSM.Infrastructure.PostgreSqlMigrations/CSM.Infrastructure.PostgreSqlMigrations.csproj", "src/CSM.Infrastructure.PostgreSqlMigrations/"]

RUN dotnet restore "src/CSM.Api/CSM.Api.csproj"

COPY . .

WORKDIR "/src/src/CSM.Api"

RUN dotnet publish "CSM.Api.csproj" \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false


# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        libgssapi-krb5-2 \
        ca-certificates \
        curl \
        gnupg \
    && install -d /usr/share/postgresql-common/pgdg \
    && curl -fsSL https://www.postgresql.org/media/keys/ACCC4CF8.asc \
       | gpg --dearmor -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.gpg \
    && . /etc/os-release \
    && echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.gpg] https://apt.postgresql.org/pub/repos/apt ${VERSION_CODENAME}-pgdg main" \
       > /etc/apt/sources.list.d/pgdg.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends postgresql-client-18 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080

EXPOSE 8080

COPY --from=build /app/publish .

ENTRYPOINT ["dotnet", "CSM.Api.dll"]