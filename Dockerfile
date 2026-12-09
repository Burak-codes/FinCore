FROM mcr.microsoft.com/dotnet/sdk:10.0.404@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props FinCore.slnx ./
COPY src/FinCore.Domain/*.csproj src/FinCore.Domain/packages.lock.json src/FinCore.Domain/
COPY src/FinCore.Application/*.csproj src/FinCore.Application/packages.lock.json src/FinCore.Application/
COPY src/FinCore.Infrastructure/*.csproj src/FinCore.Infrastructure/packages.lock.json src/FinCore.Infrastructure/
COPY src/FinCore.Api/*.csproj src/FinCore.Api/packages.lock.json src/FinCore.Api/
RUN dotnet restore src/FinCore.Api/FinCore.Api.csproj --locked-mode --source https://api.nuget.org/v3/index.json --disable-parallel -m:1 -nr:false
COPY src/ src/
COPY database/ database/
RUN dotnet build src/FinCore.Api/FinCore.Api.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false -p:UseAppHost=false
RUN dotnet publish src/FinCore.Api/FinCore.Api.csproj -c Release --no-build --no-restore -o /out -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0 \
    HOME=/tmp
COPY --from=build /out/ ./
# Root discovery sentinel only; no source, tool SDK, credential or configuration payload.
COPY FinCore.slnx ./
USER 1654:1654
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=4s --start-period=15s --retries=6 CMD ["dotnet", "FinCore.Api.dll", "--health-check"]
ENTRYPOINT ["dotnet", "FinCore.Api.dll"]
