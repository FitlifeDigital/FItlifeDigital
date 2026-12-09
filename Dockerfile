FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY FitLifeDigital.Web/FitLifeDigital.Web.csproj FitLifeDigital.Web/
RUN dotnet restore FitLifeDigital.Web/FitLifeDigital.Web.csproj

COPY FitLifeDigital.Web/ FitLifeDigital.Web/
RUN dotnet publish FitLifeDigital.Web/FitLifeDigital.Web.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

EXPOSE 8080
USER $APP_UID

HEALTHCHECK --interval=10s --timeout=3s --start-period=10s --retries=3 \
    CMD curl -fsS http://localhost:8080/health || exit 1

ENTRYPOINT ["dotnet", "FitLifeDigital.Web.dll"]
