FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/Orders.Api/Orders.Api.csproj src/Orders.Api/
COPY src/Gateway.Simulator/Gateway.Simulator.csproj src/Gateway.Simulator/
RUN dotnet restore src/Orders.Api && dotnet restore src/Gateway.Simulator
COPY src/ src/
RUN dotnet publish src/Orders.Api -c Release --no-restore -o /out/api \
 && dotnet publish src/Gateway.Simulator -c Release --no-restore -o /out/gateway

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS gateway
WORKDIR /app
COPY --from=build /out/gateway/ ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Gateway.Simulator.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build /out/api/ ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Orders.Api.dll"]
