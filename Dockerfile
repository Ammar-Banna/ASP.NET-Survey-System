# syntax=docker/dockerfile:1
# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/SurveySystem.Web/SurveySystem.Web.csproj src/SurveySystem.Web/
RUN dotnet restore src/SurveySystem.Web/SurveySystem.Web.csproj
COPY src/ src/
RUN dotnet publish src/SurveySystem.Web/SurveySystem.Web.csproj -c Release -o /app --no-restore /p:UseAppHost=false

# ---- runtime: Ubuntu chiseled (no shell, no package manager), non-root, ICU for Arabic ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=1 \
    DOTNET_GCHeapAffinitizeMask=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "SurveySystem.Web.dll"]
