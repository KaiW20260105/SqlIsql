namespace SqlIsql.Core;

/// <summary>Identifies one user session (one dedicated physical connection, owned by one tab).</summary>
public readonly record struct SessionId(Guid Value)
{
    public static SessionId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("N");
}

/// <summary>Identifies one query tab.</summary>
public readonly record struct TabId(Guid Value)
{
    public static TabId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("N");
}

/// <summary>Identifies a saved connection profile.</summary>
public readonly record struct ProfileId(Guid Value)
{
    public static ProfileId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("N");
}
