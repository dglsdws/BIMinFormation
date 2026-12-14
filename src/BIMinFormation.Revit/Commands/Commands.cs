using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using BIMinFormation.Core.Mapping;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;
using BIMinFormation.Revit.Services;
using BIMinFormation.Revit.UI;

namespace BIMinFormation.Revit.Commands
{
    internal static class Dialogs
    {
        public const string Title = "BIMinFormation";

        /// <summary>
        /// The title of a Revit dialog. Revit 2027 puts the add-in name before it ("BIMinFormation - …"; usage test of
        /// 14/12/2026: "BIMinFormation - BIMinFormation — Sobre"), so there the part after the name is enough.
        /// </summary>
        public static string Caption(string title) =>
            Adapter.ModelReader.RevitYear >= 2027 && title.StartsWith(Title + " — ", StringComparison.Ordinal)
                ? title.Substring(Title.Length + 3)
                : title;

        public static void Show(string title, string main, string? content = null)
        {
            var dialog = new TaskDialog(Caption(title)) { MainInstruction = main };
            if (content != null)
            {
                dialog.MainContent = content;
            }

            dialog.Show();
        }
    }

    /// <summary>Parts shared by the commands: Revit queue and context (asks for the folder the first time).</summary>
    internal static class Commanding
    {
        private static RevitQueue? _queue;

        /// <summary>The queue must be created in a valid API context: the first command creates it.</summary>
        public static RevitQueue Queue => _queue ??= new RevitQueue();

        /// <summary>
        /// The window of this kind already open for the active document, brought to the front (one per document; plan,
        /// I.10 F1); <c>null</c> when there is none.
        /// </summary>
        public static T? Front<T>(UIApplication application) where T : SyncedForm
        {
            var document = application.ActiveUIDocument?.Document;
            if (document == null) return null;
            var open = SyncedForm.OpenFor<T>(document);
            if (open == null) return null;
            if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
            open.Activate();
            return open;
        }

        public static PluginContext? Context(UIApplication application)
        {
            var document = application.ActiveUIDocument?.Document;
            if (document == null || document.IsFamilyDocument)
            {
                Dialogs.Show(Dialogs.Title, Tr.T("Abra um projeto do Revit."));
                return null;
            }

            var context = PluginContext.Create(document, out string? problem);
            if (context != null)
            {
                return context;
            }

            var dialog = new TaskDialog(Dialogs.Title)
            {
                MainInstruction = Tr.T("Configure os .ids do projeto"),
                MainContent = problem,
                CommonButtons = TaskDialogCommonButtons.Cancel,
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, Tr.T("Abrir as Configurações"));
            if (dialog.Show() != TaskDialogResult.CommandLink1 || !SettingsCommand.Edit(application))
            {
                return null;
            }

            context = PluginContext.Create(document, out problem);
            if (context == null)
            {
                Dialogs.Show(Dialogs.Title, Tr.T("Ainda falta configurar os .ids"), problem);
            }

            return context;
        }
    }

