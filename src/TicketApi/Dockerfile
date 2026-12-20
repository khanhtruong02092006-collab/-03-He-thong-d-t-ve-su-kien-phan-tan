# Stage 1: Build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Shared/Shared.csproj src/Shared/
COPY src/TicketApi/TicketApi.csproj src/TicketApi/
RUN dotnet restore src/TicketApi/TicketApi.csproj

COPY src/Shared/ src/Shared/
COPY src/TicketApi/ src/TicketApi/
RUN dotnet publish src/TicketApi/TicketApi.csproj -c Release -o /app/publish --no-restore

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "TicketApi.dll"]
