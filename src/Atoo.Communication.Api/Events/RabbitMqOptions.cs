using RabbitMQ.Client;

namespace Atoo.Communication.Api.Events;

/// <summary>
/// Connexion à RabbitMQ (section <c>RabbitMq</c>). Le mot de passe vient
/// toujours de l'environnement ou des secrets locaux, jamais d'un fichier.
/// </summary>
public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    /// <summary>Faux : le service ne lit aucune file (tests HTTP seuls).</summary>
    public bool Enabled { get; set; } = true;

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 5672;
    public string VirtualHost { get; set; } = string.Empty;
    public string UserName { get; set; } = "communication";
    public string Password { get; set; } = string.Empty;

    /// <summary>Messages non confirmés à la fois, par file (règle commune : entre 10 et 50).</summary>
    public ushort Prefetch { get; set; } = 20;

    /// <summary>
    /// Les files du service, créées par atoo-infra (le service n'en déclare
    /// aucune). Toutes passent par le même traitement : les droits du
    /// personnel (catalogue) et les séjours (réservations).
    /// </summary>
    public string[] Queues { get; set; } = ["communication.catalogue-events", "communication.reservation-events"];

    /// <summary>Connexion avec reconnexion automatique ; le nom apparaît dans la console de RabbitMQ.</summary>
    internal ConnectionFactory CreateFactory(string clientName) => new()
    {
        HostName = Host,
        Port = Port,
        VirtualHost = VirtualHost,
        UserName = UserName,
        Password = Password,
        ClientProvidedName = clientName,
        AutomaticRecoveryEnabled = true,
    };

    /// <remarks>
    /// Seulement des files <c>communication.*</c> : une erreur de configuration ne
    /// doit pas faire lire au service les messages destinés à un autre.
    /// </remarks>
    internal bool IsValid() =>
        !Enabled
        || (!string.IsNullOrWhiteSpace(Host)
            && Port is > 0 and < 65536
            && !string.IsNullOrWhiteSpace(VirtualHost)
            && !string.IsNullOrWhiteSpace(UserName)
            && !string.IsNullOrEmpty(Password)
            && Prefetch is >= 10 and <= 50
            && Queues.Length > 0
            && Queues.All(q => q.StartsWith("communication.", StringComparison.Ordinal)));
}
