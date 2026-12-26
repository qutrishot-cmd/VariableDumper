using AsmResolver;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;
using AsmResolver.PE.DotNet.Metadata.Tables;
using DotNetVariableDumper.Models;

namespace DotNetVariableDumper.Services;

/// <summary>Interprets raw metadata values using the type of the field they belong to.</summary>
internal static class StaticValueFormatter
{
    private const int MaxArrayElements = 64;

    /// <summary>
    /// Formats a constant for a field of the given type. IL has no bool, char or enum
    /// constants, only integers, so the field type decides how the number is shown.
    /// </summary>
    public static string Format(object? value, TypeSignature? type)
    {
        if (value is null or string or float or double)
            return ValueFormatter.Format(value);

        // Only enums defined in this file can be named. Others would need their own assembly.
        if (GetLocalEnum(type) is { } enumType)
        {
            object number = CoerceInteger(value, enumType.GetEnumUnderlyingType()?.ElementType);
            return ValueFormatter.FormatEnum(number, GetEnumMembers(enumType));
        }

        return ValueFormatter.Format(CoerceInteger(value, type?.ElementType));
    }

    /// <summary>Returns the enum's definition if the type is an enum from this same file.</summary>
    public static TypeDefinition? GetLocalEnum(TypeSignature? type) =>
        type is TypeDefOrRefSignature { Type: TypeDefinition { IsEnum: true } definition } ? definition : null;

    public static IEnumerable<(string Name, object? Value)> GetEnumMembers(TypeDefinition enumType) =>
        enumType.Fields
            .Where(f => f.Constant is not null)
            .Select(f => (f.Name?.ToString() ?? "?", f.Constant!.InterpretData()));

    public static FieldKind GetKind(TypeSignature? type) => type?.ElementType switch
    {
        ElementType.Boolean => FieldKind.Bool,
        ElementType.Char => FieldKind.Char,
        ElementType.String => FieldKind.String,
        ElementType.I1 => FieldKind.SByte,
        ElementType.U1 => FieldKind.Byte,
        ElementType.I2 => FieldKind.Short,
        ElementType.U2 => FieldKind.UShort,
        ElementType.I4 => FieldKind.Int,
        ElementType.U4 => FieldKind.UInt,
        ElementType.I8 => FieldKind.Long,
        ElementType.U8 => FieldKind.ULong,
        ElementType.I => FieldKind.NInt,
        ElementType.U => FieldKind.NUInt,
        ElementType.R4 => FieldKind.Float,
        ElementType.R8 => FieldKind.Double,
        ElementType.SzArray or ElementType.Array => FieldKind.Array,
        _ when type?.FullName == "System.Decimal" => FieldKind.Decimal,
        _ when GetLocalEnum(type) is not null => FieldKind.Enum,
        _ => FieldKind.Other,
    };

    /// <summary>
    /// Decodes a <c>const decimal</c>. IL has no decimal constants, so the compiler
    /// records the value in a DecimalConstantAttribute(scale, sign, high, mid, low).
    /// </summary>
    public static decimal? ReadDecimalConstant(FieldDefinition field)
    {
        var arguments = field.CustomAttributes
            .FirstOrDefault(a => a.Constructor?.DeclaringType?.Name == "DecimalConstantAttribute")
            ?.Signature?.FixedArguments;
        if (arguments is not { Count: 5 })
            return null;

        // The last three arguments are int or uint depending on the constructor used.
        int Bits(int i) => unchecked((int)Convert.ToInt64(arguments[i].Element));
        return new decimal(Bits(4), Bits(3), Bits(2), Bits(1) != 0, Convert.ToByte(arguments[0].Element));
    }

    /// <summary>Reads the bytes that a FieldRva row points at.</summary>
    public static byte[]? ReadInitialData(FieldDefinition field) =>
        field.FieldRva is IReadableSegment segment ? segment.ToArray() : null;

    /// <summary>Decodes <c>new T[n] { ... }</c> initial data, for example "Int32[3] { 1, 2, 3 }".</summary>
    public static string? FormatArray(TypeSignature elementType, int count, byte[] data)
    {
        int size = elementType.ElementType switch
        {
            ElementType.Boolean or ElementType.I1 or ElementType.U1 => 1,
            ElementType.Char or ElementType.I2 or ElementType.U2 => 2,
            ElementType.I4 or ElementType.U4 or ElementType.R4 => 4,
            ElementType.I8 or ElementType.U8 or ElementType.R8 => 8,
            _ => 0,
        };
        if (size == 0 || count < 0 || (long)count * size > data.Length)
            return null;

        var items = new List<string>();
        for (int i = 0; i < Math.Min(count, MaxArrayElements); i++)
        {
            var bytes = data.AsSpan(i * size, size);
            object item = elementType.ElementType switch
            {
                ElementType.Boolean => bytes[0] != 0,
                ElementType.I1 => (sbyte)bytes[0],
                ElementType.U1 => bytes[0],
                ElementType.Char => (char)BitConverter.ToUInt16(bytes),
                ElementType.I2 => BitConverter.ToInt16(bytes),
                ElementType.U2 => BitConverter.ToUInt16(bytes),
                ElementType.I4 => BitConverter.ToInt32(bytes),
                ElementType.U4 => BitConverter.ToUInt32(bytes),
                ElementType.R4 => BitConverter.ToSingle(bytes),
                ElementType.I8 => BitConverter.ToInt64(bytes),
                ElementType.U8 => BitConverter.ToUInt64(bytes),
                _ => BitConverter.ToDouble(bytes),
            };
            items.Add(ValueFormatter.Format(item));
        }

        if (count > MaxArrayElements)
            items.Add("...");
        return $"{elementType.Name}[{count}] {{ {string.Join(", ", items)} }}";
    }

    /// <summary>Reinterprets an integer as the field's own type (4294967295 instead of -1 for a uint).</summary>
    private static object CoerceInteger(object value, ElementType? type)
    {
        long bits = value switch
        {
            ulong u => unchecked((long)u),
            char c => c,
            bool b => b ? 1 : 0,
            _ => Convert.ToInt64(value),
        };

        return unchecked(type switch
        {
            ElementType.Boolean => bits != 0,
            ElementType.Char => (char)bits,
            ElementType.I1 => (sbyte)bits,
            ElementType.U1 => (byte)bits,
            ElementType.I2 => (short)bits,
            ElementType.U2 => (ushort)bits,
            ElementType.I4 => (int)bits,
            ElementType.U4 => (uint)bits,
            ElementType.I8 or ElementType.I => bits,
            ElementType.U8 or ElementType.U => (ulong)bits,
            _ => value,
        });
    }
}
