namespace Alexandria.Core;

/// <summary>
/// A last-writer-wins register (R-1): a value stored with the HLC of the write that set it, which
/// is also the register's <c>UpdatedHlc</c>, or one entry of <c>FieldHlcs</c> where fields merge
/// separately (R-2). A removal is a value like any other (R-3): a register that holds
/// <c>Role = None</c>, <c>IsMember = false</c>, <c>IsAssigned = false</c>, <c>IsRevoked = true</c>
/// or <c>IsAllowed = false</c> is a removed relation, still held with its HLC so that a concurrent
/// re-add has something to be compared with. <see cref="Removable{T}"/> expresses the same for a
/// value that has no removed member of its own. Which write a register keeps is R-1, not a
/// property of this type.
/// </summary>
public readonly record struct Register<T>(T Value, Hlc Hlc);

/// <summary>
/// A value or the removed value (R-3), for a register whose value type has no "none" of its own.
/// Removal is held, never expressed by absence.
/// </summary>
public readonly record struct Removable<T>
{
    private Removable(bool isRemoved, T? value)
    {
        IsRemoved = isRemoved;
        Value = value;
    }

    /// <summary>The removed value.</summary>
    public static Removable<T> Removed { get; } = new(true, default);

    public bool IsRemoved { get; }

    /// <summary>The value; the default of <typeparamref name="T"/> when removed.</summary>
    public T? Value { get; }

    public static Removable<T> Of(T value) => new(false, value);

    public override string ToString() => IsRemoved ? "(removed)" : $"{Value}";
}
