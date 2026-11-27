# Etapa 1: Compilación y publicación
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copia archivos de solución y proyectos para aprovechar caché de restauración
COPY ["InvoiceExtractorIA.sln", "./"]
COPY ["InvoiceExtractor.Core/InvoiceExtractor.Core.csproj", "InvoiceExtractor.Core/"]
COPY ["InvoiceExtractor.Infrastructure/InvoiceExtractor.Infrastructure.csproj", "InvoiceExtractor.Infrastructure/"]
COPY ["InvoiceExtractor.Web/InvoiceExtractor.Web.csproj", "InvoiceExtractor.Web/"]

RUN dotnet restore "InvoiceExtractor.Web/InvoiceExtractor.Web.csproj"

# Copia el resto del código fuente y publica en Release
COPY . .
WORKDIR "/src/InvoiceExtractor.Web"
RUN dotnet publish "InvoiceExtractor.Web.csproj" -c Release -o /app/publish /p:UseAppHost=false

# Etapa 2: Imagen final ligera de ejecución
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

# Librerías necesarias para ClosedXML (Excel) y zonas horarias en Linux
RUN apt-get update && apt-get install -y --no-install-recommends \
    fontconfig \
    libgdiplus \
    tzdata \
    && rm -rf /var/lib/apt/lists/*

# Configuración de red y entorno de producción
ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

EXPOSE 8080

COPY --from=build /app/publish .

# Usuario no-root por seguridad
RUN chown -R app:app /app
USER app

ENTRYPOINT ["dotnet", "InvoiceExtractor.Web.dll"]