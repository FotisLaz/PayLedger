FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/PayLedger.Web/PayLedger.Web.csproj src/PayLedger.Web/
RUN dotnet restore src/PayLedger.Web/PayLedger.Web.csproj
COPY src/PayLedger.Web/ src/PayLedger.Web/
RUN dotnet publish src/PayLedger.Web/PayLedger.Web.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PayLedger.Web.dll"]
