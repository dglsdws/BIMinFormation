using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.UI;
using BIMinFormation.Revit.Commands;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit
{
    /// <summary>Creates the BIMinFormation ribbon tab with its panel.</summary>
    public sealed class App : IExternalApplication
    {
        public const string TabName = "BIMinFormation";
        /// <summary>Internal name of the only panel; its title on the ribbon stays empty (a single group needs no name).</summary>
        public const string PanelName = "BIMinFormation";

        public static string Version =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

        /// <summary>The add-in went through OnStartup (used by the tests inside Revit).</summary>
        public static bool Loaded { get; private set; }

        /// <summary>Language of the Revit in use (for the "automatic" choice).</summary>
        public static LanguageType RevitLanguage { get; private set; } = LanguageType.Brazilian_Portuguese;

        private static RibbonPanel? _panel;
        private static readonly List<(PushButton Button, string Text, string ToolTip)> Buttons = new List<(PushButton, string, string)>();

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                RevitLanguage = application.ControlledApplication.Language;
                ApplyLanguage(PluginSettings.Load().Language);
                application.CreateRibbonTab(TabName);
                _panel = application.CreateRibbonPanel(TabName, PanelName);
                try
                {
                    _panel.Title = "";
                }
                catch (Exception ex)
                {
                    Log.Info("Ribbon: panel without title refused (" + ex.Message + "); keeps " + PanelName);
                }

                string assembly = Assembly.GetExecutingAssembly().Location;
                var panel = _panel;
                PushButton? Push(PushButtonData item) => panel.AddItem(item) as PushButton;

                // texts in Portuguese; the translation happens in Tr.T (and again when the language changes in Settings)
                // Data (plan, I.11 F6): one split button; the click opens the window on the last tab used, the arrow on a tab
                if (panel.AddItem(new SplitButtonData("BIMinFormationData", Tr.T("Dados"))) is SplitButton data)
                {
                    data.IsSynchronizedWithCurrentItem = false; // the face stays "Dados"
                    PushButton? Add(PushButtonData item) => data.AddPushButton(item);
                    AddButton<DataCommand>(Add, assembly, Tr.N("Dados"), "elementos",
                        Tr.N("Projeto, Elementos Espaciais e Elementos numa janela com três abas, na última aba usada: os campos de cada item no esquema IFC e o que os .ids exigem. A janela passa sozinha para a aba do que se seleciona no Revit."));
                    data.AddSeparator();
                    AddButton<ProjectCommand>(Add, assembly, Tr.N("Projeto"), "projeto",
                        Tr.N("O IfcProject: nome, nome longo, fase e descrição como o exportador os escreve, o que os .ids exigem dele e a autoria do IFC, gravados nas Informações do projeto."));
                    AddButton<SpatialCommand>(Add, assembly, Tr.N("Elementos Espaciais"), "espacial",
                        Tr.N("Terreno, edifício, pavimentos e ambientes como o exportador os escreve: os campos de cada um no esquema IFC, o que os .ids exigem e a marcação de pavimento de construção dos níveis."));
                    AddButton<ElementsCommand>(Add, assembly, Tr.N("Elementos"), "elementos",
                        Tr.N("Cada elemento do modelo, na árvore entidade → tipo → elemento: a classificação (entidade, tipo predefinido e códigos) e todos os campos da entidade no esquema IFC, com o que os .ids exigem. Com elementos selecionados no Revit, abre só com eles."));
                }

                AddButton<PrevalidationCommand>(Push, assembly, Tr.N("Pré-\nvalidação"), "prevalidacao",
                    Tr.N("Confere as fichas no modelo antes de exportar: o que passa, o que falha e por quê."));
                AddButton<ExportCommand>(Push, assembly, Tr.N("Exportar\nIFC"), "exportar",
                    Tr.N("Abre a exportação IFC do Revit com a configuração que as fichas pedem (versão, quantidades e conjuntos). Exporte sempre por este botão: ele refaz o mapeamento do projeto atual antes de abrir a janela e avisa o que não vai passar."));
                AddButton<SettingsCommand>(Push, assembly, Tr.N("Configurações"), "configuracoes",
                    Tr.N("Escolhe a fonte dos .ids (um arquivo ou uma pasta) e mostra o que foi encontrado. Também gera o arquivo de PropertySets avulso e limpa parâmetros."));
                AddButton<AboutCommand>(Push, assembly, Tr.N("Sobre"), "sobre", Tr.N("Versão, autoria e licença do BIMinFormation."));
#if REVIT2025_OR_GREATER
                application.ThemeChanged += (sender, e) =>
                {
                    UI.RibbonIcons.Refresh(); // Revit light/dark theme
                    UI.UiKit.ThemeChanged(); // the plugin windows follow it with "Seguir o Revit" (plan, I.15 U6)
                };
#endif
                UI.UiKit.LoadTheme();

                Adapter.ModelCache.Subscribe(application.ControlledApplication);
                try
                {
                    Services.PaneController.Register(application);
                }
                catch (Exception ex)
                {
                    Log.Error("Conformity panel not registered.", ex);
                }

                Log.Prune();
                Log.Info("BIMinFormation " + Version + " loaded (language " + Tr.Language + ").");
                Loaded = true;
                StartTestHarness(application);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Could not create the ribbon.", ex);
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

        /// <summary>Language of the choice (<c>auto</c> = Revit's: Brazilian Portuguese stays Portuguese; the others, English).</summary>
        public static string ResolveLanguage(string choice) =>
            choice == Tr.Portuguese || choice == Tr.English
                ? choice
                : RevitLanguage == LanguageType.Brazilian_Portuguese ? Tr.Portuguese : Tr.English;

        /// <summary>Applies the language and updates the ribbon texts (windows opened afterwards already use the new language).</summary>
        public static void ApplyLanguage(string choice)
        {
            Tr.Language = ResolveLanguage(choice);
            foreach (var (button, text, toolTip) in Buttons)
            {
                button.ItemText = Tr.T(text);
                button.ToolTip = Tr.T(toolTip);
            }

            if (Services.PaneController.Pane is { } pane)
            {
                pane.ApplyLanguage();
                Services.PaneController.Touch(immediately: true);
            }
        }

        /// <summary>
        /// Debug build only: if BIMINFORMATION_REVIT_TESTS points to the DLL of the tests inside Revit, loads and starts it
        /// (tools/revit-test.ps1). The Release build does not have this hook.
        /// </summary>
        [System.Diagnostics.Conditional("DEBUG")]
        private static void StartTestHarness(UIControlledApplication application)
        {
            string? harness = Environment.GetEnvironmentVariable("BIMINFORMATION_REVIT_TESTS");
            if (string.IsNullOrEmpty(harness) || !System.IO.File.Exists(harness))
            {
                return;
            }

            try
            {
                Type? type = Assembly.LoadFrom(harness).GetType("BIMinFormation.Revit.Harness.Harness", true);
                type!.GetMethod("Start")!.Invoke(null, new object[] { application });
                Log.Info("Tests inside Revit started: " + harness);
            }
            catch (Exception ex)
            {
                Log.Error("Could not start the tests inside Revit.", ex);
            }
        }

        /// <param name="add">Where the button goes: the panel or a split button.</param>
        private static void AddButton<TCommand>(Func<PushButtonData, PushButton?> add, string assembly, string text, string icon, string tooltip)
        {
            Type type = typeof(TCommand);
            var data = new PushButtonData(type.Name, Tr.T(text), assembly, type.FullName) { ToolTip = Tr.T(tooltip) };
            if (add(data) is PushButton button)
            {
                Buttons.Add((button, text, tooltip));
                try
                {
                    UI.RibbonIcons.Set(button, icon);
                }
                catch (Exception ex)
                {
                    Log.Error("Icon of button " + type.Name + " not applied.", ex); // the button works without an icon
                }
            }
        }
    }
}
