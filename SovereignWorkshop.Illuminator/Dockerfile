FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["SovereignWorkshop.Illuminator/SovereignWorkshop.Illuminator.csproj", "SovereignWorkshop.Illuminator/"]
RUN dotnet restore "SovereignWorkshop.Illuminator/SovereignWorkshop.Illuminator.csproj"
COPY . .
WORKDIR "/src/SovereignWorkshop.Illuminator"
RUN dotnet build "./SovereignWorkshop.Illuminator.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./SovereignWorkshop.Illuminator.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "SovereignWorkshop.Illuminator.dll"]
