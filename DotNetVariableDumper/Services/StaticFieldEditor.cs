using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;
using AsmResolver.PE.DotNet.Cil;
using AsmResolver.PE.DotNet.Metadata.Tables;
using DotNetVariableDumper.Models;

namespace DotNetVariableDumper.Services;

/// <summary>Changes field values in a loaded module. Nothing reaches the disk until the module is saved.</summary>
internal static class StaticFieldEditor
{
    private sealed record ConstantTarget(FieldDefinition Field);

    /// <param name="Load">The instruction that pushes the value.</param>
    /// <param name="Conversion">The conv.* after it, if any.</param>
    private sealed record IlTarget(FieldDefinition Field, CilInstruction Load, CilInstruction? Conversion);

    /// <summary>A static field that nothing assigns yet.</summary>
    private sealed record UnassignedTarget(FieldDefinition Field);

    public static EditInfo? ForConstant(FieldDefinition field) => Create(field, new ConstantTarget(field),
        "Code that uses this constant has its own copy of the value, so changing it here only affects " +
        "reflection and programs that are compiled against the saved file later.");

    public static EditInfo? ForInferred(FieldDefinition field, InferredValue value) => value.Load is { } load
        ? Create(field, new IlTarget(field, load, value.Conversion),
            value.IsConditional ? "The static constructor has branches, so this assignment may not always run." : null)
        : null;

    public static EditInfo? ForUnassigned(FieldDefinition field)
    {
        // A constructor sets a thread-static on one thread only, and generic types need a
        // different kind of field reference. Neither is worth getting subtly wrong.
        bool isThreadStatic = field.CustomAttributes.Any(a => a.Constructor?.DeclaringType?.Name == "ThreadStaticAttribute");
        for (var type = field.DeclaringType; type is not null; type = type.DeclaringType)
        {
            if (type.GenericParameters.Count > 0 || type.IsInterface)
                return null;
        }

        return isThreadStatic ? null : Create(field, new UnassignedTarget(field),
            "This adds an assignment at the start of the static constructor. Code that sets the field later still wins.");
    }

    /// <summary>Applies a parsed value. Returns the new edit info, because the location can change.</summary>
    public static EditInfo Apply(EditInfo edit, object value)
    {
        switch (edit.Target)
        {
            case ConstantTarget target:
                target.Field.Constant = CreateConstant(value);
                return edit;

            case IlTarget target:
                // Editing in place keeps branch labels that point at this instruction valid.
                var replacement = CreateLoad(value);
                target.Load.ReplaceWith(replacement.OpCode, replacement.Operand);
                target.Conversion?.ReplaceWithNop();
                target.Field.DeclaringType!.GetStaticConstructor()!.CilMethodBody!.Instructions.CalculateOffsets();
                return edit;

            case UnassignedTarget target:
                var load = CreateLoad(value);
                var code = target.Field.DeclaringType!.GetOrCreateStaticConstructor().CilMethodBody!.Instructions;
                code.InsertRange(0, [load, new CilInstruction(CilOpCodes.Stsfld, target.Field)]);
                code.CalculateOffsets();
                return edit with { Target = new IlTarget(target.Field, load, null) };

            default:
                throw new InvalidOperationException("This entry does not belong to a file.");
        }
    }

    private static EditInfo? Create(FieldDefinition field, object target, string? note)
    {
        var type = field.Signature?.FieldType;
        var enumType = StaticValueFormatter.GetLocalEnum(type);
        var kind = StaticValueFormatter.GetKind(enumType is null ? type : enumType.GetEnumUnderlyingType());

        // nint has no literal form in IL, and the last four are not single values.
        if (kind is FieldKind.NInt or FieldKind.NUInt or FieldKind.Decimal or
            FieldKind.Enum or FieldKind.Array or FieldKind.Other)
        {
            return null;
        }

        return new EditInfo(kind, target)
        {
            Note = note,
            EnumMembers = enumType is null ? null : StaticValueFormatter.GetEnumMembers(enumType).ToList(),
        };
    }

    private static CilInstruction CreateLoad(object value) => value switch
    {
        string s => new CilInstruction(CilOpCodes.Ldstr, s),
        float f => new CilInstruction(CilOpCodes.Ldc_R4, f),
        double d => new CilInstruction(CilOpCodes.Ldc_R8, d),
        long l => new CilInstruction(CilOpCodes.Ldc_I8, l),
        ulong u => new CilInstruction(CilOpCodes.Ldc_I8, unchecked((long)u)),
        bool b => CilInstruction.CreateLdcI4(b ? 1 : 0),
        char c => CilInstruction.CreateLdcI4(c),
        uint u => CilInstruction.CreateLdcI4(unchecked((int)u)),
        _ => CilInstruction.CreateLdcI4(Convert.ToInt32(value)),
    };

    private static Constant CreateConstant(object value) => value switch
    {
        bool v => Constant.FromValue(v),
        char v => Constant.FromValue(v),
        string v => Constant.FromValue(v),
        sbyte v => Constant.FromValue(v),
        byte v => Constant.FromValue(v),
        short v => Constant.FromValue(v),
        ushort v => Constant.FromValue(v),
        int v => Constant.FromValue(v),
        uint v => Constant.FromValue(v),
        long v => Constant.FromValue(v),
        ulong v => Constant.FromValue(v),
        float v => Constant.FromValue(v),
        double v => Constant.FromValue(v),
        _ => throw new InvalidOperationException($"No constant form for {value.GetType()}."),
    };
}
