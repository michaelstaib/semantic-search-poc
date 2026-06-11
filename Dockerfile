FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

COPY global.json .
COPY src/SemanticSearchPoc.csproj src/
RUN dotnet restore src/SemanticSearchPoc.csproj

COPY src/ src/
RUN dotnet publish src/SemanticSearchPoc.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY --from=build /source/src/gateway.far .
EXPOSE 8080
ENTRYPOINT ["dotnet", "SemanticSearchPoc.dll"]
