using Microsoft.Diagnostics.Runtime;

namespace DotNetVariableDumper.Services;

/// <summary>
/// Formats values from the target's memory. Custom structs and classes are expanded
/// field by field, with depth and length limits so object graphs cannot run away.
/// </summary>
internal static class LiveValueReader
{
    private const int MaxDepth = 2;
    private const int MaxMembers = 16;
    private const int MaxElements = 16;
    public const int MaxStringLength = 4096;

    public static string Format(IFieldReader reader, ClrType? type, ClrElementType elementType, int depth = 0)
    {
        if (!reader.IsReadable)
            return "<memory not available>";

        if (type is { IsEnum: true })
            return FormatEnum(reader, type);

        switch (elementType)
        {
            case ClrElementType.Boolean: return ValueFormatter.Format(reader.Read<byte>() != 0);
            case ClrElementType.Char: return ValueFormatter.Format((char)reader.Read<ushort>());
            case ClrElementType.Float: return ValueFormatter.Format(reader.Read<float>());
            case ClrElementType.Double: return ValueFormatter.Format(reader.Read<double>());

            // The target always has the same pointer size as this process, so nint is safe.
            case ClrElementType.Pointer:
            case ClrElementType.FunctionPointer:
                return $"0x{reader.Read<nuint>():X}";

            case ClrElementType.Struct:
                return FormatStruct(reader.ReadStruct(), depth);
        }

        return ReadInteger(reader, elementType) is { } number
            ? ValueFormatter.Format(number)
            : FormatObject(reader.ReadObject(), depth);
    }

    private static object? ReadInteger(IFieldReader reader, ClrElementType elementType) => elementType switch
    {
        ClrElementType.Int8 => reader.Read<sbyte>(),
        ClrElementType.UInt8 => reader.Read<byte>(),
        ClrElementType.Int16 => reader.Read<short>(),
        ClrElementType.UInt16 => reader.Read<ushort>(),
        ClrElementType.Int32 => reader.Read<int>(),
        ClrElementType.UInt32 => reader.Read<uint>(),
        ClrElementType.Int64 => reader.Read<long>(),
        ClrElementType.UInt64 => reader.Read<ulong>(),
        ClrElementType.NativeInt => (long)reader.Read<nint>(),
        ClrElementType.NativeUInt => (ulong)reader.Read<nuint>(),
        _ => null,
    };

    private static string FormatEnum(IFieldReader reader, ClrType type)
    {
        var info = type.AsEnum();
        object? value = ReadInteger(reader, info.ElementType);
        return value is null
            ? $"<unsupported enum type {info.ElementType}>"
            : ValueFormatter.FormatEnum(value, info.EnumerateValues().Select(v => (v.Name, v.Value)));
    }

    private static string FormatStruct(ClrValueType value, int depth)
    {
        if (!value.IsValid || value.Type is not { } type)
            return "<unreadable struct>";

        // Common framework structs are more useful as text than as private fields.
        var memory = type.Heap.Runtime.DataTarget.DataReader;
        switch (type.Name)
        {
            case "System.DateTime":
                // The top two bits hold the DateTimeKind, the rest are ticks.
                ulong data = memory.Read<ulong>(value.Address);
                long ticks = (long)(data & 0x3FFF_FFFF_FFFF_FFFF);
                return ticks > DateTime.MaxValue.Ticks
                    ? "<invalid DateTime>"
                    : new DateTime(ticks, (data >> 62) switch
                    {
                        0 => DateTimeKind.Unspecified,
                        1 => DateTimeKind.Utc,
                        _ => DateTimeKind.Local,
                    }).ToString(data >> 62 == 1 ? "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF");
            case "System.TimeSpan":
                return new TimeSpan(memory.Read<long>(value.Address)).ToString("c");
            case "System.Guid":
                return memory.Read<Guid>(value.Address).ToString();
            case "System.Decimal":
                return ValueFormatter.Format(ReadDecimal(memory, value.Address));
        }

        if (type.Name?.StartsWith("System.Nullable<", StringComparison.Ordinal) == true &&
            type.GetFieldByName("hasValue") is { } hasValue && type.GetFieldByName("value") is { } inner)
        {
            return hasValue.Read<byte>(value.Address, interior: true) == 0
                ? "null"
                : FormatField(inner, value.Address, interior: true, depth);
        }

        return depth >= MaxDepth
            ? $"{type.Name} {{ ... }}"
            : $"{type.Name} {FormatMembers(type, value.Address, interior: true, depth)}";
    }

