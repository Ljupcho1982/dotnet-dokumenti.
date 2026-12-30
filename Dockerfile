# Дигитализација на документи (.NET 8 + Tesseract). Изградба: docker compose build
FROM mcr.microsoft.com/dotnet/sdk:8.0-noble AS build
WORKDIR /src
COPY src/Dokumenti.Web/Dokumenti.Web.csproj src/Dokumenti.Web/
RUN dotnet restore src/Dokumenti.Web/Dokumenti.Web.csproj
COPY src/ src/
RUN dotnet publish src/Dokumenti.Web/Dokumenti.Web.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0-noble
RUN apt-get update && apt-get install -y --no-install-recommends \
      tesseract-ocr tesseract-ocr-mkd tesseract-ocr-eng tesseract-ocr-srp \
      poppler-utils imagemagick tzdata \
    && rm -rf /var/lib/apt/lists/*
ENV TZ=Europe/Skopje \
    ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    Dokumenti__KorenPodatoci=/data
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /data && chown -R app:app /data
USER app
VOLUME ["/data"]
EXPOSE 8080
ENTRYPOINT ["dotnet", "Dokumenti.Web.dll"]
