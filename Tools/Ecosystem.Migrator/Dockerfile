FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
WORKDIR /app
# Npgsql 10 busca Kerberos y, sin la libreria, escribe un falso error en cada arranque.
ENV PGGSSENCMODE=disable

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY . .
RUN dotnet restore "Tools/Ecosystem.Migrator/Ecosystem.Migrator.csproj"
RUN dotnet publish "Tools/Ecosystem.Migrator/Ecosystem.Migrator.csproj" \
    -c $BUILD_CONFIGURATION \
    -o /app/publish \
    /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Ecosystem.Migrator.dll"]
