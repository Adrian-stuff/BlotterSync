FROM node:22-bookworm-slim AS node

FROM node AS portal-build
WORKDIR /src/portal
COPY portal/package.json portal/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY portal/ ./
RUN npm run build -- --outDir /out/portal

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
COPY --from=node /usr/local/ /usr/local/
WORKDIR /src
COPY net8/BlotterSync/BlotterSync.csproj net8/BlotterSync/
RUN dotnet restore net8/BlotterSync/BlotterSync.csproj
COPY net8/BlotterSync/ net8/BlotterSync/
RUN dotnet publish net8/BlotterSync/BlotterSync.csproj --no-restore -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build --chown=app:app /out/ ./
COPY --from=portal-build --chown=app:app /out/portal/ ./wwwroot/portal/
RUN mkdir -p App_Data && chown app:app App_Data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "BlotterSync.dll"]
