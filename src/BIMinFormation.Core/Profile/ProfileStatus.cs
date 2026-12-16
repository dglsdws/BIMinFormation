using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;

namespace BIMinFormation.Core.Profile
{
    public enum StatusLevel
    {
        Ok,
        Warning,
        Error,
    }

    /// <summary>Status line of the Settings window and the result of reading the <c>.ids</c> files.</summary>
    public sealed class ProfileStatus
    {
        public StatusLevel Level { get; }

        /// <summary>One-line summary.</summary>
        public string Summary { get; }

        /// <summary>Warnings and errors, one per line.</summary>
        public IReadOnlyList<string> Messages { get; }

        public IdsLibrary? Library { get; }

        /// <summary>Effective schema: the profile's, or the only one used by the files.</summary>
        public IfcSchemaVersion? Schema { get; }

        private ProfileStatus(StatusLevel level, string summary, IReadOnlyList<string> messages, IdsLibrary? library,
            IfcSchemaVersion? schema)
        {
            Level = level;
            Summary = summary;
            Messages = messages;
            Library = library;
            Schema = schema;
        }

        public override string ToString() => Level + ": " + Summary;

        /// <summary>Reads the profile <c>.ids</c> files and describes the situation for the user.</summary>
        public static ProfileStatus Evaluate(ProjectProfile profile, ExporterCatalog exporter)
        {
            if (string.IsNullOrWhiteSpace(profile.IdsFolder))
            {
                return WithoutIds(profile, exporter);
            }

            if (!Directory.Exists(profile.IdsFolder))
            {
                return Fail(Tr.T("Pasta não encontrada: ") + profile.IdsFolder);
            }

            var files = profile.ResolveFiles();
            var missing = files.Where(f => !File.Exists(f)).ToList();
            var present = files.Except(missing).ToList();
            var messages = missing.Select(f => Tr.T("Arquivo do perfil não encontrado: ") + Path.GetFileName(f)).ToList();
            if (present.Count == 0)
            {
                return new ProfileStatus(missing.Count > 0 ? StatusLevel.Error : StatusLevel.Warning,
                    Tr.T("Nenhum arquivo .ids na pasta."), messages, null, null);
            }

            var library = IdsLibrary.LoadFiles(present);
            int errors = library.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
            int warnings = library.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
            if (errors > 0)
            {
                messages.Add(errors + Tr.T(" erro(s) nos .ids: as fichas afetadas podem não ser verificáveis."));
                // which file, line and why (user request of 16/12/2026: "queria saber o erro do IDS"), the first ones
                foreach (var error in library.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(3))
                {
                    messages.Add((error.FilePath != null ? Path.GetFileName(error.FilePath) + (error.Line > 0 ? Tr.T(", linha ") + error.Line : "") + ": " : "")
                                 + (error.SpecificationName != null ? error.SpecificationName + " — " : "") + error.Message);
                }

                if (errors > 3) messages.Add(Tr.T("…e mais ") + (errors - 3) + ".");
            }

            if (library.Diagnostics.Any(d => d.Code == DiagnosticCodes.DuplicateSpecification))
            {
                messages.Add(Tr.T("A mesma ficha aparece em mais de um arquivo (ex.: fases diferentes): escolha só os arquivos da fase."));
            }

            var versions = library.Specifications.SelectMany(s => s.IfcVersions).Distinct().OrderBy(v => v).ToList();
            // "Automatic (from the .ids)": the newest version every specification accepts (ifcVersion="IFC4 IFC4X3_ADD2" in
            // the user's library, decision of 07/12/2026), among those this Revit exports in full; the user may still choose
            var common = versions.Where(v => library.Specifications.All(s => s.IfcVersions.Contains(v))).ToList();
            IfcSchemaVersion? automatic = common.Count == 0 ? (IfcSchemaVersion?)null : Automatic(common, exporter);
            int informative = 0; // messages that do not make the profile a warning
            if (versions.Count > 1)
            {
                string accepted = common.Count == versions.Count
                    ? Tr.T("As fichas aceitam ") + List(versions.Select(Name).ToList())
                    : Tr.T("Versões IFC misturadas nos arquivos: ") + string.Join(", ", versions.Select(Name));
                messages.Add(accepted + (profile.Schema != null ? "."
                    : automatic != null ? Tr.T("; automático: ") + Name(automatic.Value) + Tr.T(" (troque em Configurações).")
                    : Tr.T(": escolha em Configurações qual exportar.")));
                // the specifications accept several versions and one is in use (chosen or automatic): information, not a
                // warning (the status stayed yellow for good; Neon's audit of 07/12/2026)
                if (common.Count == versions.Count && (profile.Schema != null || automatic != null)) informative++;
                if (common.Count == 0 && profile.Schema == null) messages.Add(Outliers(library.Specifications, versions));
            }

            IfcSchemaVersion? schema = profile.Schema ?? automatic;
            if (profile.TargetSchema != null && profile.Schema == null)
            {
                messages.Add(Tr.T("Esquema alvo do perfil inválido: ") + profile.TargetSchema + ".");
            }
            else if (schema == null)
            {
                messages.Add(Tr.T("Escolha o esquema IFC alvo no perfil."));
            }
            else
            {
                if (profile.Schema != null && versions.Count > 0 && !versions.Contains(schema.Value))
                {
                    messages.Add(Tr.T("O esquema alvo ") + Name(schema.Value) + Tr.T(" não está entre os declarados nos .ids."));
                }

                if (!exporter.CanExport(schema.Value))
                {
                    messages.Add(Tr.T("O exportador do Revit ") + exporter.Year + " (" + exporter.ExporterVersion + Tr.T(") não exporta ")
                                 + Name(schema.Value) + Tr.T(". O plugin ajuda a preencher e a pré-validar, mas o IFC ")
                                 + Tr.T("entregável precisa de uma versão do Revit que exporte esse esquema."));
                }
            }

            string summary = library.Documents.Count + Tr.T(" arquivo(s), ") + library.Specifications.Count + Tr.T(" ficha(s)")
                             + (schema != null ? ", " + Name(schema.Value) : "")
                             + (errors > 0 ? ", " + errors + Tr.T(" erro(s)") : "")
                             + (warnings > 0 ? ", " + warnings + Tr.T(" aviso(s)") : "") + ".";
            var level = missing.Count > 0 || errors > 0 || messages.Count > informative ? StatusLevel.Warning : StatusLevel.Ok;
            return new ProfileStatus(level, summary, messages, library, schema);
        }

