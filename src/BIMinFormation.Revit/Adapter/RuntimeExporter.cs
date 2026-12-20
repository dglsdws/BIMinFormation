using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>
    /// Catalog of the IFC exporter of the installation in use, read at run time (IFC versions in the API, PropertySets
    /// file types, standard Pset parameters). This way the plugin knows, for example, that the 2027 exporter offers IFC 4.3
    /// in the Reference View and the 2026 one does not. If reading fails, it uses the embedded catalog of the same year (or
    /// the newest).
    /// </summary>
    public static class RuntimeExporter
    {
        private static ExporterCatalog? _current;

        private static string? _installedDll;
        private static int? _embeddedYear;

        /// <summary>Where the catalog came from, in the current language (the language can change while Revit is open).</summary>
        public static string Source =>
            _installedDll != null ? Tr.T("instalação (") + _installedDll + ")"
            : _embeddedYear != null ? Tr.T("catálogo embutido (Revit ") + _embeddedYear + ")"
            : "";

        public static ExporterCatalog Current => _current ??= Load();

        private static ExporterCatalog Load()
        {
            string year = ModelReader.RevitYear.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                string revitFolder = InstalledParameters.RevitFolder;
                string exporterDll = ExporterDll(revitFolder, year);
                string version = FileVersionInfo.GetVersionInfo(exporterDll).FileVersion ?? "?";
                var propertyTypes = PropertyTypes(exporterDll);
                var lines = ExporterCatalogBuilder.Lines(year, version, Enum.GetNames(typeof(IFCVersion)), propertyTypes, revitFolder,
                    Path.GetDirectoryName(exporterDll));
                using var reader = new StringReader(ExporterCatalogBuilder.Text(lines));
                var catalog = ExporterCatalog.Parse(reader);
                _installedDll = exporterDll;
                Log.Info("IFC exporter read from the installation: " + version + "; IFC versions: " + string.Join(", ", catalog.IfcVersions)
                         + "; " + catalog.PropertyTypes.Count + " types; " + catalog.StandardParameters.Count() + " standard parameters.");
                return catalog;
            }
            catch (Exception ex)
            {
                int embedded = ExporterCatalog.AvailableYears.Contains(int.Parse(year)) ? int.Parse(year) : ExporterCatalog.AvailableYears.Max();
                Log.Error("Could not read the installed IFC exporter; using the embedded catalog of Revit " + embedded + ".", ex);
                _embeddedYear = embedded;
                return ExporterCatalog.For(embedded);
            }
        }

        /// <summary>Folder of the exporter in use (its shared parameter files and certified lists).</summary>
        internal static string ExporterFolder =>
            Path.GetDirectoryName(ExporterDll(InstalledParameters.RevitFolder, ModelReader.RevitYear.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            ?? InstalledParameters.RevitFolder;

        /// <summary>The updated exporter (IFC for Revit, in ApplicationPlugins) takes priority over the one shipped with Revit.</summary>
        private static string ExporterDll(string revitFolder, string year)
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Revit.IFC.Export");
            if (loaded != null && !string.IsNullOrEmpty(loaded.Location))
            {
                return loaded.Location;
            }

            string bundle = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Autodesk", "ApplicationPlugins", "IFC " + year + ".bundle", "Contents", year, "Revit.IFC.Export.dll");
            return File.Exists(bundle) ? bundle : Path.Combine(revitFolder, "Revit.IFC.Export.dll");
        }

        private static string[] PropertyTypes(string exporterDll)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Revit.IFC.Export")
                           ?? Assembly.LoadFrom(exporterDll);
            var type = assembly.GetType("Revit.IFC.Export.Exporter.PropertySet.PropertyType", true)!;
            return Enum.GetNames(type);
        }
    }
}
