FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
# Npgsql 10 busca Kerberos y, sin la libreria, escribe un falso error en cada arranque.
ENV PGGSSENCMODE=disable
EXPOSE 8080
EXPOSE 50051

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY . .
RUN dotnet restore "Microservices/ConfigurationService/Api/Ecosystem.ConfigurationService.Api.csproj"
RUN dotnet publish "Microservices/ConfigurationService/Api/Ecosystem.ConfigurationService.Api.csproj" \
    -c $BUILD_CONFIGURATION \
    -o /app/publish \
    /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Ecosystem.ConfigurationService.Api.dll"]
