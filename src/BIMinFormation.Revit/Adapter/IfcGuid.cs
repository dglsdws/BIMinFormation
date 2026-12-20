using System;
using System.Linq;
using Autodesk.Revit.DB;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>
    /// GlobalId the Revit exporter gives the element: the export GUID (<see cref="ExportUtils.GetExportId"/>) compressed to
    /// 22 characters (IFC base 64). Links the Revit element to the entity in the exported IFC.
    /// </summary>
    public static class IfcGuid
    {
        private const string Chars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";

        /// <remarks>
        /// The IfcGUID parameter, when it has a valid GlobalId, is the one the exporter writes (revit-ifc GUIDUtil: the
        /// parameter override): measured in the Snowdon Towers HVAC sample in 2027 on 19/12/2026, 14 ducts with a stored
        /// IfcGUID came out with it and were taken as absent from the IFC.
        /// </remarks>
        public static string For(Element element)
        {
            string? stored = element.get_Parameter(element is ElementType ? BuiltInParameter.IFC_TYPE_GUID : BuiltInParameter.IFC_GUID)?.AsString();
            return IsValid(stored) ? stored! : Compress(ExportUtils.GetExportId(element.Document, element.Id));
        }

        /// <summary>A GlobalId in IFC base 64: 22 characters, the first 0 to 3.</summary>
        public static bool IsValid(string? text) =>
            text != null && text.Length == 22 && text[0] >= '0' && text[0] <= '3' && text.All(c => Chars.IndexOf(c) >= 0);

        public static string Compress(Guid guid)
        {
            byte[] b = guid.ToByteArray();
            ulong[] n =
            {
                b[3],
                b[2] * 65536UL + b[1] * 256UL + b[0],
                b[5] * 65536UL + b[4] * 256UL + b[7],
                b[6] * 65536UL + b[8] * 256UL + b[9],
                b[10] * 65536UL + b[11] * 256UL + b[12],
                b[13] * 65536UL + b[14] * 256UL + b[15],
            };
            var text = new char[22];
            int offset = 0;
            for (int i = 0; i < 6; i++)
            {
                int length = i == 0 ? 2 : 4;
                for (int j = 0; j < length; j++)
                {
                    text[offset + length - j - 1] = Chars[(int)(n[i] % 64)];
                    n[i] /= 64;
                }

                offset += length;
            }

            return new string(text);
        }
    }
}
