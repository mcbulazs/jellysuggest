#!/bin/sh
# Dev helper: build the plugin in Docker, copy it into the local test Jellyfin and restart it.
set -e
cd "$(dirname "$0")/.."
docker run --rm -v "$PWD":/src -v jellysuggest-nuget:/root/.nuget/packages -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet publish src/Jellyfin.Plugin.JellySuggest -c Release -o /src/dev/out/plugin | grep -E "error|warn" || true
docker run --rm -v "$PWD/dev":/d alpine sh -c 'mkdir -p /d/jf-config/data/plugins/JellySuggest_1.0.0.0 && cp /d/out/plugin/Jellyfin.Plugin.JellySuggest.dll /d/jf-config/data/plugins/JellySuggest_1.0.0.0/ && chown -R 1000:1000 /d/jf-config/data/plugins/JellySuggest_1.0.0.0'
cd dev && docker compose restart jellyfin >/dev/null 2>&1
for i in $(seq 1 60); do curl -s --max-time 2 http://127.0.0.1:18096/System/Info/Public | grep -q Version && break; sleep 2; done
echo "deployed"
