using Autodesk.Revit.DB;

namespace BIMinFormation.Revit
{
    /// <summary>
    /// Element id as 64 bits (<c>ElementId.Value</c>): kept as a short name used all over the plugin; it was the bridge to
    /// the 32-bit <c>IntegerValue</c> of Revit 2023, no longer supported.
    /// </summary>
    internal static class RevitIds
    {
        public static long IdValue(this ElementId id) =>
            id.Value;

        public static ElementId ToElementId(this long value) =>
            new ElementId(value);
    }
}
