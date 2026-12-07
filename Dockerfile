FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src

# Copy solution and project files first for better layer caching
COPY global.json ./
COPY Source/Beacon.slnx Source/
COPY Source/Directory.Build.props Source/Directory.Packages.props Source/
COPY Source/Beacon/Beacon.csproj Source/Beacon/
COPY Source/Beacon.Core/Beacon.Core.csproj Source/Beacon.Core/
COPY Source/Beacon.Storage/Beacon.Storage.csproj Source/Beacon.Storage/
COPY Source/Beacon.Tests/Beacon.Tests.csproj Source/Beacon.Tests/

# Restore dependencies
RUN dotnet restore Source/Beacon/Beacon.csproj -a $TARGETARCH

# Copy remaining source code
COPY Source/ Source/

# Build and publish
RUN dotnet publish Source/Beacon/Beacon.csproj -c Release -a $TARGETARCH --self-contained false -o /app/publish --no-restore

# Runtime image
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app

# Create non-root user for security
RUN groupadd -r beacon && useradd -r -g beacon beacon

# Copy published output
COPY --from=build /app/publish .

# Create directories for data persistence
RUN mkdir -p /app/data /app/.core

# Keeps the database on the data volume if .env omits CONNECTION_STRING.
ENV CONNECTION_STRING="Data Source=/app/data/Beacon.db"

# Set ownership and switch to non-root user
RUN chown -R beacon:beacon /app
USER beacon

# Expose ports for port-based routing
EXPOSE 5000 5001

ENTRYPOINT ["dotnet", "Beacon.dll"]
