# Stage 1: Build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Shared/Shared.csproj src/Shared/
COPY src/BookingWorker/BookingWorker.csproj src/BookingWorker/
RUN dotnet restore src/BookingWorker/BookingWorker.csproj

COPY src/Shared/ src/Shared/
COPY src/BookingWorker/ src/BookingWorker/
RUN dotnet publish src/BookingWorker/BookingWorker.csproj -c Release -o /app/publish --no-restore

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "BookingWorker.dll"]
