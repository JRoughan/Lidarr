# syntax=docker/dockerfile:1
FROM node:24-bookworm-slim AS frontend
WORKDIR /src
COPY package.json yarn.lock .yarnrc ./
RUN yarn install --frozen-lockfile --non-interactive
COPY frontend ./frontend
COPY tsconfig.json ./
RUN yarn webpack --config frontend/build/webpack.config.js --env production

FROM frontend AS frontend-tests
RUN yarn eslint frontend/src/Spotarr frontend/src/Statistics frontend/src/Store/Actions/statisticsActions.ts frontend/src/Utilities/Number/formatPercent.ts frontend/src/Components/Page/Page.js frontend/src/Components/Page/Header/PageHeader.js frontend/src/App/AppRoutes.js frontend/src/Components/Page/Sidebar/PageSidebar.js frontend/src/Components/keyboardShortcuts.js frontend/src/Settings/UI/UISettings.js frontend/src/Artist/Details/ArtistDetails.js frontend/src/Album/Details/AlbumDetails.js frontend/src/Album/Details/AlbumDetailsMedium.js frontend/src/Album/Details/TrackRow.js \
    && touch /frontend-validated

FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble AS backend
WORKDIR /src
COPY global.json ./
COPY src ./src
COPY Logo ./Logo
ARG TARGETARCH=amd64
RUN case "$TARGETARCH" in amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; *) exit 1 ;; esac \
    && dotnet publish src/NzbDrone.Console/Lidarr.Console.csproj -c Release -f net10.0 -r "$rid" \
       --self-contained false -o /out -p:RuntimeIdentifiers="$rid" -p:Platform=Posix \
       -p:EnableAnalyzers=false -p:AssemblyVersion=4.0.0.1 -p:AssemblyConfiguration=spotarr-nightly \
    && dotnet publish src/NzbDrone.Mono/Lidarr.Mono.csproj -c Release -f net10.0 -r "$rid" \
       --self-contained false -o /out -p:RuntimeIdentifiers="$rid" -p:EnableAnalyzers=false \
       -p:AssemblyVersion=4.0.0.1 -p:AssemblyConfiguration=spotarr-nightly

FROM backend AS validation
RUN apt-get update && apt-get install -y --no-install-recommends python3 python3-yaml \
    && rm -rf /var/lib/apt/lists/*
COPY scripts ./scripts
COPY --from=frontend-tests /frontend-validated /frontend-validated
RUN dotnet build src/NzbDrone.Mono/Lidarr.Mono.csproj -m:1 -nr:false -p:EnableAnalyzers=false -p:RuntimeIdentifiers=linux-x64 \
    && dotnet build src/NzbDrone.Core.Test/Lidarr.Core.Test.csproj -m:1 -nr:false -p:EnableAnalyzers=false -p:RuntimeIdentifiers=linux-x64 \
    && cp /out/Lidarr.Mono.* /out/*Mono.Unix* _tests/net10.0/ \
    && dotnet vstest _tests/net10.0/Lidarr.Core.Test.dll "/TestCaseFilter:$(cat scripts/core-test-filter.txt)" \
    && python3 -m unittest discover -s scripts -p 'test_*.py' -v

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble AS runtime
RUN apt-get update && apt-get install -y --no-install-recommends python3 libchromaprint1 mediainfo curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /config /data/downloads /data/music /app/bin \
    && chown -R 1000:1000 /config /data /app
WORKDIR /app/bin
COPY --from=backend /out/ ./
RUN chmod 755 /app/bin/fpcalc
COPY --from=frontend /src/_output/UI/ ./UI/
COPY LICENSE.md ./
COPY scripts/package_info /app/package_info
COPY scripts/container_start.py /opt/spotarr/container_start.py
COPY spotarr-upstream.json /opt/spotarr/upstream.json
COPY src/NzbDrone.Core/Datastore/Migration/ /opt/spotarr/migrations/
RUN python3 -c 'import pathlib,re,json; p=pathlib.Path("/opt/spotarr"); versions=[int(f.name.split("_")[0]) for f in (p/"migrations").glob("[0-9]*_*.cs")]; (p/"schema.json").write_text(json.dumps({"upstream":max(versions),"spotarr":1}))'
ENV LIDARR__APP__INSTANCENAME=Spotarr \
    LIDARR__UPDATE__BRANCH=nightly \
    LIDARR__UPDATE__MECHANISM=Docker \
    LIDARR__UPDATE__AUTOMATICALLY=false \
    DOTNET_EnableDiagnostics=0
USER 1000:1000
EXPOSE 8686
VOLUME ["/config", "/data"]
HEALTHCHECK --interval=30s --timeout=5s --start-period=90s --retries=3 CMD curl -fsS http://localhost:8686/ping || exit 1
ENTRYPOINT ["python3", "/opt/spotarr/container_start.py"]
CMD ["dotnet", "/app/bin/Lidarr.dll", "-nobrowser", "-data=/config"]
