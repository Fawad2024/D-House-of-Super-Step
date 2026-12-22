using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Organizations;

/// <summary>A checkout point in a branch (Counter 1, Counter 2). Cashier shifts are opened on a counter.</summary>
public sealed class Counter : SoftDeletableEntity
{
    public const int CodeMaxLength = 10;
    public const int NameMaxLength = 50;

    private Counter()
    {
        Code = string.Empty;
        NormalizedCode = string.Empty;
        Name = string.Empty;
    }

    public Counter(Guid branchId, string code, string name, Guid? defaultWarehouseId = null)
        : this()
    {
        BranchId = Check.Id(branchId, "branch");
        Code = Check.Required(code, CodeMaxLength, "Counter code").ToUpperInvariant();
        NormalizedCode = Check.NormalizeKey(Code);
        Rename(name);
        DefaultWarehouseId = Check.OptionalId(defaultWarehouseId);
        IsActive = true;
    }

    public Guid BranchId { get; private set; }
    public string Code { get; private set; }
    public string NormalizedCode { get; private set; }
    public string Name { get; private set; }

    /// <summary>The warehouse that sales at this counter take stock from.</summary>
    public Guid? DefaultWarehouseId { get; private set; }
    public bool IsActive { get; private set; }

    public void Rename(string name) => Name = Check.Required(name, NameMaxLength, "Counter name");

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>A computer registered to run the application in a branch (identified by its Windows machine name).</summary>
public sealed class Terminal : SoftDeletableEntity
{
    public const int NameMaxLength = 50;
    public const int MachineNameMaxLength = 64;
    public const int KeyHashLength = 64;

    private Terminal()
    {
        Name = string.Empty;
        MachineName = string.Empty;
        NormalizedMachineName = string.Empty;
    }

    public Terminal(Guid branchId, string name, string machineName, Guid? counterId = null)
        : this()
    {
        BranchId = Check.Id(branchId, "branch");
        Name = Check.Required(name, NameMaxLength, "Terminal name");
        MachineName = Check.Required(machineName, MachineNameMaxLength, "Computer name");
        NormalizedMachineName = Check.NormalizeKey(MachineName);
        CounterId = Check.OptionalId(counterId);
        IsActive = true;
    }

    public Guid BranchId { get; private set; }
    public Guid? CounterId { get; private set; }
    public string Name { get; private set; }
    public string MachineName { get; private set; }
    public string NormalizedMachineName { get; private set; }
    public DateTime? LastSeenAtUtc { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>SHA-256 (hex) of the secret key a computer proves itself with in network mode; null on a standalone PC.</summary>
    public string? KeyHash { get; private set; }

    public void Touch(DateTime nowUtc) => LastSeenAtUtc = nowUtc;

    public void AssignCounter(Guid? counterId) => CounterId = Check.OptionalId(counterId);

    /// <summary>Moves the computer to another branch (its counter must then be one of that branch's).</summary>
    public void MoveTo(Guid branchId, Guid? counterId)
    {
        BranchId = Check.Id(branchId, "branch");
        CounterId = Check.OptionalId(counterId);
    }

    /// <summary>A new key replaces the old one, so a computer that was replaced or lost cannot connect any more.</summary>
    public void SetKeyHash(string? keyHash) =>
        KeyHash = keyHash is null ? null : keyHash.Length == KeyHashLength ? keyHash : throw new DomainException("A terminal key hash has 64 characters.");

    public void SetActive(bool active) => IsActive = active;
}
