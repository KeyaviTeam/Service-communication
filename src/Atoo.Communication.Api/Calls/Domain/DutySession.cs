namespace Atoo.Communication.Api.Calls.Domain;

public enum DutyEndReason
{
    /// <summary>L'employé a quitté son service.</summary>
    Manual,

    /// <summary>L'employé a repris son service sur un autre poste.</summary>
    Replaced,

    /// <summary>Le poste utilisé a été révoqué par l'hôtel.</summary>
    DeviceRevoked,
}

/// <summary>
/// « Je prends les appels » : période pendant laquelle un employé peut
/// sonner, depuis un poste autorisé.
/// </summary>
/// <remarks>
/// Un service oublié ne doit pas faire sonner un poste éteint ou abandonné.
/// Il s'arrête donc tout seul de deux façons : 12 h au plus, et le poste
/// cesse de sonner dès qu'il ne donne plus signe de vie depuis 90 s
/// (application fermée, réseau coupé, batterie vide).
/// </remarks>
public sealed class DutySession
{
    public static readonly TimeSpan MaxLength = TimeSpan.FromHours(12);
    public static readonly TimeSpan HeartbeatTolerance = TimeSpan.FromSeconds(90);

    private DutySession()
    {
        // Pour Entity Framework.
    }

    public Guid Id { get; private set; }
    public Guid EmployeeId { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public Guid DeviceId { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset LastSeenAt { get; private set; }

    /// <summary>Fin automatique au plus tard.</summary>
    public DateTimeOffset EndsAt { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }
    public DutyEndReason? EndReason { get; private set; }

    public static DutySession Start(Guid employeeId, CallDevice device, DateTimeOffset now)
    {
        if (device.IsRevoked)
        {
            throw new RuleException(RuleCode.DeviceNotAuthorized, "Ce poste a été révoqué.");
        }
        return new DutySession
        {
            Id = Guid.CreateVersion7(now),
            EmployeeId = employeeId,
            EstablishmentId = device.EstablishmentId,
            DeviceId = device.Id,
            StartedAt = now,
            LastSeenAt = now,
            EndsAt = now + MaxLength,
        };
    }

    /// <summary>Le service est-il en cours (ni quitté, ni arrivé à son terme) ?</summary>
    public bool IsActive(DateTimeOffset now) => EndedAt is null && now < EndsAt;

    /// <summary>Le poste peut-il sonner maintenant ?</summary>
    public bool IsRingable(DateTimeOffset now) => IsActive(now) && now - LastSeenAt <= HeartbeatTolerance;

    /// <summary>Signe de vie du poste, envoyé régulièrement par l'application.</summary>
    public void Heartbeat(DateTimeOffset now)
    {
        if (!IsActive(now))
        {
            throw new RuleException(RuleCode.DutyNotActive, "Ce service est terminé : reprenez votre service.");
        }
        LastSeenAt = now;
    }

    public void End(DutyEndReason reason, DateTimeOffset now)
    {
        if (EndedAt is not null)
        {
            return;
        }
        EndedAt = now;
        EndReason = reason;
    }
}
