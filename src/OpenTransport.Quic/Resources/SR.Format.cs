// The resx source generator emits SR in the global namespace with one Format method per resource;
// the lifted sources call SR.Format(resourceFormat, args).
internal static partial class SR
{
    internal static string Format(string resourceFormat, params object?[] args) =>
        string.Format(Culture, resourceFormat, args);
}
