# Local-only synthetic PoC container image (never deploy externally)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props .globalconfig ./
COPY src/ChatGptMcpGateway/ChatGptMcpGateway.csproj src/ChatGptMcpGateway/
RUN dotnet restore src/ChatGptMcpGateway/ChatGptMcpGateway.csproj

COPY src/ChatGptMcpGateway/ src/ChatGptMcpGateway/
RUN dotnet publish src/ChatGptMcpGateway/ChatGptMcpGateway.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN addgroup --system --gid 10001 appgroup \
    && adduser --system --uid 10001 --ingroup appgroup --no-create-home appuser \
    && mkdir -p /data \
    && chown 10001:10001 /data \
    && chmod 0700 /data

WORKDIR /app
COPY --from=build /app/publish ./

USER 10001:10001
VOLUME ["/data"]

ENV GATEWAY_STORAGE_DIR=/data
EXPOSE 5194

ENTRYPOINT ["dotnet", "ChatGptMcpGateway.dll"]
