using AsmResolver.DotNet;
using AsmResolver.DotNet.Code.Cil;
using AsmResolver.PE.DotNet.Cil;

namespace DotNetVariableDumper.Services;

/// <param name="Text">Formatted value, or null when the field is assigned something that is not a constant.</param>
/// <param name="IsConditional">True when branches in the constructor mean the assignment may not run.</param>
/// <param name="Load">Instruction that pushes the value, when it is a single constant that could be replaced.</param>
/// <param name="Conversion">The conv.* instruction between the load and the store, if any.</param>
internal sealed record InferredValue(
    string? Text, bool IsConditional, CilInstruction? Load = null, CilInstruction? Conversion = null);

/// <summary>
/// Recovers initial values of static fields by pattern matching the static constructor's IL.
/// <para>
/// <c>static int Port = 8080;</c> compiles to <c>ldc.i4 8080; stsfld Port</c>, so walking
/// backwards from each <c>stsfld</c> reveals the constant. This is deliberately not an
/// emulator: anything beyond the known patterns is reported as computed, never guessed.
/// </para>
/// </summary>
internal static class CctorAnalyzer
{
    public static IReadOnlyDictionary<FieldDefinition, InferredValue> Analyze(TypeDefinition type)
    {
        var results = new Dictionary<FieldDefinition, InferredValue>();
        if (type.GetStaticConstructor()?.CilMethodBody is not { } body)
            return results;

        var code = body.Instructions;
        var branchTargets = FindBranchTargets(body);
        bool hasBranches = branchTargets.Count > 0;

        for (int i = 0; i < code.Count; i++)
        {
            if (code[i].OpCode.Code != CilCode.Stsfld ||
                code[i].Operand is not IFieldDescriptor target ||
                FindOwnField(type, target) is not { } field)
            {
                continue;
            }

            // A later store overwrites an earlier one, including with "unknown".
            string? text = TryReadValue(code, i, field, branchTargets, out var load, out var conversion);
            results[field] = new InferredValue(
                text, hasBranches, text is null ? null : load, text is null ? null : conversion);
        }

        return results;
    }

    /// <summary>Matches what was pushed on the stack just before the store at <paramref name="storeIndex"/>.</summary>
    private static string? TryReadValue(
        CilInstructionCollection code, int storeIndex, FieldDefinition field, HashSet<int> branchTargets,
        out CilInstruction? load, out CilInstruction? conversionInstruction)
    {
        load = conversionInstruction = null;
        var fieldType = field.Signature?.FieldType;
        int index = storeIndex;

        // Steps to the previous instruction. Fails if something can jump in between, because
        // the value on the stack could then come from elsewhere (as in "cond ? 1 : 2").
        bool StepBack()
        {
            if (branchTargets.Contains(code[index].Offset))
                return false;
            index--;
            while (index >= 0 && code[index].OpCode.Code == CilCode.Nop)
            {
                if (branchTargets.Contains(code[index].Offset))
                    return false;
                index--;
            }

            return index >= 0;
        }

        if (!StepBack())
            return null;

        // Pattern: [ldc.i4 n] [newarr T] [dup] [ldtoken data] [call InitializeArray] [stsfld]
        if (code[index].OpCode.Code == CilCode.Call)
        {
            if (code[index].Operand is not IMethodDescriptor { Name.Value: "InitializeArray" } || !StepBack() ||
                code[index].OpCode.Code != CilCode.Ldtoken || code[index].Operand is not FieldDefinition data || !StepBack() ||
                code[index].OpCode.Code != CilCode.Dup || !StepBack() ||
                code[index].OpCode.Code != CilCode.Newarr || code[index].Operand is not ITypeDefOrRef elementType || !StepBack() ||
                !code[index].IsLdcI4() ||
                StaticValueFormatter.ReadInitialData(data) is not { } bytes)
            {
                return null;
            }

            // Null for anything but built-in types, which are the only ones decoded here.
            var primitive = field.DeclaringModule?.CorLibTypeFactory.FromType(elementType);
            return primitive is null
                ? null
                : StaticValueFormatter.FormatArray(primitive, code[index].GetLdcI4Constant(), bytes);
        }

        // Pattern: [constant] [conv.*]? [stsfld]. "long x = 5" is stored as ldc.i4 plus conv.i8.
        CilCode? conversion = null;
        if (code[index].OpCode.Code is CilCode.Conv_I8 or CilCode.Conv_U8 or CilCode.Conv_R4 or CilCode.Conv_R8
            or CilCode.Conv_I or CilCode.Conv_U)
        {
            conversionInstruction = code[index];
            conversion = conversionInstruction.OpCode.Code;
            if (!StepBack())
                return null;
        }

        load = code[index];
        if (load.IsLdcI4())
            return StaticValueFormatter.Format(Convert(load.GetLdcI4Constant(), conversion), fieldType);

        switch (load.OpCode.Code)
        {
            case CilCode.Ldc_I8 when load.Operand is long number:
                return StaticValueFormatter.Format(Convert(number, conversion), fieldType);

            case CilCode.Ldc_R4 or CilCode.Ldc_R8 when conversion is null:
                return ValueFormatter.Format(load.Operand);

            case CilCode.Ldstr when conversion is null:
                return ValueFormatter.Format(load.Operand?.ToString());

            case CilCode.Ldnull when conversion is null:
                return "null";

            // string.Empty is a field load, not a literal.
            case CilCode.Ldsfld when conversion is null &&
                load.Operand is IFieldDescriptor { Name.Value: "Empty", DeclaringType.FullName: "System.String" }:
                return "\"\"";

            default:
                return null;
        }
    }

    // The casts to object matter: without them C# would widen every branch to double.
    private static object Convert(long value, CilCode? conversion) => conversion switch
    {
        CilCode.Conv_R4 => (object)(float)value,
        CilCode.Conv_R8 => (double)value,
        _ => value,
    };

    private static object Convert(int value, CilCode? conversion) => conversion switch
    {
        // conv.u8 zero-extends, so "ulong x = uint.MaxValue" must not turn into -1.
        CilCode.Conv_U8 or CilCode.Conv_U => (long)unchecked((uint)value),
        _ => Convert((long)value, conversion),
    };

    /// <summary>Resolves the store target to a field of this type, including inside generic types.</summary>
    private static FieldDefinition? FindOwnField(TypeDefinition type, IFieldDescriptor target)
    {
        if (target is FieldDefinition definition)
            return definition.DeclaringType == type ? definition : null;

        // Generic types refer to their own fields through a TypeSpec such as Cache`1<!0>.
        return (target.DeclaringType as TypeSpecification)?.Signature?.GetUnderlyingTypeDefOrRef() == type
            ? type.Fields.FirstOrDefault(f => f.Name == target.Name)
            : null;
    }

    private static HashSet<int> FindBranchTargets(CilMethodBody body)
    {
        var targets = new HashSet<int>();
        foreach (var instruction in body.Instructions)
        {
            switch (instruction.Operand)
            {
                case ICilLabel label:
                    targets.Add(label.Offset);
                    break;
                case IEnumerable<ICilLabel> labels:
                    targets.UnionWith(labels.Select(l => l.Offset));
                    break;
            }
        }

        // Exception handlers are entry points too.
        foreach (var handler in body.ExceptionHandlers)
        {
            if (handler.HandlerStart is { } start)
                targets.Add(start.Offset);
        }

        return targets;
    }
}
