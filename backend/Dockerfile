# The API as Render runs it. Build from the repository root: docker build -f backend/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY backend/Verity.Api .
# Compiled ahead of time, because Render Free starts the API cold after every quiet spell.
RUN dotnet publish -c Release --use-current-runtime --self-contained false -p:PublishReadyToRun=true -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# VERITY_API_DB names this file, so the database's certificate is still checked in full.
COPY supabase/prod-ca-2021.crt .
ENV ASPNETCORE_HTTP_PORTS=10000
USER $APP_UID
ENTRYPOINT ["dotnet", "Verity.Api.dll"]
