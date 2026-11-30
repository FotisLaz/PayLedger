FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY tools/FakeProvider/FakeProvider.csproj tools/FakeProvider/
RUN dotnet restore tools/FakeProvider/FakeProvider.csproj
COPY tools/FakeProvider/ tools/FakeProvider/
RUN dotnet publish tools/FakeProvider/FakeProvider.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "FakeProvider.dll"]
