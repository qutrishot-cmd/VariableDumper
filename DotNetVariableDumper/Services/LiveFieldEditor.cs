using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DotNetVariableDumper.Models;
using Microsoft.Diagnostics.Runtime;

namespace DotNetVariableDumper.Services;

internal enum LiveStorage
{
    Static,
    ThreadStatic,
    Instance,
}

/// <summary>
/// Identifies a field by what it is, not by its address: the garbage collector moves objects,
/// so an address from the last dump may belong to something else by the time of the edit.
/// </summary>
internal sealed record LiveEditTarget(
    LiveStorage Storage, Version ClrVersion, ulong MethodTable, string FieldName, int FieldOffset, int FieldToken)
{
    public ulong AppDomain { get; init; }
    public int ManagedThreadId { get; init; }
    public ulong ObjectAddress { get; init; }
}

/// <summary>Writes field values into a running process.</summary>
internal static class LiveFieldEditor
{
    /// <summary>
    /// Finds the field again and overwrites it. <paramref name="target"/> must be a suspended
    /// connection, so that nothing moves between the lookup and the write.
    /// </summary>
    public static object Write(DataTarget target, Process process, FieldEntry entry, string text, bool force)
    {
        var edit = entry.Edit!;
        var where = (LiveEditTarget)edit.Target;
        object value = ValueParser.Parse(text, edit);

        var info = target.ClrVersions.FirstOrDefault(c => c.Version == where.ClrVersion) ?? throw Moved();
        using var runtime = info.CreateRuntime();
        var type = runtime.GetTypeByMethodTable(where.MethodTable) ?? throw Moved();
        var (reader, address) = Locate(runtime, type, where);

        string current = LiveValueReader.Format(reader.Reader, reader.Type, reader.ElementType);

        // After a collection, another object of the same type can sit at the old address. A changed
        // value is the only visible hint. Statics are found by name, so they do not need this.
        if (where.Storage == LiveStorage.Instance && !force && current != entry.Value)
            throw new ValueChangedException(current);

        byte[] bytes;
        if (value is string newText)
        {
            // Resizing would need a new object, which only the target's own runtime can create.
            var obj = reader.Reader.ReadObject();
            if (obj.IsNull || !obj.IsValid || obj.Type is not { IsString: true })
                throw Moved();
            int length = obj.AsString(int.MaxValue)?.Length ?? 0;
            if (newText.Length != length)
            {
                throw new DumperException(
                    $"Text in a running process must keep its length. Enter exactly {length:N0} characters " +
                    $"(you entered {newText.Length:N0}). You can pad shorter text with spaces.");
            }

            // A string is laid out as: method table pointer, 4-byte length, characters.
            address = obj.Address + (ulong)IntPtr.Size + sizeof(int);
            bytes = Encoding.Unicode.GetBytes(newText);
        }
        else
        {
            bytes = GetBytes(value);

            // Static structs live in a box on the heap, and the field itself only holds a pointer to
            // it. Writing the struct over that pointer would corrupt the process.
            if (reader.ElementType == ClrElementType.Struct)
                address = reader.Reader.ReadStruct().Address;

            // Final safety net: the address must hold exactly the value that the field reads as.
            // The process is suspended, so any difference means the address is wrong.
            var raw = new AddressReader(runtime.Heap, address, reader.Type ?? type);
            if (LiveValueReader.Format(raw, reader.Type, reader.ElementType) != current)
                throw new DumperException("The location of this field could not be confirmed, so nothing was written.");
        }

        WriteMemory(process, address, bytes);
        return value;
    }

    private readonly record struct Located(IFieldReader Reader, ClrType? Type, ClrElementType ElementType);

