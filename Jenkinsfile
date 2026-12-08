// ---------------------------------------------------------------------------
// Service-communication : tests, image Docker sur GHCR, déploiement sur le VPS.
//
// Branche dev -> environnement dev : l'image ghcr.io/keyaviteam/atoo-communication
// (tags dev et dev-<commit>) est publiée, puis la plateforme d'atoo-infra
// (/docker/atoo/dev/platform, profil « dotnet ») la récupère : le conteneur
// communication-migrations applique les migrations (bundle EF de l'image, compte
// propriétaire des tables), puis le service redémarre.
// Les autres branches passent seulement les tests.
//
// Identifiants Jenkins (mêmes que les autres dépôts) :
//   ghcr-atoo         utilisateur + jeton GitHub (write:packages)
//   atoo-vps-deploy   clé SSH de l'utilisateur deploy du VPS
//
// L'agent a besoin de Docker (Testcontainers, image) ; le SDK .NET est
// installé dans l'espace de travail à la version de global.json.
// ---------------------------------------------------------------------------
pipeline {
    agent any

    environment {
        IMAGE        = 'ghcr.io/keyaviteam/atoo-communication'
        VPS_HOST     = '187.7.18.52'
        VPS_USER     = 'deploy'
        DOTNET_ROOT  = "${WORKSPACE}/.dotnet"
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_NOLOGO = '1'
        // Le conteneur Jenkins n'a pas libicu : .NET tourne sans données de
        // langue (le code n'utilise que InvariantCulture). Tests seulement :
        // l'image du service, elle, a ses propres bibliothèques.
        DOTNET_SYSTEM_GLOBALIZATION_INVARIANT = '1'
    }

    options {
        timeout(time: 30, unit: 'MINUTES')
        buildDiscarder(logRotator(numToKeepStr: '20'))
        disableConcurrentBuilds()
    }

    // Jenkins n'écoute que sur 127.0.0.1 du VPS : pas de webhook GitHub
    // possible. Il regarde la branche toutes les 5 minutes et lance le job
    // s'il y a un nouveau commit (actif après le premier lancement manuel).
    triggers {
        pollSCM('H/5 * * * *')
    }

    stages {
        stage('Contexte') {
            steps {
                script {
                    env.DEPLOY_ENV = deployEnv()
                    env.IMAGE_TAG  = "${env.DEPLOY_ENV ?: 'ci'}-${env.GIT_COMMIT.take(8)}"
                    echo "Branche ${branchName()} -> environnement ${env.DEPLOY_ENV ?: 'aucun (tests seuls)'}"
                }
            }
        }

        stage('Tests') {
            steps {
                sh '''
                    curl -sSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
                    bash dotnet-install.sh --jsonfile global.json --install-dir "$DOTNET_ROOT"
                    "$DOTNET_ROOT/dotnet" test Atoo.Communication.slnx --logger "trx;LogFileName=tests.trx" --results-directory test-results
                '''
            }
        }

        stage('Image') {
            when { expression { env.DEPLOY_ENV } }
            steps {
                withCredentials([usernamePassword(credentialsId: 'ghcr-atoo',
                        usernameVariable: 'REG_USER', passwordVariable: 'REG_PASSWORD')]) {
                    // Tag immuable (dev-1a2b3c4d) + tag glissant de l'environnement (dev).
                    sh '''
                        echo "$REG_PASSWORD" | docker login ghcr.io -u "$REG_USER" --password-stdin
                        docker build -t "$IMAGE:$IMAGE_TAG" -t "$IMAGE:$DEPLOY_ENV" .
                        docker push "$IMAGE:$IMAGE_TAG"
                        docker push "$IMAGE:$DEPLOY_ENV"
                    '''
                }
            }
        }

        stage('Déploiement') {
            when { expression { env.DEPLOY_ENV } }
            steps {
                sshagent(credentials: ['atoo-vps-deploy']) {
                    // Migrations d'abord (communication-migrations), le service ensuite : compose
                    // attend la réussite des migrations avant de le relancer.
                    // Retour arrière sur le VPS :
                    //   COMMUNICATION_TAG=dev-<commit> docker compose up -d communication
                    sh '''
                        ssh -o StrictHostKeyChecking=accept-new "$VPS_USER@$VPS_HOST" \
                            "cd /docker/atoo/$DEPLOY_ENV/platform \
                             && docker compose pull communication communication-migrations \
                             && docker compose up -d communication"
                    '''
                }
            }
        }
    }

    post {
        always { archiveArtifacts artifacts: 'test-results/*.trx', allowEmptyArchive: true }
        failure { echo 'Échec : résultats des tests (test-results/) ; sur le VPS, docker compose logs communication-migrations communication.' }
    }
}

// Fonctionne en job Pipeline simple (GIT_BRANCH=origin/dev) comme en
// Multibranch (BRANCH_NAME=dev).
def branchName() {
    return (env.BRANCH_NAME ?: env.GIT_BRANCH ?: '').replaceFirst('^origin/', '')
}

def deployEnv() {
    switch (branchName()) {
        case 'dev':     return 'dev'
        // case 'staging': return 'staging'
        // case 'main':    return 'prod'
        default:        return ''
    }
}
