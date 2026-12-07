# Sidecar for dotnet-counters during load runs. It never goes into the API image: it attaches to the API's process
# through a shared PID namespace and the /tmp volume that holds the diagnostics socket.
FROM mcr.microsoft.com/dotnet/sdk:10.0
ARG COUNTERS_VERSION=10.0.750501
RUN dotnet tool install --tool-path /tools dotnet-counters --version ${COUNTERS_VERSION}
ENTRYPOINT ["/tools/dotnet-counters"]
