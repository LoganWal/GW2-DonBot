FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props ./
COPY DonBot.Api/DonBot.Api.csproj DonBot.Api/packages.lock.json DonBot.Api/
COPY GW2-DonBot/DonBot.csproj GW2-DonBot/packages.lock.json GW2-DonBot/
COPY DonBot.Core/DonBot.Core.csproj DonBot.Core/packages.lock.json DonBot.Core/
RUN dotnet restore DonBot.Api/DonBot.Api.csproj --locked-mode

COPY . .
RUN dotnet publish DonBot.Api/DonBot.Api.csproj -c Release -o /app/publish --no-restore /p:ErrorOnDuplicatePublishOutputFiles=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16 AS final
RUN apt-get update \
    && apt-get upgrade -y \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
# Elite Insights upgrades its user settings on first launch, before the API can create these paths.
RUN set -eu; umask 077; mkdir -p "$HOME/.config" "$HOME/.local/share"
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "DonBot.Api.dll"]
