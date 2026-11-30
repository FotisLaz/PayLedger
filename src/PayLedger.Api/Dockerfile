FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/PayLedger.Core/PayLedger.Core.csproj src/PayLedger.Core/
COPY src/PayLedger.Infrastructure/PayLedger.Infrastructure.csproj src/PayLedger.Infrastructure/
COPY src/PayLedger.Api/PayLedger.Api.csproj src/PayLedger.Api/
RUN dotnet restore src/PayLedger.Api/PayLedger.Api.csproj
COPY src/ src/
RUN dotnet publish src/PayLedger.Api/PayLedger.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PayLedger.Api.dll"]
