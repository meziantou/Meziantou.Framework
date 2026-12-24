namespace Meziantou.Framework.WasmEngine.Components.Validation;

/// <summary>Limits the work of the validation of a component, and lets the caller cancel it.</summary>
/// <remarks>
/// The size of the types that a component describes is not bounded by the size of its binary: each instantiation and each
/// import of an instance type can create new types, so a few instantiations at each level double the number of types.
/// </remarks>
internal sealed class ComponentValidationBudget(CompilationContext context)
{
    /// <summary>
    /// The maximum number of types (with their fields, cases, parameters, imports, exports and resource types) that the
    /// instantiations and the imports of a component create.
    /// </summary>
    public const int MaxCreatedTypes = 2_000_000;

    private const int CancellationCheckPeriod = 4096;

    private int _createdTypes;
    private int _workBeforeCancellationCheck = CancellationCheckPeriod;

    /// <summary>Counts work whose cost is not bounded by the size of the current definition, such as types that are visited.</summary>
    public void CountWork(int count)
    {
        _workBeforeCancellationCheck -= count;
        if (_workBeforeCancellationCheck <= 0)
        {
            _workBeforeCancellationCheck = CancellationCheckPeriod;
            context.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Counts types before they are created.</summary>
    /// <exception cref="WasmCompileException">The component creates too many types.</exception>
    public void CountCreatedTypes(int count)
    {
        CountWork(count);
        _createdTypes = (int)Math.Min((long)_createdTypes + count, int.MaxValue);
        if (_createdTypes > MaxCreatedTypes)
            throw new WasmCompileException("the instantiations of the component create too many types");
    }
}