    private static (Located Field, ulong Address) Locate(ClrRuntime runtime, ClrType type, LiveEditTarget where)
    {
        switch (where.Storage)
        {
            case LiveStorage.Static:
            {
                var domain = runtime.AppDomains.FirstOrDefault(d => d.Address == where.AppDomain) ?? throw Moved();
                var field = type.StaticFields.FirstOrDefault(f => f.Token == where.FieldToken) ?? throw Moved();
                var reader = new StaticFieldReader(field, domain);
                return (new Located(reader, field.Type, field.ElementType), Check(reader, field.GetAddress(domain)));
            }

            case LiveStorage.ThreadStatic:
            {
                var thread = runtime.Threads.FirstOrDefault(t => t.IsAlive && t.ManagedThreadId == where.ManagedThreadId)
                    ?? throw new DumperException("The thread that owns this value has ended.");
                var field = type.ThreadStaticFields.FirstOrDefault(f => f.Token == where.FieldToken) ?? throw Moved();
                var reader = new ThreadStaticFieldReader(field, thread);
                return (new Located(reader, field.Type, field.ElementType), Check(reader, field.GetAddress(thread)));
            }

            default:
            {
                // During a collection objects may be half moved, so addresses cannot be trusted.
                if (!runtime.Heap.CanWalkHeap)
                    throw new DumperException("The process is in the middle of a garbage collection. Try again.");

                var obj = runtime.Heap.GetObject(where.ObjectAddress);
                if (!obj.IsValid || obj.Type?.MethodTable != where.MethodTable || !IsOnHeap(runtime.Heap, obj.Address))
                    throw Moved();
                var field = type.Fields.FirstOrDefault(f => f.Name == where.FieldName && f.Offset == where.FieldOffset)
                    ?? throw Moved();
                var reader = new InstanceFieldReader(field, obj.Address, interior: false);
                return (new Located(reader, field.Type, field.ElementType), Check(reader, field.GetAddress(obj.Address)));
            }
        }
    }

    /// <summary>
    /// True if the heap has an object starting at exactly this address. When the collector moves
    /// an object, an intact copy can stay behind in unused memory. That copy looks valid on its
    /// own, but editing it would do nothing, so the heap itself has to vouch for the address.
    /// </summary>
    private static bool IsOnHeap(ClrHeap heap, ulong address) =>
        heap.GetSegmentByAddress(address) is { } segment &&
        segment.EnumerateObjects().SkipWhile(o => o.Address < address).FirstOrDefault().Address == address;

    private static ulong Check(IFieldReader reader, ulong address) => reader.IsReadable ? address : throw Moved();

    private static DumperException Moved() =>
        new("This field is no longer where the last dump found it. Click Dump and try again.");

    private static byte[] GetBytes(object value) => value switch
    {
        bool v => [v ? (byte)1 : (byte)0],
        sbyte v => [unchecked((byte)v)],
        byte v => [v],
        char v => BitConverter.GetBytes(v),
        short v => BitConverter.GetBytes(v),
        ushort v => BitConverter.GetBytes(v),
        int v => BitConverter.GetBytes(v),
        uint v => BitConverter.GetBytes(v),
        long v => BitConverter.GetBytes(v),
        ulong v => BitConverter.GetBytes(v),
        float v => BitConverter.GetBytes(v),
        double v => BitConverter.GetBytes(v),
        // The target always has the same pointer size as this process.
        nint v => IntPtr.Size == 8 ? BitConverter.GetBytes((long)v) : BitConverter.GetBytes((int)v),
        nuint v => IntPtr.Size == 8 ? BitConverter.GetBytes((ulong)v) : BitConverter.GetBytes((uint)v),
        decimal v => GetDecimalBytes(v),
        _ => throw new InvalidOperationException($"Cannot write {value.GetType()}."),
    };

    private static byte[] GetDecimalBytes(decimal value)
    {
        // GetBits returns low, mid, high, flags. Memory holds flags, high, low, mid.
        int[] bits = decimal.GetBits(value);
        return new[] { bits[3], bits[2], bits[0], bits[1] }.SelectMany(BitConverter.GetBytes).ToArray();
    }

    private static void WriteMemory(Process process, ulong address, byte[] bytes)
    {
        if (bytes.Length == 0)
            return;

        nint destination = unchecked((nint)address);
        if (!WriteProcessMemory(process.Handle, destination, bytes, bytes.Length, out nint written) || written != bytes.Length)
            throw new DumperException("Windows refused to write to the process.", new Win32Exception());

        // Read it back so that success is never reported on trust.
        var check = new byte[bytes.Length];
        if (!ReadProcessMemory(process.Handle, destination, check, check.Length, out _) || !check.SequenceEqual(bytes))
            throw new DumperException("The value was written but could not be confirmed. Click Dump to check it.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteProcessMemory(
        IntPtr process, IntPtr address, byte[] buffer, nint size, out nint written);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(
        IntPtr process, IntPtr address, byte[] buffer, nint size, out nint read);
}
