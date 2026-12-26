# Build stage: restore and publish with the .NET 8 SDK.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY EventRegistration.csproj ./
RUN dotnet restore EventRegistration.csproj
COPY . .
RUN dotnet publish EventRegistration.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# Runtime stage: only the ASP.NET Core runtime and the published app.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_NOLOGO=1 \
    PORT=8080
COPY --from=build /app/publish .
# The aspnet image ships a non-root "app" user.
USER $APP_UID
EXPOSE 8080
# Program.cs binds to http://0.0.0.0:$PORT (Render sets PORT; 8080 otherwise).
ENTRYPOINT ["dotnet", "EventRegistration.dll"]
