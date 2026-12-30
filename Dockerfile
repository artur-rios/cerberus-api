FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet restore src/Presentation/ArturRios.Cerberus.WebApi/ArturRios.Cerberus.WebApi.csproj
RUN dotnet publish src/Presentation/ArturRios.Cerberus.WebApi/ArturRios.Cerberus.WebApi.csproj \
    --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS runtime
WORKDIR /app
COPY --from=build /publish ./
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "ArturRios.Cerberus.WebApi.dll"]