    private static decimal ReadDecimal(IMemoryReader memory, ulong address)
    {
        // Layout is flags, high, then low and mid. The constructor rejects corrupt flags.
        int flags = memory.Read<int>(address);
        return new decimal([
            memory.Read<int>(address + 8), memory.Read<int>(address + 12), memory.Read<int>(address + 4), flags]);
    }

    private static string FormatObject(ClrObject obj, int depth)
    {
        if (obj.IsNull)
            return "null";
        if (!obj.IsValid || obj.Type is not { } type)
            return $"<invalid object at 0x{obj.Address:X}>";
        if (type.IsString)
            return ValueFormatter.Format(obj.AsString(MaxStringLength));

        if (obj.IsBoxedValue)
        {
            // The boxed data starts right after the method table pointer.
            ulong data = obj.Address + (ulong)type.Heap.Runtime.DataTarget.DataReader.PointerSize;
            return Format(new AddressReader(type.Heap, data, type), type, type.ElementType, depth);
        }

        if (type.IsArray)
            return FormatArray(obj, obj.AsArray().Length, type.Name, depth);

        // List<T> is so common that its contents are shown instead of its private fields.
        if (type.Name?.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal) == true &&
            type.GetFieldByName("_items") is { } items && type.GetFieldByName("_size") is { } size)
        {
            var backing = items.ReadObject(obj.Address, interior: false);
            if (backing.IsArray)
                return FormatArray(backing, size.Read<int>(obj.Address, interior: false), type.Name, depth);
        }

        string header = $"{type.Name} @ 0x{obj.Address:X}";
        return depth >= MaxDepth ? header : $"{header} {FormatMembers(type, obj.Address, interior: false, depth)}";
    }

    private static string FormatArray(ClrObject array, int count, string? typeName, int depth)
    {
        string header = $"{typeName} (length {count})";
        if (array.Type is not { ComponentType: { } component } type || depth >= MaxDepth || count <= 0)
            return header;

        // A racing or damaged target can report a count that is larger than the storage.
        int shown = Math.Min(Math.Min(count, array.AsArray().Length), MaxElements);
        var elements = new List<string>();
        for (int i = 0; i < shown; i++)
        {
            var reader = new AddressReader(type.Heap, type.GetArrayElementAddress(array.Address, i), component);
            elements.Add(Guard(() => Format(reader, component, component.ElementType, depth + 1)));
        }

        if (count > shown)
            elements.Add("...");
        return $"{header} {{ {string.Join(", ", elements)} }}";
    }

    private static string FormatMembers(ClrType type, ulong address, bool interior, int depth)
    {
        if (type.Fields.Length == 0)
            return "{ }";

        var members = type.Fields.Take(MaxMembers)
            .Select(f => $"{f.Name} = {FormatField(f, address, interior, depth + 1)}")
            .ToList();
        if (type.Fields.Length > MaxMembers)
            members.Add("...");
        return $"{{ {string.Join(", ", members)} }}";
    }

    private static string FormatField(ClrInstanceField field, ulong address, bool interior, int depth) =>
        Guard(() => Format(new InstanceFieldReader(field, address, interior), field.Type, field.ElementType, depth));

    /// <summary>One unreadable member should not hide the rest of the object.</summary>
    private static string Guard(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"<error: {ex.Message}>";
        }
    }
}
