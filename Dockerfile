FROM docker.io/library/node:22-bookworm-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb AS frontend
WORKDIR /source/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.401-noble@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS publish
WORKDIR /source
COPY PhotoViewer.csproj packages.lock.json ./
RUN dotnet restore --locked-mode
COPY Program.cs ViewerSettings.cs ./
COPY Endpoints/ Endpoints/
COPY Middleware/ Middleware/
COPY Services/ Services/
COPY Storage/ Storage/
COPY --from=frontend /source/wwwroot/ wwwroot/
RUN dotnet publish -c Release --no-restore -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.12-noble@sha256:222759b391a1aaf241166672c8f99b2d4ada452e7b5319f3c6e8f265a37b5ad4 AS runtime
WORKDIR /app
COPY --from=publish /out/ ./
RUN install -d -m 0700 -o 10001 -g 10001 /data
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_TEMP=/data \
    PHOTOVIEWER__DATADIRECTORY=/data \
    DOTNET_GCHeapHardLimit=0x8000000 \
    DOTNET_EnableDiagnostics=0
USER 10001:10001
EXPOSE 8080
ENTRYPOINT ["dotnet", "PhotoViewer.dll"]