    /// <summary>
    /// The Data window (plan, I.11 F6): one window per document with the tabs Project, Spatial Elements and Elements. A
    /// button opens it on its tab (the Data button, on the last tab used); with the window open, it comes to the front on
    /// that tab.
    /// </summary>
    internal static class DataWindow
    {
        public static Result Open(ExternalCommandData commandData, ref string message, DataTab? asked)
        {
            try
            {
                var application = commandData.Application;
                var uiDocument = application.ActiveUIDocument;
                var tab = asked ?? (Enum.TryParse(PluginSettings.Load().DataTab, out DataTab last) ? last : DataTab.Project);
                if (Commanding.Front<IfcDataForm>(application) is { } open)
                {
                    // already open: the tab asked; the Elements follow what is selected in Revit now
                    open.ShowTab(tab, tab == DataTab.Elements && asked != null ? uiDocument?.Selection.GetElementIds() : null);
                    return Result.Succeeded;
                }

                var context = Commanding.Context(application);
                if (context == null) return Result.Succeeded; // not Cancelled: Revit would roll back what Settings did meanwhile
                var document = uiDocument!.Document;
                context = SpecificationUse.Refresh(document, context); // the mapping of the specifications in use, as Export
                string parameters = string.IsNullOrEmpty(context.Profile.ParametersFile) ? ParameterWriter.DefaultParametersFile : context.Profile.ParametersFile!;
                // modeless (plan, I.10 F1): the view stays usable; Apply writes through the Revit queue. With elements
                // selected in Revit, the Elements open only with them.
                new IfcDataForm(application, document, Commanding.Queue, context, parameters,
                    ElementService.ExpandGroups(document, uiDocument.Selection.GetElementIds()), tab).ShowNonModal();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Data", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Data button: the Data window on the last tab used.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class DataCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            DataWindow.Open(commandData, ref message, null);
    }

    /// <summary>Project (IfcProject): its attributes and what the .ids ask of it, written to Project Information.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class ProjectCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            DataWindow.Open(commandData, ref message, DataTab.Project);
    }

    /// <summary>Spatial Elements (IfcSpatialElement): site, building, storeys and spaces, and what the .ids ask of each.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class SpatialCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            DataWindow.Open(commandData, ref message, DataTab.Spatial);
    }

