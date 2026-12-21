FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine
COPY . /src
WORKDIR /src/Executables/Auth
RUN dotnet publish -c Release -o /src/bin/core -r linux-musl-x64 --no-self-contained -p:PublishSingleFile=true -p:PublishReadyToRun=true

FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine
COPY --from=0 /src/bin/core /app
WORKDIR /app
# the HTTP of the calls from the game: internal network only, never published (the game's Auth__BaseUrl points here)
ENV ASPNETCORE_URLS=http://+:5000
ENTRYPOINT ["/app/QuantumCore.Auth"]
