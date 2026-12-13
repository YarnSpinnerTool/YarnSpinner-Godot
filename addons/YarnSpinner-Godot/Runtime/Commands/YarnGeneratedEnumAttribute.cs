namespace YarnSpinnerGodot;
/// <summary>
/// Flags an enum as having been exported from the <see cref="VariableStorageBehaviour"/> generated script.
/// </summary>
/// <remarks>
/// This attribute exists in a public spot because different pieces of Yarn Spinner need to access it, but it isn't something you should attempt to use.
/// To do so may well lead to madness and undefined behaviour
/// </remarks>
public sealed class YarnGeneratedEnumAttribute : System.Attribute
{
    public Yarn.Shared.YarnEnum.BackingType backing;
    public YarnGeneratedEnumAttribute(Yarn.Shared.YarnEnum.BackingType backingType)
    {
        backing = backingType;
    }
}