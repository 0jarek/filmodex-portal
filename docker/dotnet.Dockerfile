FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY global.json Directory.*.props ./
COPY src src
RUN --mount=type=cache,target=/root/.nuget/packages \
    for app in Api Worker Migrations Backup; do \
        dotnet publish "src/Filmodex.$app" -c Release -o "/out/$app" --nologo || exit 1; \
    done

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
# Nowy wolumen na obrazki przejmuje właściciela i prawa z tego folderu.
RUN install -d -o $APP_UID -g $APP_UID -m 750 /pictures
USER $APP_UID

FROM base AS api
COPY --from=build /out/Api .
ENTRYPOINT ["dotnet", "Filmodex.Api.dll"]

FROM base AS worker
COPY --from=build /out/Worker .
ENTRYPOINT ["dotnet", "Filmodex.Worker.dll"]

FROM base AS migrations
COPY --from=build /out/Migrations .
ENTRYPOINT ["dotnet", "Filmodex.Migrations.dll"]

# Kopie potrzebują pg_dump w tej samej wersji co baza, dlatego obraz powstaje z obrazu bazy.
FROM postgres:18 AS backup
COPY --from=mcr.microsoft.com/dotnet/runtime:10.0 /usr/share/dotnet /usr/share/dotnet
WORKDIR /app
COPY --from=build /out/Backup .
RUN install -d -o 1654 -g 1654 -m 750 /pictures
USER postgres
ENTRYPOINT ["/usr/share/dotnet/dotnet", "Filmodex.Backup.dll"]
