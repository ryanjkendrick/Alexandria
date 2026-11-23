namespace Alexandria.Core;

/// <summary>
/// A last-writer-wins register (R-1): a value stored with the HLC of the write that set it, which
/// is also the register's <c>UpdatedHlc</c>, or one entry of <c>FieldHlcs</c> where fields merge
/// separately (R-2). A removal is a value like any other (R-3), and each relation row names its
/// own: <c>Role = None</c>, <c>IsMember = false</c>, <c>IsAssigned = false</c>,
/// <c>IsRevoked = true</c>, <c>IsAllowed = false</c>. A register holding one is a removed relation,
/// still held with its HLC so that a concurrent re-add has something to be compared with. Which
/// write a register keeps is R-1, not a property of this type.
/// </summary>
public readonly record struct Register<T>(T Value, Hlc Hlc);

/// <summary>
/// A field an update writes, with the value it writes, which may be a removed or empty value; a
/// field the update leaves alone is written as null, not as a value.
/// </summary>
public readonly record struct FieldValue<T>(T Value);
