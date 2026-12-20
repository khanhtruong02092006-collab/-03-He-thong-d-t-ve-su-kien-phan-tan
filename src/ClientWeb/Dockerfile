# Stage 1: Build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/ClientWeb/ClientWeb.csproj src/ClientWeb/
RUN dotnet restore src/ClientWeb/ClientWeb.csproj

COPY src/ClientWeb/ src/ClientWeb/
RUN dotnet publish src/ClientWeb/ClientWeb.csproj -c Release -o /app/publish --no-restore

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ClientWeb.dll"]
