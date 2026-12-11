FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY global.json FeeLedger.sln ./
COPY src/FeeLedger.Api/FeeLedger.Api.csproj src/FeeLedger.Api/
RUN dotnet restore src/FeeLedger.Api/FeeLedger.Api.csproj
COPY src/ src/
RUN dotnet publish src/FeeLedger.Api/FeeLedger.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "FeeLedger.Api.dll"]
