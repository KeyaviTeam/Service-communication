namespace Atoo.Communication.Api.Calls.Domain;

/// <summary>
/// Point d'appel d'un hôtel : « Réception », « Room service »… Le voyageur
/// appelle une ligne, jamais une personne.
/// </summary>
public sealed class CallLine
{
    public const int MaxNameLength = 60;
    public const int MaxMembers = 50;
    public static readonly TimeSpan MinRingTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxRingTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultRingTimeout = TimeSpan.FromSeconds(25);

    private readonly List<LineMember> _members = [];

    private CallLine()
    {
        // Pour Entity Framework.
    }

    public Guid Id { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public string Name { get; private set; } = string.Empty;

    /// <summary>
    /// Ligne appelée par le bouton « Appeler » du voyageur. Une seule par
    /// hôtel (garanti en base par un index unique).
    /// </summary>
    public bool IsGuestEntry { get; private set; }

    public int RingTimeoutSeconds { get; private set; }

    /// <summary>Ligne qui sonne en renfort si personne ne décroche à temps.</summary>
    public Guid? BackupLineId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<LineMember> Members => _members;

    public TimeSpan RingTimeout => TimeSpan.FromSeconds(RingTimeoutSeconds);

    public static CallLine Create(Guid establishmentId, string name, bool isGuestEntry, TimeSpan ringTimeout, DateTimeOffset now)
    {
        var line = new CallLine
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = establishmentId,
            IsGuestEntry = isGuestEntry,
            CreatedAt = now,
        };
        line.Rename(name, now);
        line.SetRingTimeout(ringTimeout, now);
        return line;
    }

    public void Rename(string name, DateTimeOffset now)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxNameLength)
        {
            throw Invalid($"Le nom d'une ligne doit faire de 1 à {MaxNameLength} caractères.");
        }
        Name = trimmed;
        UpdatedAt = now;
    }

    public void SetRingTimeout(TimeSpan timeout, DateTimeOffset now)
    {
        if (timeout < MinRingTimeout || timeout > MaxRingTimeout)
        {
            throw Invalid($"Le délai de sonnerie doit être compris entre {MinRingTimeout.TotalSeconds} et {MaxRingTimeout.TotalSeconds} secondes.");
        }
        // Secondes entières : un délai au dixième de seconde n'aurait aucun sens au téléphone.
        RingTimeoutSeconds = (int)timeout.TotalSeconds;
        UpdatedAt = now;
    }

    public void SetGuestEntry(bool isGuestEntry, DateTimeOffset now)
    {
        IsGuestEntry = isGuestEntry;
        UpdatedAt = now;
    }

    /// <summary>Choisit (ou retire, avec <c>null</c>) la ligne de secours.</summary>
    public void SetBackup(CallLine? backup, DateTimeOffset now)
    {
        if (backup is not null)
        {
            if (backup.Id == Id)
            {
                throw Invalid("Une ligne ne peut pas être sa propre ligne de secours.");
            }
            if (backup.EstablishmentId != EstablishmentId)
            {
                throw Invalid("La ligne de secours doit appartenir au même hôtel.");
            }
        }
        BackupLineId = backup?.Id;
        UpdatedAt = now;
    }

    /// <summary>Remplace la liste des membres (doublons ignorés).</summary>
    public void ReplaceMembers(IEnumerable<Guid> employeeIds, DateTimeOffset now)
    {
        var wanted = employeeIds.Distinct().ToList();
        if (wanted.Count > MaxMembers)
        {
            throw Invalid($"Une ligne compte au plus {MaxMembers} membres.");
        }

        // On garde les membres déjà présents (et leur date d'ajout), on
        // retire les absents, on ajoute les nouveaux.
        _members.RemoveAll(m => !wanted.Contains(m.EmployeeId));
        foreach (var employeeId in wanted.Where(id => _members.All(m => m.EmployeeId != id)))
        {
            _members.Add(new LineMember(Id, employeeId, now));
        }
        UpdatedAt = now;
    }

    public bool HasMember(Guid employeeId) => _members.Any(m => m.EmployeeId == employeeId);

    private static RuleException Invalid(string message) => new(RuleCode.InvalidLineSettings, message);
}

/// <summary>Employé affecté à une ligne.</summary>
public sealed class LineMember
{
    private LineMember()
    {
        // Pour Entity Framework.
    }

    public LineMember(Guid lineId, Guid employeeId, DateTimeOffset addedAt)
    {
        LineId = lineId;
        EmployeeId = employeeId;
        AddedAt = addedAt;
    }

    public Guid LineId { get; private set; }

    /// <summary>Identifiant public de l'employé (le <c>sub</c> de son jeton).</summary>
    public Guid EmployeeId { get; private set; }

    public DateTimeOffset AddedAt { get; private set; }
}
