namespace Legacy.Server.Domain;

public sealed record PasswordCredential(
    string Algorithm,
    int Iterations,
    string Salt,
    string Hash);

public sealed record Account(
    int Id,
    string Username,
    PasswordCredential Password,
    bool EulaAccepted,
    DateTimeOffset CreatedAt);
