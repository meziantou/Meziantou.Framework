#pragma warning disable MA0047 // Declare types in namespaces
public static class TypeWithoutNamespace
{
    public class Inner;

    public class Inner<T>;
}
