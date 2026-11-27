# Builds the plugin zip that Jellyfin installs. Run it with:
#   docker compose run --rm package
# The zip and its MD5 checksum (for manifest.json) end up in ./dist.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Jellyfin.Plugin.JellySuggest/Jellyfin.Plugin.JellySuggest.csproj src/Jellyfin.Plugin.JellySuggest/
RUN dotnet restore src/Jellyfin.Plugin.JellySuggest
COPY src/ src/
RUN dotnet publish src/Jellyfin.Plugin.JellySuggest -c Release -o /out --no-restore

FROM alpine:3 AS package
RUN apk add --no-cache zip
COPY --from=build /out/Jellyfin.Plugin.JellySuggest.dll /pkg/
COPY src/Jellyfin.Plugin.JellySuggest/Jellyfin.Plugin.JellySuggest.csproj /csproj
RUN VERSION=$(sed -n 's:.*<AssemblyVersion>\(.*\)</AssemblyVersion>.*:\1:p' /csproj) \
 && cd /pkg && zip -qX "/jellysuggest_${VERSION}.zip" Jellyfin.Plugin.JellySuggest.dll \
 && md5sum "/jellysuggest_${VERSION}.zip" | cut -d' ' -f1 > "/jellysuggest_${VERSION}.zip.md5"

# `docker compose run --rm package` copies the result into ./dist.
CMD ["sh", "-c", "cp /jellysuggest_* /dist/ && ls -l /dist && cat /dist/*.md5"]