        /// <summary>
        /// The newest of the versions that this Revit exports in full (IFC 4.3 with quantities); when none, the newest.
        /// </summary>
        public static IfcSchemaVersion Automatic(IReadOnlyList<IfcSchemaVersion> versions, ExporterCatalog exporter) =>
            versions.Where(v => exporter.CanExport(v) && (v != IfcSchemaVersion.Ifc4X3Add2 || exporter.Ifc4x3WithQuantities))
                .DefaultIfEmpty(versions.Max()).Max();

        /// <summary>
        /// No version every specification accepts: the one most of them accept and the few that keep it from being automatic
        /// ("IFC4X3_ADD2 vale para 625 de 626 fichas; não aceita: Quadro (ELE_QDR_Quadro.ids)"). A library made to serve
        /// IFC4 and IFC 4.3 (user's design, 08/12/2026) usually has one file without the newer version by mistake.
        /// </summary>
        private static string Outliers(IReadOnlyList<Specification> specifications, IReadOnlyList<IfcSchemaVersion> versions)
        {
            var best = versions.OrderByDescending(v => specifications.Count(s => s.IfcVersions.Contains(v))).ThenByDescending(v => v).First();
            var outside = specifications.Where(s => !s.IfcVersions.Contains(best)).ToList();
            var shown = outside.Take(3).Select(s => s.Name + (s.SourceFile != null ? " (" + Path.GetFileName(s.SourceFile) + ")" : ""));
            return Name(best) + Tr.T(" vale para ") + (specifications.Count - outside.Count) + Tr.T(" de ") + specifications.Count
                   + Tr.T(" fichas; não aceita") + (outside.Count == 1 ? ": " : Tr.T("m: ")) + string.Join("; ", shown)
                   + (outside.Count > 3 ? Tr.T(" e mais ") + (outside.Count - 3) : "") + ".";
        }

        /// <summary>"IFC2X3, IFC4 e IFC4X3_ADD2".</summary>
        private static string List(IReadOnlyList<string> items) =>
            items.Count <= 1 ? string.Join("", items) : string.Join(", ", items.Take(items.Count - 1)) + Tr.T(" e ") + items[items.Count - 1];

        public static string Name(IfcSchemaVersion version) =>
            version switch
            {
                IfcSchemaVersion.Ifc2X3 => "IFC2X3",
                IfcSchemaVersion.Ifc4 => "IFC4",
                _ => "IFC4X3_ADD2",
            };

        /// <summary>
        /// No source (plan, I.28): the plugin works without .ids, with every field of the IFC and nothing required. An empty
        /// library; the schema chosen or, when none, the newest this Revit exports in full.
        /// </summary>
        private static ProfileStatus WithoutIds(ProjectProfile profile, ExporterCatalog exporter)
        {
            var messages = new List<string>();
            IfcSchemaVersion? schema = profile.Schema;
            if (profile.TargetSchema != null && schema == null)
            {
                messages.Add(Tr.T("Esquema alvo do perfil inválido: ") + profile.TargetSchema + ".");
            }

            schema ??= Automatic(((IfcSchemaVersion[])Enum.GetValues(typeof(IfcSchemaVersion))).ToList(), exporter);
            if (!exporter.CanExport(schema.Value))
            {
                messages.Add(Tr.T("O exportador do Revit ") + exporter.Year + " (" + exporter.ExporterVersion + Tr.T(") não exporta ")
                             + Name(schema.Value) + ".");
            }

            string summary = Tr.T("Sem .ids: todos os campos do IFC, nada exigido. ") + Name(schema.Value) + "."
                             + Tr.T(" Para conferir o modelo contra .ids recebidos, escolha a fonte.");
            return new ProfileStatus(messages.Count > 0 ? StatusLevel.Warning : StatusLevel.Ok, summary, messages,
                IdsLibrary.LoadFiles(Array.Empty<string>()), schema);
        }

        private static ProfileStatus Fail(string message) =>
            new ProfileStatus(StatusLevel.Error, message, new[] { message }, null, null);
    }
}
