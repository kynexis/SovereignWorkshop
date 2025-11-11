FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["SovereignWorkshop.Librarian/SovereignWorkshop.Librarian.csproj", "SovereignWorkshop.Librarian/"]
RUN dotnet restore "SovereignWorkshop.Librarian/SovereignWorkshop.Librarian.csproj"
COPY . .
WORKDIR "/src/SovereignWorkshop.Librarian"
RUN dotnet build "./SovereignWorkshop.Librarian.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./SovereignWorkshop.Librarian.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "SovereignWorkshop.Librarian.dll"]
