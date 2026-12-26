using Microsoft.Diagnostics.Runtime;

namespace DotNetVariableDumper.Services;

/// <summary>
/// Hides whether a field is static, thread-static or on an object, so that
/// <see cref="LiveValueReader"/> needs only one set of formatting rules.
/// </summary>
internal interface IFieldReader
{
    /// <summary>
    /// False when the field's memory cannot be read, which is common in partial dump files.
    /// ClrMD returns 0 in that case, so this must be checked to avoid reporting made-up values.
    /// </summary>
    bool IsReadable { get; }

    T Read<T>() where T : unmanaged;

    ClrObject ReadObject();

    ClrValueType ReadStruct();
}

internal static class MemoryExtensions
{
    public static bool CanRead(this ClrRuntime runtime, ulong address) =>
        address != 0 && runtime.DataTarget.DataReader.Read(address, out byte _);
}

/// <summary>Reads a static field in one AppDomain.</summary>
internal sealed class StaticFieldReader(ClrStaticField field, ClrAppDomain domain) : IFieldReader
{
    public bool IsReadable => domain.Runtime.CanRead(field.GetAddress(domain));

    public T Read<T>() where T : unmanaged => field.Read<T>(domain);

    public ClrObject ReadObject() => field.ReadObject(domain);

    public ClrValueType ReadStruct() => field.ReadStruct(domain);
}

/// <summary>Reads a [ThreadStatic] field as one thread sees it.</summary>
internal sealed class ThreadStaticFieldReader(ClrThreadStaticField field, ClrThread thread) : IFieldReader
{
    public bool IsReadable => thread.Runtime.CanRead(field.GetAddress(thread));

    public T Read<T>() where T : unmanaged => field.Read<T>(thread);

    public ClrObject ReadObject() => field.ReadObject(thread);

    public ClrValueType ReadStruct() => field.ReadStruct(thread);
}

/// <summary>
/// Reads an instance field. <paramref name="interior"/> is true when the address points into a
/// struct, which has no object header to skip.
/// </summary>
internal sealed class InstanceFieldReader(ClrInstanceField field, ulong address, bool interior) : IFieldReader
{
    public bool IsReadable => field.ContainingType.Heap.Runtime.CanRead(field.GetAddress(address, interior));

    public T Read<T>() where T : unmanaged => field.Read<T>(address, interior);

    public ClrObject ReadObject() => field.ReadObject(address, interior);

    public ClrValueType ReadStruct() => field.ReadStruct(address, interior);
}

/// <summary>Reads a value at a raw address: an array element or the contents of a boxed value.</summary>
internal sealed class AddressReader(ClrHeap heap, ulong address, ClrType type) : IFieldReader
{
    public bool IsReadable => heap.Runtime.CanRead(address);

    public T Read<T>() where T : unmanaged => heap.Runtime.DataTarget.DataReader.Read<T>(address);

    public ClrObject ReadObject() => heap.GetObject(heap.Runtime.DataTarget.DataReader.ReadPointer(address));

    public ClrValueType ReadStruct() => ClrValueType.FromAddress(address, type);
}