    /// <summary>Elements (IfcElement): the classification and the fields of each element, and what the .ids ask of it.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class ElementsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            DataWindow.Open(commandData, ref message, DataTab.Elements);
    }

    /// <summary>Pre-validation: the specifications checked on the model before exporting, in a modeless window.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class PrevalidationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (PrevalidationForm.Current != null)
                {
                    PrevalidationForm.Current.Activate();
                    PrevalidationForm.Current.RequestRebuild();
                    return Result.Succeeded;
                }

                var context = Commanding.Context(commandData.Application);
                if (context == null) return Result.Succeeded; // not Cancelled: Revit would roll back what Settings did meanwhile
                var document = commandData.Application.ActiveUIDocument.Document;
                context = SpecificationUse.Refresh(document, context); // the mapping of the specifications in use, as Export
                var result = PrevalidationService.Run(document, context);
                new PrevalidationForm(commandData.Application, document, Commanding.Queue, context, result).ShowNonModal();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Pre-validation", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Export: saves in the project the "BIMinFormation (IDS)" configuration built from the specifications (IFC version,
    /// quantities, standard sets and PropertySets file) and opens the Revit IFC export window with it. Revit does the export.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class ExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var context = Commanding.Context(commandData.Application);
                if (context == null) return Result.Succeeded; // not Cancelled: Revit would roll back what Settings did meanwhile

                var document = commandData.Application.ActiveUIDocument.Document;
                var setup = ExportService.Prepare(document, context);
                if (!setup.CanExport)
                {
                    Dialogs.Show(Dialogs.Title, Tr.T("Este Revit não exporta o que as fichas pedem"), string.Join("\n", setup.Problems));
                    return Result.Succeeded; // not Cancelled: the preparation already wrote to the document
                }

                if (setup.MappingWarnings.Count > 0)
                {
                    // what the mapping cannot meet, shown on every export
                    var text = new StringBuilder();
                    foreach (string warning in setup.MappingWarnings.Take(8)) text.AppendLine("• " + warning);
                    if (setup.MappingWarnings.Count > 8) text.AppendLine(Tr.T("… e mais ") + (setup.MappingWarnings.Count - 8) + ".");
                    text.AppendLine();
                    text.Append(Tr.T("A janela de exportação abre em seguida."));
                    Dialogs.Show(Dialogs.Title + Tr.T(" — Exportar IFC"), setup.MappingWarnings.Count + Tr.T(" aviso(s) do mapeamento"), text.ToString());
                }

                if (!ExportConfiguration.OpenDialog(commandData.Application, setup.Name))
                {
                    Dialogs.Show(Dialogs.Title, Tr.T("Escolha a configuração \"") + setup.Name + "\"",
                        Tr.T("A configuração foi gravada no projeto. Na janela de exportação, selecione-a na lista de configurações."));
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Export", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Standalone PropertySets file, from the Settings button: for exporting outside the Export button (in batch, by
    /// script, on another machine). Shows the mapping warnings and the export options. Does not change the document.
    /// </summary>
    internal static class PropertySetsFileCommand
    {
        public static void Save(UIApplication application)
        {
            try
            {
                var context = Commanding.Context(application);
                if (context == null) return;

                var document = application.ActiveUIDocument.Document;
                context = SpecificationUse.Refresh(document, context); // only the specifications in use in the model
                var specifications = context.Profile.MappedSpecifications(context.Library.Specifications);
                var file = PropertySetsFile.From(context.Mapping, context.SchemaCatalog, p => ExportService.ActualName(document, p));
                if (file.Sets.Count == 0)
                {
                    Dialogs.Show(Dialogs.Title, Tr.T("Nada a mapear"), Tr.T("As fichas só pedem Psets e Qtos padrão: não há conjunto do usuário."));
                    return;
                }

                string path;
                using (var picker = new SaveFileDialog
                       {
                           Title = Tr.T("Salvar o arquivo de PropertySets"),
                           Filter = Tr.T("PropertySets do usuário (*.txt)|*.txt"),
                           FileName = context.Profile.PropertySetsFile != null ? Path.GetFileName(context.Profile.PropertySetsFile) : "BIMinFormation_PropertySets.txt",
                           InitialDirectory = context.Profile.PropertySetsFile != null
                               ? Path.GetDirectoryName(context.Profile.PropertySetsFile)
                               : context.Profile.IdsFolder ?? "",
                       })
                {
                    if (picker.ShowDialog(new RevitWindow(application.MainWindowHandle)) != DialogResult.OK)
                    {
                        return;
                    }

                    path = picker.FileName;
                }

                File.WriteAllBytes(path, file.ToBytes(ExportService.PropertySetsHeader(context, specifications.Count)));

                var profile = context.Profile;
                profile.PropertySetsFile = path;
                var checklist = ExportChecklist.Build(specifications, context.Schema, context.Exporter, profile, context.Format);
                var text = new StringBuilder();
                text.AppendLine(path);
                text.AppendLine(Tr.T("Formato: ") + MappingFormats.Describe(context.Format));
                text.AppendLine(file.Sets.Count + Tr.T(" conjunto(s), ") + file.Sets.Sum(s => s.Properties.Count) + Tr.T(" propriedade(s)."));
                if (file.Warnings.Count > 0)
                {
                    text.AppendLine();
                    text.AppendLine(file.Warnings.Count + Tr.T(" aviso(s):"));
                    foreach (string warning in file.Warnings.Take(8)) text.AppendLine("• " + warning);
                }

                text.AppendLine();
                text.AppendLine(Tr.T("Na exportação IFC:"));
                foreach (string item in checklist) text.AppendLine("• " + item);
                Log.Info("PropertySets file: " + path + " — " + file.Sets.Count + " sets, " + file.Warnings.Count + " warnings");
                Dialogs.Show(Dialogs.Title + Tr.T(" — PropertySets"), Tr.T("Arquivo de PropertySets gerado"), text.ToString());
            }
            catch (Exception ex)
            {
                Log.Error("PropertySets file", ex);
                Dialogs.Show(Dialogs.Title, Tr.T("Falha ao gerar o arquivo de PropertySets"), ex.Message);
            }
        }
    }

    /// <summary>Settings window; "Save to project" writes the profile to the .rvt (the file is not saved).</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class SettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var document = commandData.Application.ActiveUIDocument?.Document;
                if (document == null || document.IsFamilyDocument)
                {
                    Dialogs.Show(Dialogs.Title, Tr.T("Abra um projeto do Revit."));
                    return Result.Cancelled;
                }

                Edit(commandData.Application);
                // always Succeeded: with Cancelled, Revit rolls back every transaction of the command, including the parameter
                // cleanup started from the window (the user saw "2 deleted" and the parameters were still there)
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Settings", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        /// <summary>Clean up plugin parameters: lists them, the user picks, deletes them in one transaction.</summary>
        internal static void Cleanup(UIApplication application)
        {
            var context = Commanding.Context(application);
            if (context == null) return;
            var document = application.ActiveUIDocument.Document;
            context = SpecificationUse.Refresh(document, context); // "in the mapping" = specifications in use now
            var candidates = ParameterCleanup.Find(document, context);
            using var form = new CleanupForm(candidates);
            if (form.ShowDialog(new RevitWindow(application.MainWindowHandle)) != DialogResult.OK) return;
            int deleted = ParameterCleanup.Delete(document, form.Chosen);
            Log.Info("Clean up parameters: " + deleted + " deleted");
            Dialogs.Show(Dialogs.Title, deleted + Tr.T(" parâmetro(s) apagado(s)"), Tr.T("O modelo não foi salvo."));
        }

        /// <summary>Opens the window and, if the user saves, writes the profile to the document and the folder to the preferences.</summary>
        internal static bool Edit(UIApplication application)
        {
            var document = application.ActiveUIDocument.Document;
            using var form = new SettingsForm(PluginContext.LoadProfile(document), RuntimeExporter.Current, PluginSettings.Load().Language, PluginSettings.Load().ShowNotExported,
                PluginSettings.Load().Theme);
            while (true)
            {
                if (form.ShowDialog(new RevitWindow(application.MainWindowHandle)) != DialogResult.OK)
                {
                    if (form.CleanupRequested) Cleanup(application);
                    if (form.PropertySetsFileRequested) PropertySetsFileCommand.Save(application);
                    return false;
                }

                // values typed in a window open for the document: asked before it is rebuilt; No goes back to the Settings
                // without saving (I.13 R2-03)
                if (SyncedForm.CanChangeSettingsFor(document)) break;
            }

            using (var transaction = new Transaction(document, Tr.T("BIMinFormation: perfil do projeto")))
            {
                transaction.Start();
                ProfileStorage.Save(document, form.Profile);
                transaction.Commit();
            }

            var settings = PluginSettings.Load();
            settings.IdsFolder = form.Profile.IdsFolder;
            settings.IdsFile = form.Profile.IdsFiles.Count == 1 ? form.Profile.IdsFiles[0] : null;
            settings.Language = form.LanguageChoice;
            settings.ShowNotExported = form.ShowNotExported; // windows opened later
            settings.Theme = form.ThemeChoice;
            App.ApplyLanguage(settings.Language); // ribbon already in the new language; windows opened later too
            settings.Save();
            UI.UiKit.ThemeChanged(); // the windows open take the theme chosen at once (plan, I.15 U6)
            Log.Info("Project profile saved: " + form.Profile.ToJson());

            // the windows open for the document take the new .ids, schema, settings and language (I.13 R2-03)
            try
            {
                if (PluginContext.Create(document, out _) is { } context) SyncedForm.SettingsChangedFor(document, SpecificationUse.Refresh(document, context));
            }
            catch (Exception ex)
            {
                Log.Error("Settings: open windows", ex);
            }

            return true;
        }
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class AboutCommand : IExternalCommand
    {
        public const string Author = "Douglas W. Santos";
        public const string Email = "dglsdws@gmail.com";
        public const string Repository = "https://github.com/dglsdws/BIMinFormation";

        /// <summary>Window text: what the plugin does, authorship, license and where to find it.</summary>
        internal static string Text() =>
            Tr.T("Ajuda a preencher o modelo, desde a modelagem, com o que os .ids (buildingSMART IDS 1.0) exigem do IFC.\n\n")
            + "© 2026 " + Author + Tr.T(" — Licença MIT\n")
            + "GitHub: " + Repository + "\n"
            + "Email: " + Email;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Dialogs.Show(Dialogs.Title + Tr.T(" — Sobre"), "BIMinFormation " + App.Version, Text());
            return Result.Succeeded;
        }
    }
}
