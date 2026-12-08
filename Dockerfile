# Image du service Communication.
#
# Deux étapes : on compile avec le SDK complet, puis on ne garde que le
# runtime ASP.NET. L'image finale ne contient ni compilateur ni code source.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restauration d'abord, seule : tant que les .csproj ne changent pas, Docker
# réutilise cette couche et la reconstruction est bien plus rapide.
# .editorconfig aussi : il exempte le code généré (migrations) de l'analyse
# stricte. Sans lui, la compilation de l'image échoue alors qu'elle passe ailleurs.
COPY global.json Directory.Build.props .editorconfig ./
COPY src/Atoo.Communication.Api/Atoo.Communication.Api.csproj src/Atoo.Communication.Api/
RUN dotnet restore src/Atoo.Communication.Api/Atoo.Communication.Api.csproj

COPY src/ src/
RUN dotnet publish src/Atoo.Communication.Api/Atoo.Communication.Api.csproj \
    --configuration Release --no-restore --output /app

# Migrations : un « bundle » EF (exécutable autonome) qui crée ou met à jour
# les tables. Lancé au déploiement avec le compte communication_flyway, le seul qui
# peut modifier le schéma (voir le Jenkinsfile et atoo-infra/deploy) ; le
# service, lui, tourne avec communication_app. La chaîne de connexion factice sert
# seulement à construire le bundle : la vraie est donnée avec --connection.
# dotnet-ef est installé à part, dans /ef (même version que le manifeste
# du dépôt) : le manifeste n'est pas copié, l'image ne doit rien contenir
# des outils de développement (voir le test d'isolation dans tests/Security).
RUN dotnet tool install dotnet-ef --version 10.0.15 --tool-path /ef \
    && ConnectionStrings__Communication="Host=build;Database=build" \
       /ef/dotnet-ef migrations bundle --project src/Atoo.Communication.Api --configuration Release \
       --output /app/efbundle --force

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./

# Jamais en root : l'image officielle fournit l'utilisateur « app ». Une
# faille dans le service ne donnerait pas la main sur le conteneur entier.
USER $APP_UID

# Port HTTP interne. Le HTTPS est assuré par le reverse proxy du VPS, devant.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

# Le secret JWT n'est PAS dans l'image : il est fourni au lancement
# (variable d'environnement Atoo__Jwt__Secret).
ENTRYPOINT ["dotnet", "Atoo.Communication.Api.dll"]
